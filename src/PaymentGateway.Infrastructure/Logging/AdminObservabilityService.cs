using System.Diagnostics;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Infrastructure.Persistence.Context;
using PaymentGateway.Infrastructure.Providers;

namespace PaymentGateway.Infrastructure.Logging;

/// <summary>
/// Admin observability aggregator combining detailed subsystem health checks, low-cardinality API & DB metrics,
/// Outbox/Webhook/Provider status, background worker heartbeats, and sanitized application logs.
/// </summary>
public sealed class AdminObservabilityService : IAdminObservabilityService
{
    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IClock _clock;
    private readonly IHostEnvironment _environment;
    private readonly IAdminMonitoringService _monitoringService;
    private readonly IApiMetricsTracker _apiMetrics;
    private readonly IDatabaseDiagnosticsTracker _dbDiagnostics;
    private readonly IApplicationLogStore _logStore;
    private readonly IValidator<AdminListApplicationLogsQuery> _logQueryValidator;
    private readonly IOptionsMonitor<RazorpayOptions> _razorpayOptions;

    public AdminObservabilityService(
        PaymentGatewayDbContext dbContext,
        IClock clock,
        IHostEnvironment environment,
        IAdminMonitoringService monitoringService,
        IApiMetricsTracker apiMetrics,
        IDatabaseDiagnosticsTracker dbDiagnostics,
        IApplicationLogStore logStore,
        IValidator<AdminListApplicationLogsQuery> logQueryValidator,
        IOptionsMonitor<RazorpayOptions> razorpayOptions)
    {
        _dbContext = dbContext;
        _clock = clock;
        _environment = environment;
        _monitoringService = monitoringService;
        _apiMetrics = apiMetrics;
        _dbDiagnostics = dbDiagnostics;
        _logStore = logStore;
        _logQueryValidator = logQueryValidator;
        _razorpayOptions = razorpayOptions;
    }

    public async Task<AdminObservabilitySummaryDto> GetSummaryAsync(CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;

        var workersHealth = await _monitoringService.GetWorkersHealthAsync(cancellationToken);

        var outboxStats = await _dbContext.OutboxMessages
            .AsNoTracking()
            .GroupBy(m => m.Status)
            .Select(g => new
            {
                Status = g.Key,
                Count = g.LongCount(),
                TotalRetries = g.Sum(x => (long)x.RetryCount)
            })
            .ToListAsync(cancellationToken);

        var outboxPending = outboxStats.Where(x => x.Status == OutboxMessageStatus.Pending).Sum(x => x.Count);
        var outboxProcessing = outboxStats.Where(x => x.Status == OutboxMessageStatus.Processing).Sum(x => x.Count);
        var outboxProcessed = outboxStats.Where(x => x.Status == OutboxMessageStatus.Processed).Sum(x => x.Count);
        var outboxFailed = outboxStats.Where(x => x.Status == OutboxMessageStatus.Failed).Sum(x => x.Count);
        var outboxTotalRetries = outboxStats.Sum(x => x.TotalRetries);
        var oldestOutboxPending = await _dbContext.OutboxMessages
            .AsNoTracking()
            .Where(m => m.Status == OutboxMessageStatus.Pending || m.Status == OutboxMessageStatus.Processing)
            .OrderBy(m => m.CreatedAtUtc)
            .Select(m => (DateTimeOffset?)m.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        var webhookStats = await _dbContext.WebhookDeliveries
            .AsNoTracking()
            .GroupBy(d => d.Status)
            .Select(g => new
            {
                Status = g.Key,
                Count = g.LongCount(),
                TotalRetries = g.Sum(x => x.AttemptCount > 1 ? (long)(x.AttemptCount - 1) : 0L)
            })
            .ToListAsync(cancellationToken);

        var whPending = webhookStats.Where(x => x.Status == WebhookDeliveryStatus.Pending).Sum(x => x.Count);
        var whRetrying = webhookStats.Where(x => x.Status == WebhookDeliveryStatus.Retrying).Sum(x => x.Count);
        var whSucceeded = webhookStats.Where(x => x.Status == WebhookDeliveryStatus.Succeeded).Sum(x => x.Count);
        var whFailedOrDead = webhookStats
            .Where(x => x.Status == WebhookDeliveryStatus.Failed || x.Status == WebhookDeliveryStatus.DeadLettered)
            .Sum(x => x.Count);
        var whTotalRetries = webhookStats.Sum(x => x.TotalRetries);

        var providerStats = await _dbContext.ProviderEvents
            .AsNoTracking()
            .GroupBy(e => new { e.Outcome, e.SignatureStatus })
            .Select(g => new
            {
                g.Key.Outcome,
                g.Key.SignatureStatus,
                Count = g.LongCount()
            })
            .ToListAsync(cancellationToken);

        var peTotal = providerStats.Sum(x => x.Count);
        var peProcessed = providerStats.Where(x => x.Outcome == ProviderEventOutcome.Processed).Sum(x => x.Count);
        var peDuplicate = providerStats.Where(x => x.Outcome == ProviderEventOutcome.IgnoredDuplicate).Sum(x => x.Count);
        var peInvalidSig = providerStats
            .Where(x => x.SignatureStatus == ProviderEventSignatureStatus.Invalid)
            .Sum(x => x.Count);
        var peFailed = providerStats
            .Where(x => x.Outcome == ProviderEventOutcome.Failed && x.SignatureStatus != ProviderEventSignatureStatus.Invalid)
            .Sum(x => x.Count);

        var outboxSummary = new AdminOutboxStatusSummaryDto(
            outboxPending,
            outboxProcessing,
            outboxProcessed,
            outboxFailed,
            outboxTotalRetries,
            oldestOutboxPending);

        var webhookSummary = new AdminWebhookDeliveryStatusSummaryDto(
            whPending,
            whRetrying,
            whSucceeded,
            whFailedOrDead,
            whTotalRetries);

        var providerSummary = new AdminProviderWebhookSummaryDto(
            peTotal,
            peProcessed,
            peDuplicate,
            peInvalidSig,
            peFailed);

        var health = await BuildDetailedHealthInternalAsync(
            workersHealth.Workers,
            outboxSummary,
            webhookSummary,
            now,
            cancellationToken);

        var (recentErrors, recentWarnings) = _logStore.CountRecentSeverities(now.AddHours(-24));

        return new AdminObservabilitySummaryDto(
            now,
            health,
            _apiMetrics.GetSnapshot(),
            _dbDiagnostics.GetSnapshot(),
            outboxSummary,
            webhookSummary,
            providerSummary,
            workersHealth.Workers,
            recentErrors,
            recentWarnings);
    }

    public async Task<AdminDetailedHealthDto> GetDetailedHealthAsync(CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        var workersHealth = await _monitoringService.GetWorkersHealthAsync(cancellationToken);

        var outboxCounts = await _dbContext.OutboxMessages
            .AsNoTracking()
            .Where(m => m.Status == OutboxMessageStatus.Pending || m.Status == OutboxMessageStatus.Failed)
            .GroupBy(m => m.Status)
            .Select(g => new { Status = g.Key, Count = g.LongCount() })
            .ToListAsync(cancellationToken);

        var oldestPendingOutbox = await _dbContext.OutboxMessages
            .AsNoTracking()
            .Where(m => m.Status == OutboxMessageStatus.Pending)
            .OrderBy(m => m.CreatedAtUtc)
            .Select(m => (DateTimeOffset?)m.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        var webhookCounts = await _dbContext.WebhookDeliveries
            .AsNoTracking()
            .Where(d => d.Status == WebhookDeliveryStatus.Failed || d.Status == WebhookDeliveryStatus.DeadLettered || d.Status == WebhookDeliveryStatus.Retrying)
            .GroupBy(d => d.Status)
            .Select(g => new { Status = g.Key, Count = g.LongCount() })
            .ToListAsync(cancellationToken);

        var outboxSummary = new AdminOutboxStatusSummaryDto(
            outboxCounts.Where(x => x.Status == OutboxMessageStatus.Pending).Sum(x => x.Count),
            0,
            0,
            outboxCounts.Where(x => x.Status == OutboxMessageStatus.Failed).Sum(x => x.Count),
            0,
            oldestPendingOutbox);

        var webhookSummary = new AdminWebhookDeliveryStatusSummaryDto(
            0,
            webhookCounts.Where(x => x.Status == WebhookDeliveryStatus.Retrying).Sum(x => x.Count),
            0,
            webhookCounts.Where(x => x.Status == WebhookDeliveryStatus.Failed || x.Status == WebhookDeliveryStatus.DeadLettered).Sum(x => x.Count),
            0);

        return await BuildDetailedHealthInternalAsync(workersHealth.Workers, outboxSummary, webhookSummary, now, cancellationToken);
    }

    public async Task<PagedResult<AdminApplicationLogEntryDto>> ListApplicationLogsAsync(
        AdminListApplicationLogsQuery query,
        CancellationToken cancellationToken = default)
    {
        await _logQueryValidator.ValidateAndThrowAsync(query, cancellationToken);
        return _logStore.Query(query);
    }

    private async Task<AdminDetailedHealthDto> BuildDetailedHealthInternalAsync(
        IReadOnlyCollection<AdminWorkerHealthDto> workers,
        AdminOutboxStatusSummaryDto outbox,
        AdminWebhookDeliveryStatusSummaryDto webhooks,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var items = new List<AdminDependencyHealthItemDto>
        {
            new("api-liveness", "Healthy", 0.1, "PaymentGateway.API process is responsive.")
        };

        var dbSw = Stopwatch.StartNew();
        bool canConnect;
        try
        {
            canConnect = await _dbContext.Database.CanConnectAsync(cancellationToken);
        }
        catch
        {
            canConnect = false;
        }
        dbSw.Stop();

        items.Add(new AdminDependencyHealthItemDto(
            "sqlserver",
            canConnect ? "Healthy" : "Unhealthy",
            Math.Round(dbSw.Elapsed.TotalMilliseconds, 2),
            canConnect ? "SQL Server connection established cleanly." : "SQL Server database unreachable."));

        var liveWorkers = workers.Count(w => w.IsHeartbeatLive && string.Equals(w.CurrentStatus, "Healthy", StringComparison.OrdinalIgnoreCase));
        var workerStatus = !canConnect
            ? "Unavailable"
            : liveWorkers == workers.Count && workers.Count > 0
                ? "Healthy"
                : liveWorkers > 0
                    ? "Degraded"
                    : "Degraded";
        items.Add(new AdminDependencyHealthItemDto(
            "background-workers",
            workerStatus,
            0.0,
            liveWorkers == workers.Count
                ? $"All {workers.Count} background workers reporting live heartbeats."
                : $"{liveWorkers}/{workers.Count} background workers reporting live heartbeats."));

        var outboxStatus = outbox.Failed > 0
            ? "Degraded"
            : (outbox.OldestPendingAtUtc.HasValue && (now - outbox.OldestPendingAtUtc.Value) > TimeSpan.FromMinutes(5))
                ? "Degraded"
                : "Healthy";
        items.Add(new AdminDependencyHealthItemDto(
            "outbox-processing",
            outboxStatus,
            0.0,
            $"Pending: {outbox.Pending}, Processing: {outbox.Processing}, Failed: {outbox.Failed}."));

        var webhookStatus = webhooks.FailedOrDeadLettered > 0 ? "Degraded" : "Healthy";
        items.Add(new AdminDependencyHealthItemDto(
            "webhook-processing",
            webhookStatus,
            0.0,
            $"Retrying: {webhooks.Retrying}, Failed/Dead-lettered: {webhooks.FailedOrDeadLettered}."));

        var razorpay = _razorpayOptions.CurrentValue;
        if (razorpay.Enabled)
        {
            var configured = !string.IsNullOrWhiteSpace(razorpay.KeyId) && !string.IsNullOrWhiteSpace(razorpay.KeySecret);
            items.Add(new AdminDependencyHealthItemDto(
                "payment-provider",
                configured ? "Healthy" : "Degraded",
                0.0,
                configured
                    ? $"Razorpay ({razorpay.Mode}) configured alongside MockProvider."
                    : "Razorpay enabled but credentials incomplete; MockProvider remains operational."));
        }
        else
        {
            items.Add(new AdminDependencyHealthItemDto(
                "payment-provider",
                "Healthy",
                0.0,
                "MockProvider active; optional live PSP integration disabled for local operation."));
        }

        var overall = items.Any(x => x.Status == "Unhealthy")
            ? "Unhealthy"
            : items.Any(x => x.Status == "Degraded")
                ? "Degraded"
                : "Healthy";

        return new AdminDetailedHealthDto(
            overall,
            now,
            "PaymentGateway.API",
            _environment.EnvironmentName,
            items);
    }
}
