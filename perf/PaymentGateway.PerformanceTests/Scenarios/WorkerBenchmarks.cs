using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using PaymentGateway.Application;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.ValueObjects;
using PaymentGateway.Infrastructure;
using PaymentGateway.Infrastructure.Persistence.Context;
using PaymentGateway.PerformanceTests.Models;

namespace PaymentGateway.PerformanceTests.Scenarios;

public static class WorkerBenchmarks
{
    public static async Task<IReadOnlyList<WorkerBenchmarkMetric>> RunAllAsync(
        string connectionString,
        string repoRoot,
        string webhookSecretKey,
        string mockWebhookSecret,
        WorkerBenchConfig config,
        CancellationToken cancellationToken = default)
    {
        var port = FindFreePort();
        var loopbackUrl = $"http://127.0.0.1:{port}/webhook/";

        var configDict = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Payments"] = connectionString,
            ["Jwt:SigningKey"] = "perf-worker-unused-key-placeholder-1234567890",
            ["Security:MfaEncryptionKey"] = Convert.ToBase64String(new byte[32]),
            ["Security:WebhookSecretEncryptionKey"] = webhookSecretKey,
            ["Providers:Mock:WebhookSecret"] = mockWebhookSecret,
            ["Providers:Mock:SimulatedLatencyMs"] = "0",
            ["Observability:EnableFileLogging"] = "false"
        };

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(configDict)
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IHostEnvironment>(new WorkerHostEnv(repoRoot));
        services.AddApplication();
        services.AddInfrastructure(configuration);
        services.RemoveAll<IWebhookHttpSender>();
        services.AddSingleton<IWebhookHttpSender>(new LoopbackBenchmarkHttpSender(loopbackUrl));

        await using var provider = services.BuildServiceProvider();

        var metrics = new List<WorkerBenchmarkMetric>
        {
            await BenchmarkOutboxProcessorAsync(provider, config, cancellationToken),
            await BenchmarkWebhookDeliveryProcessorAsync(provider, port, config, cancellationToken),
            await BenchmarkReconciliationProcessorAsync(provider, config, cancellationToken)
        };
        return metrics;
    }

    private static async Task<WorkerBenchmarkMetric> BenchmarkOutboxProcessorAsync(
        IServiceProvider rootServices,
        WorkerBenchConfig config,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var seededIds = new List<Guid>();

        await using (var setupScope = rootServices.CreateAsyncScope())
        {
            var db = setupScope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            var usd = Currency.FromCode("USD");
            var merchant = Merchant.Create($"Worker Outbox {Guid.NewGuid():N}"[..30], [usd], now, "mock");
            db.Merchants.Add(merchant);

            for (var i = 0; i < config.OutboxJobCount; i++)
            {
                var paymentId = Guid.NewGuid();
                var payload = $"{{\"paymentId\":\"pay_{i:D4}\",\"merchantPublicId\":\"{merchant.PublicId}\",\"amount\":1000,\"currency\":\"USD\"}}";
                var msg = OutboxMessage.Create("Payment", paymentId, "payment.captured", payload, now, $"worker-bench-{i}");
                seededIds.Add(msg.Id);
                db.OutboxMessages.Add(msg);
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        GC.Collect();
        var memBeforeMb = GC.GetTotalMemory(forceFullCollection: true) / (1024d * 1024d);
        var sw = Stopwatch.StartNew();
        var totalProcessed = 0;

        while (true)
        {
            await using var scope = rootServices.CreateAsyncScope();
            var processor = scope.ServiceProvider.GetRequiredService<IOutboxProcessor>();
            var processed = await processor.ProcessBatchAsync(config.BatchSize, cancellationToken);
            if (processed == 0) break;
            totalProcessed += processed;
        }

        sw.Stop();
        var memAfterMb = GC.GetTotalMemory(forceFullCollection: false) / (1024d * 1024d);

        int backlog;
        await using (var verifyScope = rootServices.CreateAsyncScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            var idArray = seededIds.ToArray();
            backlog = await db.OutboxMessages
                .AsNoTracking()
                .CountAsync(m => idArray.Contains(m.Id) && m.Status != OutboxMessageStatus.Processed, cancellationToken);
        }

        var durationMs = Math.Max(1d, sw.Elapsed.TotalMilliseconds);
        return new WorkerBenchmarkMetric(
            "OutboxProcessor",
            config.OutboxJobCount,
            totalProcessed,
            0,
            0,
            backlog,
            Math.Round(durationMs, 2),
            totalProcessed > 0 ? Math.Round(durationMs / totalProcessed, 3) : 0d,
            Math.Round(totalProcessed * 1000d / durationMs, 2),
            Math.Round(memAfterMb - memBeforeMb, 2));
    }

    private static async Task<WorkerBenchmarkMetric> BenchmarkWebhookDeliveryProcessorAsync(
        IServiceProvider rootServices,
        int port,
        WorkerBenchConfig config,
        CancellationToken cancellationToken)
    {
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/webhook/");
        listener.Start();

        var receivedCount = 0;
        using var serverCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        var serverTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                HttpListenerContext? ctx = null;
                try
                {
                    ctx = await listener.GetContextAsync().WaitAsync(serverCts.Token);
                    var n = Interlocked.Increment(ref receivedCount);
                    ctx.Response.StatusCode = n <= 3 ? 503 : 200;
                    ctx.Response.Close();
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    if (ctx is not null)
                    {
                        try { ctx.Response.Abort(); } catch { }
                    }
                }
            }
        }, serverCts.Token);

        var deliveryIds = new List<Guid>();
        try
        {
            var now = DateTimeOffset.UtcNow;
            await using (var setupScope = rootServices.CreateAsyncScope())
            {
                var db = setupScope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
                var secretStore = setupScope.ServiceProvider.GetRequiredService<IWebhookSecretStore>();

                var usd = Currency.FromCode("USD");
                var merchant = Merchant.Create($"Worker Webhook {Guid.NewGuid():N}"[..30], [usd], now, "mock");
                db.Merchants.Add(merchant);

                var (secretRef, _) = await secretStore.CreateSecretAsync(
                    merchant.Id,
                    cancellationToken);

                var endpoint = MerchantWebhookEndpoint.Create(
                    merchant.Id,
                    "https://webhook-sink.example.test/events",
                    secretRef,
                    ["payment.captured"],
                    now);
                db.MerchantWebhookEndpoints.Add(endpoint);

                for (var i = 0; i < config.WebhookDeliveryJobCount; i++)
                {
                    var outbox = OutboxMessage.Create(
                        "Payment",
                        Guid.NewGuid(),
                        "payment.captured",
                        $"{{\"event\":\"payment.captured\",\"seq\":{i}}}",
                        now,
                        $"wh-deliv-{i}");
                    outbox.MarkProcessed(now);
                    db.OutboxMessages.Add(outbox);

                    var delivery = WebhookDelivery.Create(outbox.Id, endpoint.Id, "payment.captured", now, 5);
                    deliveryIds.Add(delivery.Id);
                    db.WebhookDeliveries.Add(delivery);
                }

                await db.SaveChangesAsync(cancellationToken);
            }

            GC.Collect();
            var memBeforeMb = GC.GetTotalMemory(forceFullCollection: true) / (1024d * 1024d);
            var sw = Stopwatch.StartNew();
            var totalProcessed = 0;

            while (true)
            {
                await using var scope = rootServices.CreateAsyncScope();
                var processor = scope.ServiceProvider.GetRequiredService<IWebhookDeliveryProcessor>();
                var processed = await processor.ProcessBatchAsync(config.BatchSize, cancellationToken);
                if (processed == 0) break;
                totalProcessed += processed;
            }

            sw.Stop();
            var memAfterMb = GC.GetTotalMemory(forceFullCollection: false) / (1024d * 1024d);

            int retries;
            int deadOrFailed;
            int backlog;
            await using (var verifyScope = rootServices.CreateAsyncScope())
            {
                var db = verifyScope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
                var rows = await db.WebhookDeliveries
                    .AsNoTracking()
                    .Where(d => deliveryIds.Contains(d.Id))
                    .Select(d => new { d.Status, d.AttemptCount })
                    .ToListAsync(cancellationToken);

                retries = rows.Count(r => r.Status == WebhookDeliveryStatus.Retrying);
                deadOrFailed = rows.Count(r => r.Status == WebhookDeliveryStatus.DeadLettered);
                backlog = rows.Count(r => r.Status == WebhookDeliveryStatus.Pending || r.Status == WebhookDeliveryStatus.Processing);
            }

            var durationMs = Math.Max(1d, sw.Elapsed.TotalMilliseconds);
            return new WorkerBenchmarkMetric(
                "WebhookDeliveryProcessor",
                config.WebhookDeliveryJobCount,
                totalProcessed,
                retries,
                deadOrFailed,
                backlog,
                Math.Round(durationMs, 2),
                totalProcessed > 0 ? Math.Round(durationMs / totalProcessed, 3) : 0d,
                Math.Round(totalProcessed * 1000d / durationMs, 2),
                Math.Round(memAfterMb - memBeforeMb, 2));
        }
        finally
        {
            await serverCts.CancelAsync();
            listener.Stop();
            try { await serverTask; } catch { }
        }
    }

    private static async Task<WorkerBenchmarkMetric> BenchmarkReconciliationProcessorAsync(
        IServiceProvider rootServices,
        WorkerBenchConfig config,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var staleIds = new List<Guid>();

        await using (var setupScope = rootServices.CreateAsyncScope())
        {
            var db = setupScope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            var usd = Currency.FromCode("USD");
            var merchant = Merchant.Create($"Worker Recon {Guid.NewGuid():N}"[..30], [usd], now, "mock");
            db.Merchants.Add(merchant);

            for (var i = 0; i < config.ReconciliationJobCount; i++)
            {
                var staleTime = now.AddMinutes(-30);
                var payment = Payment.Create(
                    merchant.Id,
                    Money.Positive(2500 + i, usd),
                    "mock",
                    staleTime,
                    $"WORKER-RECON-{Guid.NewGuid():N}"[..24]);
                payment.RecordAttempt(PaymentOperationType.Create, $"{payment.PublicId}:create", staleTime);
                payment.MarkProcessing($"mock_recon_{Guid.NewGuid():N}"[..24], "pending", staleTime.AddSeconds(1));
                staleIds.Add(payment.Id);
                db.Payments.Add(payment);
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        GC.Collect();
        var memBeforeMb = GC.GetTotalMemory(forceFullCollection: true) / (1024d * 1024d);
        var sw = Stopwatch.StartNew();

        await using var reconScope = rootServices.CreateAsyncScope();
        var recon = reconScope.ServiceProvider.GetRequiredService<IReconciliationProcessor>();
        var reconciled = await recon.ReconcilePendingAsync(config.ReconciliationJobCount + 50, cancellationToken);

        sw.Stop();
        var memAfterMb = GC.GetTotalMemory(forceFullCollection: false) / (1024d * 1024d);

        int backlog;
        await using (var verifyScope = rootServices.CreateAsyncScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            backlog = await db.Payments
                .AsNoTracking()
                .CountAsync(p => staleIds.Contains(p.Id) && p.Status == PaymentStatus.Processing, cancellationToken);
        }

        var durationMs = Math.Max(1d, sw.Elapsed.TotalMilliseconds);
        return new WorkerBenchmarkMetric(
            "ReconciliationProcessor",
            config.ReconciliationJobCount,
            reconciled,
            0,
            0,
            backlog,
            Math.Round(durationMs, 2),
            reconciled > 0 ? Math.Round(durationMs / reconciled, 3) : 0d,
            Math.Round(reconciled * 1000d / durationMs, 2),
            Math.Round(memAfterMb - memBeforeMb, 2));
    }

    private static int FindFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class LoopbackBenchmarkHttpSender(string loopbackUrl) : IWebhookHttpSender
    {
        private readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(5) };

        public async Task<WebhookSendResult> SendAsync(
            string destinationUrl,
            byte[] bodyBytes,
            WebhookSignatureHeaders signatureHeaders,
            CancellationToken cancellationToken = default)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, loopbackUrl)
            {
                Content = new ByteArrayContent(bodyBytes)
            };
            req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            req.Headers.TryAddWithoutValidation("X-Webhook-Signature", signatureHeaders.SignatureHeader);
            req.Headers.TryAddWithoutValidation("X-Webhook-Id", signatureHeaders.EventId);

            using var resp = await _httpClient.SendAsync(req, cancellationToken);
            var code = (int)resp.StatusCode;
            if (code is >= 200 and < 300)
            {
                return new WebhookSendResult(true, false, code, null);
            }

            return new WebhookSendResult(false, code >= 500 || code == 429, code, $"HTTP {code}");
        }
    }

    private sealed class WorkerHostEnv(string rootPath) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "PaymentGateway.PerformanceTests";
        public string ContentRootPath { get; set; } = rootPath;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
