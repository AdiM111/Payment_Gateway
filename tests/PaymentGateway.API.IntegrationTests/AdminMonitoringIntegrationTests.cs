using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PaymentGateway.API.Security;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Features.Merchants;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.API.IntegrationTests;

public sealed class AdminMonitoringIntegrationTests : IAsyncLifetime
{
    private const string TestAdminKey = "dev-test-admin-phase79-key-123456";
    private readonly string _databaseName = $"PaymentGatewayDb_Phase79Test_{Guid.NewGuid():N}";
    private WebApplicationFactory<Program> _factory = null!;

    private string _merchantPublicId = string.Empty;
    private string _merchantKey = string.Empty;
    private string _pendingPaymentId = string.Empty;
    private string _timeoutPaymentId = string.Empty;
    private Guid _outboxId;
    private Guid _orphanEventId;

    public async Task InitializeAsync()
    {
        var connectionString =
            $"Server=localhost;Database={_databaseName};Integrated Security=True;TrustServerCertificate=True;";

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<DbContextOptions<PaymentGatewayDbContext>>();
                    services.AddDbContext<PaymentGatewayDbContext>(options =>
                        options.UseSqlServer(connectionString, sql =>
                            sql.MigrationsAssembly(typeof(PaymentGatewayDbContext).Assembly.FullName)));

                    services.PostConfigure<AdminAuthOptions>(options =>
                    {
                        options.Enabled = true;
                        options.AllowStaticProvisioningKey = true;
                        options.RequireMfaInProduction = true;
                        options.ProvisioningKey = TestAdminKey;
                    });
                });
            });

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            await db.Database.MigrateAsync();
        }

        using var admin = CreateAdminClient();
        var mResp = await admin.PostAsJsonAsync("/api/v1/admin/merchants", new CreateMerchantRequest(
            "Phase79 Observability Corp",
            ["USD"],
            "mock"));
        mResp.EnsureSuccessStatusCode();
        _merchantPublicId = (await mResp.Content.ReadFromJsonAsync<MerchantDto>())!.PublicId;

        var keyResp = await admin.PostAsJsonAsync(
            $"/api/v1/admin/merchants/{_merchantPublicId}/credentials",
            new CreateApiCredentialRequest(
                "Monitoring Key",
                [GatewayScopes.PaymentsRead, GatewayScopes.PaymentsWrite],
                Environment: "Test"));
        keyResp.EnsureSuccessStatusCode();
        _merchantKey = (await keyResp.Content.ReadFromJsonAsync<CreatedApiCredentialDto>())!.PlaintextApiKey;

        using var merchant = CreateMerchantClient(_merchantKey);

        // Create a Pending payment
        using var pendReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/payments")
        {
            Content = JsonContent.Create(new CreatePaymentRequest(1500, "USD", MerchantReference: "ORD-mock_pending-79"))
        };
        pendReq.Headers.Add("Idempotency-Key", "idem-p79-pend-1");
        var pendResp = await merchant.SendAsync(pendReq);
        Assert.Equal(HttpStatusCode.Accepted, pendResp.StatusCode);
        _pendingPaymentId = (await pendResp.Content.ReadFromJsonAsync<PaymentDto>())!.PublicId;

        // Create a Timeout/Unknown payment (triggers Mismatch reconciliation record)
        using var timeoutReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/payments")
        {
            Content = JsonContent.Create(new CreatePaymentRequest(2500, "USD", MerchantReference: "ORD-mock_timeout-79"))
        };
        timeoutReq.Headers.Add("Idempotency-Key", "idem-p79-timeout-1");
        var timeoutResp = await merchant.SendAsync(timeoutReq);
        Assert.Equal(HttpStatusCode.Accepted, timeoutResp.StatusCode);
        _timeoutPaymentId = (await timeoutResp.Content.ReadFromJsonAsync<PaymentDto>())!.PublicId;

        // Seed an unlinked failed ProviderEvent + sensitive-looking AuditEntry detail for redaction tests
        using var scope2 = _factory.Services.CreateScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        var orphanEvt = ProviderEvent.Receive(
            "mock",
            $"evt_orphan_{Guid.NewGuid():N}",
            "payment.failed",
            ProviderEventSignatureStatus.Invalid,
            "{\"event\":\"failed\"}",
            DateTimeOffset.UtcNow);
        orphanEvt.MarkFailed("Signature mismatch key=pg_live_111122223333.LEAKSECRETVALUE", DateTimeOffset.UtcNow);
        db2.ProviderEvents.Add(orphanEvt);

        db2.AuditEntries.Add(AuditEntry.Record(
            actor: "admin:phase79",
            action: "diagnostic.checked",
            resourceType: "System",
            resourceId: "sys_01",
            outcome: "success",
            utcNow: DateTimeOffset.UtcNow,
            correlationId: "corr-p79",
            details: "token=pg_test_123456789012.RAWSECRETTOHIDE Password=HiddenSqlPass!\n   at Stack.Leak()"));

        await db2.SaveChangesAsync();

        _orphanEventId = orphanEvt.Id;
        _outboxId = await db2.OutboxMessages.AsNoTracking().Select(m => m.Id).FirstAsync();
    }

    public async Task DisposeAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        await db.Database.EnsureDeletedAsync();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task AdminMonitoring_Endpoints_ShouldEnforceAdminOnlyAuthorization()
    {
        using var anon = _factory.CreateClient();
        using var merchant = CreateMerchantClient(_merchantKey);

        string[] adminRoutes =
        [
            "/api/v1/admin/audit-logs",
            $"/api/v1/admin/outbox/{_outboxId}",
            "/api/v1/admin/outbox",
            "/api/v1/admin/reconciliation",
            $"/api/v1/admin/reconciliation/{_timeoutPaymentId}",
            "/api/v1/admin/workers/health"
        ];

        foreach (var route in adminRoutes)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(route)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await merchant.GetAsync(route)).StatusCode);
        }

        // System health endpoints work as designed
        var liveResp = await anon.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, liveResp.StatusCode);

        var readyResp = await anon.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, readyResp.StatusCode);
        var readyJson = await readyResp.Content.ReadAsStringAsync();
        Assert.Contains("sqlserver", readyJson, StringComparison.OrdinalIgnoreCase);

        var infoResp = await anon.GetAsync("/api/v1/system/info");
        Assert.Equal(HttpStatusCode.OK, infoResp.StatusCode);
        var infoJson = await infoResp.Content.ReadAsStringAsync();
        Assert.Contains("PaymentGateway.API", infoJson, StringComparison.Ordinal);
        Assert.DoesNotContain("Integrated Security", infoJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AdminMonitoring_AuditLogsOutboxAndReconciliation_ShouldFilterPaginateAndRedact()
    {
        using var admin = CreateAdminClient();

        // 1. Audit Logs filtering, pagination, and secret redaction
        var auditPage1 = await admin.GetFromJsonAsync<PagedResult<AdminAuditLogSummaryDto>>(
            "/api/v1/admin/audit-logs?pageSize=2");
        Assert.NotNull(auditPage1);
        Assert.Equal(2, auditPage1!.Items.Count);
        Assert.True(auditPage1.HasMore);

        var filteredAudit = await admin.GetFromJsonAsync<PagedResult<AdminAuditLogSummaryDto>>(
            "/api/v1/admin/audit-logs?actorType=Admin&action=diagnostic.checked");
        Assert.NotNull(filteredAudit);
        var auditEntry = Assert.Single(filteredAudit!.Items);
        Assert.Equal("Admin", auditEntry.ActorType);

        var auditDetailResp = await admin.GetAsync($"/api/v1/admin/audit-logs/{auditEntry.Id}");
        auditDetailResp.EnsureSuccessStatusCode();
        var auditDetailJson = await auditDetailResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("RAWSECRETTOHIDE", auditDetailJson, StringComparison.Ordinal);
        Assert.DoesNotContain("HiddenSqlPass!", auditDetailJson, StringComparison.Ordinal);
        Assert.DoesNotContain("Stack.Leak", auditDetailJson, StringComparison.Ordinal);
        var auditDetail = await auditDetailResp.Content.ReadFromJsonAsync<AdminAuditLogDetailsDto>();
        Assert.Contains("[REDACTED]", auditDetail!.DetailsSummary ?? string.Empty, StringComparison.Ordinal);

        // 2. Outbox listing & details
        var outboxPage = await admin.GetFromJsonAsync<PagedResult<AdminOutboxSummaryDto>>(
            "/api/v1/admin/outbox?pageSize=10");
        Assert.NotNull(outboxPage);
        Assert.NotEmpty(outboxPage!.Items);

        var outboxDetails = await admin.GetFromJsonAsync<AdminOutboxDetailsDto>(
            $"/api/v1/admin/outbox/{_outboxId}");
        Assert.NotNull(outboxDetails);
        Assert.Equal(_outboxId, outboxDetails!.Id);
        Assert.False(string.IsNullOrWhiteSpace(outboxDetails.SanitizedPayloadSummary));

        // 3. Reconciliation listing & details (Mismatch + Pending + Failed orphan event)
        var recPage = await admin.GetFromJsonAsync<PagedResult<AdminReconciliationSummaryDto>>(
            "/api/v1/admin/reconciliation?pageSize=20");
        Assert.NotNull(recPage);
        Assert.Contains(recPage!.Items, r => r.ReconciliationId == _pendingPaymentId && r.ReconciliationResult == "Pending");
        Assert.Contains(recPage.Items, r => r.ReconciliationId == _timeoutPaymentId && r.ReconciliationResult == "Mismatch" && r.HasMismatch);
        Assert.Contains(recPage.Items, r => r.ReconciliationId == $"evt:{_orphanEventId:D}" && r.ReconciliationResult == "Failed");

        var recDetailsResp = await admin.GetAsync($"/api/v1/admin/reconciliation/{_timeoutPaymentId}");
        recDetailsResp.EnsureSuccessStatusCode();
        var recDetails = (await recDetailsResp.Content.ReadFromJsonAsync<AdminReconciliationDetailsDto>())!;
        Assert.True(recDetails.HasMismatch);
        Assert.NotEmpty(recDetails.RecentAttempts);

        // Orphan ProviderEvent failure reason must also be sanitized
        var evtDetailsJson = await admin.GetStringAsync($"/api/v1/admin/reconciliation/evt:{_orphanEventId:D}");
        Assert.DoesNotContain("LEAKSECRETVALUE", evtDetailsJson, StringComparison.Ordinal);

        // Invalid filter validation returns 400
        var invalidResp = await admin.GetAsync("/api/v1/admin/audit-logs?actorType=FakeActor");
        Assert.Equal(HttpStatusCode.BadRequest, invalidResp.StatusCode);
    }

    [Fact]
    public async Task AdminMonitoring_WorkersHealth_ShouldNotFakeHealthAndShouldReflectRealHeartbeats()
    {
        using var admin = CreateAdminClient();

        // Without running worker heartbeats, workers must report Unavailable rather than fake Healthy
        var before = await admin.GetFromJsonAsync<AdminWorkersHealthResponseDto>("/api/v1/admin/workers/health");
        Assert.NotNull(before);
        Assert.Equal(3, before!.Workers.Count);
        Assert.All(before.Workers, w =>
        {
            Assert.Equal("Unavailable", w.CurrentStatus);
            Assert.False(w.IsHeartbeatLive);
            Assert.Null(w.LastExecutionAtUtc);
        });
        var outboxBefore = before.Workers.Single(w => w.WorkerName == "OutboxWorker");
        Assert.True(outboxBefore.PendingWorkload >= 1);

        // Record real heartbeats through IWorkerHeartbeatRecorder
        using (var scope = _factory.Services.CreateScope())
        {
            var recorder = scope.ServiceProvider.GetRequiredService<IWorkerHeartbeatRecorder>();
            await recorder.RecordSuccessAsync("OutboxWorker", 5, 3);
            await recorder.RecordFailureAsync(
                "ReconciliationWorker",
                30,
                new InvalidOperationException("Gateway timeout Password=SecretDbPass!"));
        }

        var after = await admin.GetFromJsonAsync<AdminWorkersHealthResponseDto>("/api/v1/admin/workers/health");
        Assert.NotNull(after);
        var outboxAfter = after!.Workers.Single(w => w.WorkerName == "OutboxWorker");
        Assert.Equal("Healthy", outboxAfter.CurrentStatus);
        Assert.True(outboxAfter.IsHeartbeatLive);
        Assert.NotNull(outboxAfter.LastExecutionAtUtc);
        Assert.Equal(3, outboxAfter.LastBatchProcessedCount);

        var recAfter = after.Workers.Single(w => w.WorkerName == "ReconciliationWorker");
        Assert.Equal("Degraded", recAfter.CurrentStatus);
        Assert.True(recAfter.IsHeartbeatLive);
        Assert.NotNull(recAfter.LastErrorSummary);
        Assert.DoesNotContain("SecretDbPass!", recAfter.LastErrorSummary!, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", recAfter.LastErrorSummary!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AdminBackups_CapabilitiesAndHistory_ShouldEnforceAuthAndNeverExposeCredentials()
    {
        using var anon = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/v1/admin/backups/capabilities")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/v1/admin/backups/history")).StatusCode);

        using var merchant = CreateMerchantClient(_merchantKey);
        Assert.Equal(HttpStatusCode.Unauthorized, (await merchant.GetAsync("/api/v1/admin/backups/capabilities")).StatusCode);

        using var admin = CreateAdminClient();
        var capsJson = await admin.GetStringAsync("/api/v1/admin/backups/capabilities");
        Assert.DoesNotContain("Integrated Security", capsJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Password=", capsJson, StringComparison.OrdinalIgnoreCase);

        var caps = System.Text.Json.JsonSerializer.Deserialize<DatabaseCapabilitiesDto>(
            capsJson,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        Assert.NotNull(caps);
        Assert.True(caps!.SupportsDifferentialBackup);
        Assert.False(string.IsNullOrWhiteSpace(caps.RecoveryModel));

        var history = await admin.GetFromJsonAsync<PagedResult<DatabaseBackupRecordDto>>("/api/v1/admin/backups/history");
        Assert.NotNull(history);
    }

    private HttpClient CreateAdminClient()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Admin-Key", TestAdminKey);
        return client;
    }

    private HttpClient CreateMerchantClient(string plaintextKey)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", plaintextKey);
        return client;
    }
}
