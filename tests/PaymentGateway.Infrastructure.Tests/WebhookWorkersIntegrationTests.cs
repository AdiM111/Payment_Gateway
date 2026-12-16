using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.ValueObjects;
using PaymentGateway.Infrastructure.Logging;
using PaymentGateway.Infrastructure.Persistence.Context;
using PaymentGateway.Infrastructure.Providers;
using PaymentGateway.Infrastructure.Webhooks;

namespace PaymentGateway.Infrastructure.Tests;

public sealed class WebhookWorkersIntegrationTests : IAsyncLifetime
{
    private readonly string _databaseName = $"PaymentGatewayDb_Phase6WorkerTest_{Guid.NewGuid():N}";
    private DbContextOptions<PaymentGatewayDbContext> _dbOptions = null!;

    public async Task InitializeAsync()
    {
        var connectionString =
            $"Server=localhost;Database={_databaseName};Integrated Security=True;TrustServerCertificate=True;";

        _dbOptions = new DbContextOptionsBuilder<PaymentGatewayDbContext>()
            .UseSqlServer(connectionString, sql =>
                sql.MigrationsAssembly(typeof(PaymentGatewayDbContext).Assembly.FullName))
            .Options;

        await using var db = new PaymentGatewayDbContext(_dbOptions);
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = new PaymentGatewayDbContext(_dbOptions);
        await db.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task OutboxProcessor_ConcurrentWorkersAndCrashRecovery_ShouldDispatchWithoutDuplicates()
    {
        var now = DateTimeOffset.UtcNow;
        var usd = Currency.FromCode("USD");
        var merchant = Merchant.Create("Worker Merchant", [usd], now);
        var payment = Payment.Create(merchant.Id, Money.Positive(3000, usd), "mock", now, "ORD-W-1");

        await using (var setup = new PaymentGatewayDbContext(_dbOptions))
        {
            setup.Merchants.Add(merchant);
            setup.Payments.Add(payment);

            var secretStore = CreateSecretStore(setup);
            var (secretRef, _) = await secretStore.CreateSecretAsync(merchant.Id);

            setup.MerchantWebhookEndpoints.Add(MerchantWebhookEndpoint.Create(
                merchant.Id,
                "https://webhooks.merchant.example.com/events",
                secretRef,
                ["payment.captured"],
                now));

            // 1 normal pending message
            setup.OutboxMessages.Add(OutboxMessage.Create(
                "Payment",
                payment.Id,
                "payment.captured",
                JsonSerializer.Serialize(new { paymentPublicId = payment.PublicId, merchantPublicId = merchant.PublicId }),
                now));

            // 1 crashed/stale Processing message (expired lease) simulating worker restart recovery
            var crashedMsg = OutboxMessage.Create(
                "Payment",
                payment.Id,
                "payment.captured",
                JsonSerializer.Serialize(new { paymentPublicId = payment.PublicId, merchantPublicId = merchant.PublicId }),
                now.AddMinutes(-10));
            setup.OutboxMessages.Add(crashedMsg);
            await setup.SaveChangesAsync();

            await setup.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE OutboxMessages SET Status = 'Processing', LockedUntilUtc = {now.AddMinutes(-5)} WHERE Id = {crashedMsg.Id}");
        }

        using var metrics = new GatewayMetrics();
        await using var ctx1 = new PaymentGatewayDbContext(_dbOptions);
        await using var ctx2 = new PaymentGatewayDbContext(_dbOptions);

        var p1 = CreateOutboxProcessor(ctx1, metrics);
        var p2 = CreateOutboxProcessor(ctx2, metrics);

        var results = await Task.WhenAll(p1.ProcessBatchAsync(10), p2.ProcessBatchAsync(10));
        Assert.Equal(2, results.Sum());

        await using var verify = new PaymentGatewayDbContext(_dbOptions);
        var outboxStatuses = await verify.OutboxMessages.Select(o => o.Status).ToListAsync();
        Assert.All(outboxStatuses, s => Assert.Equal(OutboxMessageStatus.Processed, s));

        var deliveryCount = await verify.WebhookDeliveries.CountAsync();
        Assert.Equal(2, deliveryCount);
    }

    [Fact]
    public async Task WebhookDeliveryProcessor_ShouldHandleSuccessTransientRetriesExhaustionAndPermanentFailure()
    {
        var now = DateTimeOffset.UtcNow;
        var usd = Currency.FromCode("USD");
        var merchant = Merchant.Create("Delivery Merchant", [usd], now);

        Guid delivery429Id;
        Guid delivery500ExhaustId;
        Guid delivery400Id;
        Guid delivery200Id;
        Guid endpointId;

        Guid[] outboxIds;

        await using (var setup = new PaymentGatewayDbContext(_dbOptions))
        {
            setup.Merchants.Add(merchant);
            var secretStore = CreateSecretStore(setup);
            var (secretRef, _) = await secretStore.CreateSecretAsync(merchant.Id);

            var endpoint = MerchantWebhookEndpoint.Create(
                merchant.Id,
                "https://webhooks.merchant.example.com/hook",
                secretRef,
                ["*"],
                now);
            endpointId = endpoint.Id;
            setup.MerchantWebhookEndpoints.Add(endpoint);

            outboxIds = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
            for (var i = 0; i < 4; i++)
            {
                var o = OutboxMessage.Create("Payment", outboxIds[i], "payment.captured", "{\"ok\":true}", now);
                setup.OutboxMessages.Add(o);
                outboxIds[i] = o.Id;
            }

            var d429 = WebhookDelivery.Create(outboxIds[0], endpoint.Id, "payment.captured", now.AddSeconds(-3), maxAttempts: 5);
            var d500 = WebhookDelivery.Create(outboxIds[1], endpoint.Id, "payment.captured", now.AddSeconds(-2), maxAttempts: 1);
            var d400 = WebhookDelivery.Create(outboxIds[2], endpoint.Id, "payment.captured", now.AddSeconds(-1), maxAttempts: 5);
            var d200 = WebhookDelivery.Create(outboxIds[3], endpoint.Id, "payment.captured", now, maxAttempts: 5);

            delivery429Id = d429.Id;
            delivery500ExhaustId = d500.Id;
            delivery400Id = d400.Id;
            delivery200Id = d200.Id;

            setup.WebhookDeliveries.AddRange(d429, d500, d400, d200);
            await setup.SaveChangesAsync();
        }

        var responseMap = new Dictionary<string, WebhookSendResult>
        {
            [$"evt_{outboxIds[0]:N}"] = new WebhookSendResult(false, IsTransientFailure: true, 429, "HTTP 429: Slow down"),
            [$"evt_{outboxIds[1]:N}"] = new WebhookSendResult(false, IsTransientFailure: true, 500, "HTTP 500: Server error"),
            [$"evt_{outboxIds[2]:N}"] = new WebhookSendResult(false, IsTransientFailure: false, 400, "HTTP 400: Bad request"),
            [$"evt_{outboxIds[3]:N}"] = new WebhookSendResult(true, IsTransientFailure: false, 200, null)
        };

        using var metrics = new GatewayMetrics();
        await using var ctx = new PaymentGatewayDbContext(_dbOptions);
        var processor = new WebhookDeliveryProcessor(
            ctx,
            CreateSecretStore(ctx),
            new WebhookSigner(),
            new MappedSender(responseMap),
            new SystemClockImpl(),
            metrics,
            new TestOptionsMonitor<WebhookDeliveryOptions>(new WebhookDeliveryOptions
            {
                BaseRetryDelaySeconds = 5,
                MaxRetryDelaySeconds = 60,
                EndpointPauseFailureThreshold = 2
            }),
            NullLogger<WebhookDeliveryProcessor>.Instance);

        var processed = await processor.ProcessBatchAsync(10);
        Assert.Equal(4, processed);

        await using var verify = new PaymentGatewayDbContext(_dbOptions);
        var r429 = await verify.WebhookDeliveries.FirstAsync(d => d.Id == delivery429Id);
        var r500 = await verify.WebhookDeliveries.FirstAsync(d => d.Id == delivery500ExhaustId);
        var r400 = await verify.WebhookDeliveries.FirstAsync(d => d.Id == delivery400Id);
        var r200 = await verify.WebhookDeliveries.FirstAsync(d => d.Id == delivery200Id);

        Assert.Equal(WebhookDeliveryStatus.Retrying, r429.Status);
        Assert.Equal("4xx", r429.ResponseClass);
        Assert.NotNull(r429.NextAttemptAtUtc);

        Assert.Equal(WebhookDeliveryStatus.DeadLettered, r500.Status);
        Assert.Null(r500.NextAttemptAtUtc);

        Assert.Equal(WebhookDeliveryStatus.Failed, r400.Status);
        Assert.Equal(1, r400.AttemptCount);

        Assert.Equal(WebhookDeliveryStatus.Succeeded, r200.Status);
        Assert.NotNull(r200.DeliveredAtUtc);

        var ep = await verify.MerchantWebhookEndpoints.FirstAsync(e => e.Id == endpointId);
        Assert.Equal(0, ep.ConsecutiveFailures); // Reset after 200 OK
    }

    [Fact]
    public async Task ReconciliationProcessor_ShouldResolveUnknownPaymentAndProcessingRefundSafely()
    {
        var now = DateTimeOffset.UtcNow;
        var usd = Currency.FromCode("USD");
        var merchant = Merchant.Create("Recon Merchant", [usd], now);

        var unknownPayment = Payment.Create(merchant.Id, Money.Positive(4000, usd), "mock", now.AddMinutes(-5), "ORD-RECON-P");
        var unknownAttempt = unknownPayment.RecordAttempt(PaymentOperationType.Create, $"{unknownPayment.PublicId}:create:1", now.AddMinutes(-5));
        unknownAttempt.MarkUnknown("Timed out", now.AddMinutes(-5));
        unknownPayment.MarkProcessing(null, "mock_timeout", now.AddMinutes(-5));

        var capturedPayment = Payment.Create(merchant.Id, Money.Positive(5000, usd), "mock", now.AddMinutes(-10), "ORD-RECON-R");
        capturedPayment.Capture(5000, "mock_pay_cap_1", "mock_captured", now.AddMinutes(-9));
        var processingRefund = capturedPayment.CreateRefund(Money.Positive(5000, usd), "idem-recon-ref", now.AddMinutes(-5), "Timeout refund");
        var refAttempt = capturedPayment.RecordAttempt(PaymentOperationType.Refund, processingRefund.ProviderIdempotencyKey, now.AddMinutes(-5));
        refAttempt.MarkUnknown("Timed out", now.AddMinutes(-5));
        processingRefund.MarkProcessing(null, "unknown_outcome", now.AddMinutes(-5));

        await using (var setup = new PaymentGatewayDbContext(_dbOptions))
        {
            setup.Merchants.Add(merchant);
            setup.Payments.AddRange(unknownPayment, capturedPayment);
            setup.Refunds.Add(processingRefund);
            await setup.SaveChangesAsync();
        }

        using var metrics = new GatewayMetrics();
        await using var ctx = new PaymentGatewayDbContext(_dbOptions);
        var provider = new MockPaymentProvider(new TestOptionsMonitor<MockProviderOptions>(new MockProviderOptions
        {
            DefaultOutcome = "Authorized",
            DefaultRefundOutcome = "Succeeded"
        }));

        var reconciler = new ReconciliationProcessor(
            ctx,
            new PaymentProviderResolver([provider]),
            ctx,
            ctx,
            new SystemClockImpl(),
            new CorrelationContext(),
            metrics,
            new TestOptionsMonitor<ReconciliationOptions>(new ReconciliationOptions { StaleThresholdSeconds = 0 }),
            NullLogger<ReconciliationProcessor>.Instance);

        var reconciledCount = await reconciler.ReconcilePendingAsync(10);
        Assert.Equal(2, reconciledCount);

        await using var verify = new PaymentGatewayDbContext(_dbOptions);
        var resolvedPayment = await verify.Payments.Include(p => p.Attempts).FirstAsync(p => p.Id == unknownPayment.Id);
        Assert.Equal(PaymentStatus.Authorized, resolvedPayment.Status);
        Assert.Equal(PaymentAttemptStatus.Succeeded, resolvedPayment.Attempts.Single().Status);

        var resolvedRefund = await verify.Refunds.FirstAsync(r => r.Id == processingRefund.Id);
        Assert.Equal(RefundStatus.Succeeded, resolvedRefund.Status);

        var refundedPayment = await verify.Payments.FirstAsync(p => p.Id == capturedPayment.Id);
        Assert.Equal(PaymentStatus.Refunded, refundedPayment.Status);

        var auditActions = await verify.AuditEntries.Select(a => a.Action).ToListAsync();
        Assert.Contains("payment.reconciled", auditActions);
        Assert.Contains("refund.reconciled", auditActions);
    }

    private static ManagedWebhookSecretStore CreateSecretStore(PaymentGatewayDbContext db) =>
        new(
            db,
            new SystemClockImpl(),
            new TestHostEnv(),
            new TestOptionsMonitor<WebhookSecretEncryptionOptions>(new WebhookSecretEncryptionOptions
            {
                WebhookSecretEncryptionKey = "integration-test-master-key-32-bytes"
            }));

    private static OutboxProcessor CreateOutboxProcessor(PaymentGatewayDbContext db, IGatewayMetrics metrics) =>
        new(
            db,
            new SystemClockImpl(),
            metrics,
            new TestOptionsMonitor<WebhookDeliveryOptions>(new WebhookDeliveryOptions { MaxAttempts = 5 }),
            NullLogger<OutboxProcessor>.Instance);

    private sealed class MappedSender(Dictionary<string, WebhookSendResult> results) : IWebhookHttpSender
    {
        public Task<WebhookSendResult> SendAsync(
            string destinationUrl,
            byte[] bodyBytes,
            WebhookSignatureHeaders signatureHeaders,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(results[signatureHeaders.EventId]);
    }

    private sealed class SystemClockImpl : IClock
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    }

    private sealed class TestHostEnv : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "PaymentGateway.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private sealed class TestOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
