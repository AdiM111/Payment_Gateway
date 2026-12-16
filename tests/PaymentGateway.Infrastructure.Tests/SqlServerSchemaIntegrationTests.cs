using Microsoft.EntityFrameworkCore;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.ValueObjects;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Tests;

public sealed class SqlServerSchemaIntegrationTests : IAsyncLifetime
{
    private readonly string _databaseName = $"PaymentGatewayDb_Test_{Guid.NewGuid():N}";
    private DbContextOptions<PaymentGatewayDbContext> _dbOptions = null!;

    public async Task InitializeAsync()
    {
        var connectionString =
            $"Server=localhost;Database={_databaseName};Integrated Security=True;TrustServerCertificate=True;";

        _dbOptions = new DbContextOptionsBuilder<PaymentGatewayDbContext>()
            .UseSqlServer(connectionString, sql =>
                sql.MigrationsAssembly(typeof(PaymentGatewayDbContext).Assembly.FullName))
            .Options;

        await using var context = new PaymentGatewayDbContext(_dbOptions);
        await context.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await using var context = new PaymentGatewayDbContext(_dbOptions);
        await context.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task IdempotencyRecord_DuplicateMerchantAndKeyHash_ShouldViolateUniqueConstraint()
    {
        var now = DateTimeOffset.UtcNow;
        var merchant = Merchant.Create("Acme Store", [Currency.FromCode("USD")], now);

        await using (var setup = new PaymentGatewayDbContext(_dbOptions))
        {
            setup.Merchants.Add(merchant);
            setup.IdempotencyRecords.Add(IdempotencyRecord.Create(
                merchant.Id,
                "create_payment",
                "hash_key_1",
                "req_hash_1",
                now,
                now.AddHours(24)));
            await setup.SaveChangesAsync();
        }

        await using var duplicateContext = new PaymentGatewayDbContext(_dbOptions);
        duplicateContext.IdempotencyRecords.Add(IdempotencyRecord.Create(
            merchant.Id,
            "create_payment",
            "hash_key_1",
            "req_hash_1",
            now,
            now.AddHours(24)));

        await Assert.ThrowsAsync<DbUpdateException>(() => duplicateContext.SaveChangesAsync());
    }

    [Fact]
    public async Task ProviderEvent_DuplicateProviderAndEventId_ShouldViolateUniqueConstraint()
    {
        var now = DateTimeOffset.UtcNow;

        await using (var setup = new PaymentGatewayDbContext(_dbOptions))
        {
            setup.ProviderEvents.Add(ProviderEvent.Receive(
                "mockpsp",
                "evt_12345",
                "payment.captured",
                ProviderEventSignatureStatus.Valid,
                "{}",
                now));
            await setup.SaveChangesAsync();
        }

        await using var duplicateContext = new PaymentGatewayDbContext(_dbOptions);
        duplicateContext.ProviderEvents.Add(ProviderEvent.Receive(
            "mockpsp",
            "evt_12345",
            "payment.captured",
            ProviderEventSignatureStatus.Valid,
            "{}",
            now));

        await Assert.ThrowsAsync<DbUpdateException>(() => duplicateContext.SaveChangesAsync());
    }

    [Fact]
    public async Task Payment_MerchantReference_ShouldBeUniqueWhenProvidedAndAllowMultipleNulls()
    {
        var now = DateTimeOffset.UtcNow;
        var usd = Currency.FromCode("USD");
        var merchant = Merchant.Create("Ref Store", [usd], now);

        await using (var setup = new PaymentGatewayDbContext(_dbOptions))
        {
            setup.Merchants.Add(merchant);
            setup.Payments.Add(Payment.Create(merchant.Id, Money.Positive(1000, usd), "mock", now, merchantReference: null));
            setup.Payments.Add(Payment.Create(merchant.Id, Money.Positive(2000, usd), "mock", now, merchantReference: null));
            setup.Payments.Add(Payment.Create(merchant.Id, Money.Positive(3000, usd), "mock", now, merchantReference: "ORDER-999"));
            await setup.SaveChangesAsync();
        }

        await using var duplicateContext = new PaymentGatewayDbContext(_dbOptions);
        duplicateContext.Payments.Add(Payment.Create(merchant.Id, Money.Positive(4000, usd), "mock", now, merchantReference: "ORDER-999"));

        await Assert.ThrowsAsync<DbUpdateException>(() => duplicateContext.SaveChangesAsync());
    }

    [Fact]
    public async Task Payment_And_Refund_Relationships_ShouldPersistAndEnforceCheckConstraints()
    {
        var now = DateTimeOffset.UtcNow;
        var usd = Currency.FromCode("USD");
        var merchant = Merchant.Create("Rel Store", [usd], now);
        var payment = Payment.Create(merchant.Id, Money.Positive(5000, usd), "mock", now, "ORD-REL-1");
        payment.RecordAttempt(PaymentOperationType.Capture, "prov_idem_1", now);
        payment.Capture(5000, "psp_123", "captured", now.AddSeconds(1));
        var refund = payment.CreateRefund(Money.Positive(2000, usd), "ref_idem_1", now.AddSeconds(2), "Customer request");

        await using (var setup = new PaymentGatewayDbContext(_dbOptions))
        {
            setup.Merchants.Add(merchant);
            setup.Payments.Add(payment);
            await setup.SaveChangesAsync();
        }

        await using (var verify = new PaymentGatewayDbContext(_dbOptions))
        {
            var loaded = await verify.Payments
                .Include(p => p.Attempts)
                .Include(p => p.Refunds)
                .SingleAsync(p => p.Id == payment.Id);

            Assert.Single(loaded.Attempts);
            Assert.Single(loaded.Refunds);
            Assert.Equal(refund.Id, loaded.Refunds.Single().Id);

            // Verify SQL Server check constraint rejects non-positive payment amounts directly at DB layer
            await Assert.ThrowsAnyAsync<Exception>(() =>
                verify.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO Payments (
                        Id, PublicId, MerchantId, AmountMinorUnits, CurrencyCode,
                        CapturedMinorUnits, RefundedMinorUnits, Status, Provider, CreatedAtUtc)
                    VALUES ({0}, {1}, {2}, 0, 'USD', 0, 0, 'Created', 'mock', SYSUTCDATETIME())
                    """,
                    Guid.NewGuid(),
                    "pay_invalid_check",
                    merchant.Id));
        }
    }

    [Fact]
    public async Task Payment_OptimisticConcurrency_ShouldThrowOnConcurrentModification()
    {
        var now = DateTimeOffset.UtcNow;
        var usd = Currency.FromCode("USD");
        var merchant = Merchant.Create("Concurrency Store", [usd], now);
        var payment = Payment.Create(merchant.Id, Money.Positive(5000, usd), "mock", now, "ORD-CONC-1");

        await using (var setup = new PaymentGatewayDbContext(_dbOptions))
        {
            setup.Merchants.Add(merchant);
            setup.Payments.Add(payment);
            await setup.SaveChangesAsync();
        }

        await using var ctx1 = new PaymentGatewayDbContext(_dbOptions);
        await using var ctx2 = new PaymentGatewayDbContext(_dbOptions);

        var p1 = await ctx1.Payments.SingleAsync(p => p.Id == payment.Id);
        var p2 = await ctx2.Payments.SingleAsync(p => p.Id == payment.Id);

        p1.Authorize("psp_1", "authorized", now.AddSeconds(1));
        await ctx1.SaveChangesAsync();

        p2.Fail("timeout", "Provider timed out", null, "failed", now.AddSeconds(2));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => ctx2.SaveChangesAsync());
    }
}
