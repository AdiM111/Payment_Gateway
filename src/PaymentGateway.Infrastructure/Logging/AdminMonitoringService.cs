using System.Text;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Exceptions;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Application.Validators;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Infrastructure.Persistence.Context;
using PaymentGateway.Infrastructure.Webhooks;

namespace PaymentGateway.Infrastructure.Logging;

/// <summary>
/// Read-only Admin observability service for Audit Logs, Transactional Outbox, Reconciliation Diagnostics, and Worker Health.
/// Sanitizes all diagnostic output and never fabricates unavailable worker health signals.
/// </summary>
public sealed class AdminMonitoringService : IAdminMonitoringService
{
    private static readonly string[] KnownWorkerNames =
        ["OutboxWorker", "WebhookDeliveryWorker", "ReconciliationWorker"];

    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IClock _clock;
    private readonly IOptionsMonitor<ReconciliationOptions> _reconciliationOptions;
    private readonly IValidator<AdminListAuditLogsQuery> _auditValidator;
    private readonly IValidator<AdminListOutboxQuery> _outboxValidator;
    private readonly IValidator<AdminListReconciliationQuery> _reconciliationValidator;

    public AdminMonitoringService(
        PaymentGatewayDbContext dbContext,
        IClock clock,
        IOptionsMonitor<ReconciliationOptions> reconciliationOptions,
        IValidator<AdminListAuditLogsQuery> auditValidator,
        IValidator<AdminListOutboxQuery> outboxValidator,
        IValidator<AdminListReconciliationQuery> reconciliationValidator)
    {
        _dbContext = dbContext;
        _clock = clock;
        _reconciliationOptions = reconciliationOptions;
        _auditValidator = auditValidator;
        _outboxValidator = outboxValidator;
        _reconciliationValidator = reconciliationValidator;
    }

    public async Task<PagedResult<AdminAuditLogSummaryDto>> ListAuditLogsAsync(
        AdminListAuditLogsQuery query,
        CancellationToken cancellationToken = default)
    {
        await _auditValidator.ValidateAndThrowAsync(query, cancellationToken);

        var pageSize = Math.Clamp(query.PageSize, 1, PageRequestValidator.MaxPageSize);
        var offset = DecodeOffsetCursor(query.Cursor);

        var joined =
            from a in _dbContext.AuditEntries.AsNoTracking()
            join m in _dbContext.Merchants.AsNoTracking() on a.MerchantId equals m.Id into merchantGroup
            from merchant in merchantGroup.DefaultIfEmpty()
            select new { Entry = a, Merchant = merchant };

        if (!string.IsNullOrWhiteSpace(query.MerchantPublicId))
        {
            var merchantPublicId = query.MerchantPublicId.Trim();
            joined = joined.Where(x => x.Merchant != null && x.Merchant.PublicId == merchantPublicId);
        }

        if (!string.IsNullOrWhiteSpace(query.ActorType))
        {
            var actorType = query.ActorType.Trim().ToLowerInvariant();
            joined = actorType switch
            {
                "admin" => joined.Where(x => x.Entry.Actor.StartsWith("admin:")),
                "worker" => joined.Where(x => x.Entry.Actor.StartsWith("worker:")),
                "providerwebhook" => joined.Where(x => x.Entry.Actor.StartsWith("webhook:")),
                "merchant" => joined.Where(x =>
                    x.Entry.Actor.StartsWith("api_key:") ||
                    x.Entry.Actor.StartsWith("merchant:") ||
                    x.Entry.Actor.StartsWith("mrc_")),
                _ => joined.Where(x =>
                    !x.Entry.Actor.StartsWith("admin:") &&
                    !x.Entry.Actor.StartsWith("worker:") &&
                    !x.Entry.Actor.StartsWith("webhook:") &&
                    !x.Entry.Actor.StartsWith("api_key:") &&
                    !x.Entry.Actor.StartsWith("merchant:") &&
                    !x.Entry.Actor.StartsWith("mrc_"))
            };
        }

        if (!string.IsNullOrWhiteSpace(query.Action))
        {
            var actionTerm = query.Action.Trim();
            joined = joined.Where(x => x.Entry.Action.Contains(actionTerm));
        }

        if (!string.IsNullOrWhiteSpace(query.ResourceType))
        {
            var resType = query.ResourceType.Trim();
            joined = joined.Where(x => x.Entry.ResourceType == resType);
        }

        if (!string.IsNullOrWhiteSpace(query.Outcome))
        {
            var outcome = query.Outcome.Trim();
            joined = joined.Where(x => x.Entry.Outcome == outcome);
        }

        if (query.FromUtc.HasValue)
        {
            var from = query.FromUtc.Value;
            joined = joined.Where(x => x.Entry.TimestampUtc >= from);
        }

        if (query.ToUtc.HasValue)
        {
            var to = query.ToUtc.Value;
            joined = joined.Where(x => x.Entry.TimestampUtc <= to);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            var parsedGuid = Guid.TryParse(term, out var idSearch);
            joined = joined.Where(x =>
                (parsedGuid && x.Entry.Id == idSearch) ||
                x.Entry.Actor.Contains(term) ||
                x.Entry.Action.Contains(term) ||
                x.Entry.ResourceType.Contains(term) ||
                x.Entry.ResourceId.Contains(term) ||
                (x.Entry.CorrelationId != null && x.Entry.CorrelationId.Contains(term)) ||
                (x.Merchant != null && (x.Merchant.Name.Contains(term) || x.Merchant.PublicId.Contains(term))));
        }

        var ascending = string.Equals(query.SortDirection, "asc", StringComparison.OrdinalIgnoreCase);
        var ordered = ascending
            ? joined.OrderBy(x => x.Entry.TimestampUtc).ThenBy(x => x.Entry.Id)
            : joined.OrderByDescending(x => x.Entry.TimestampUtc).ThenByDescending(x => x.Entry.Id);

        var rows = await ordered
            .Skip(offset)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > pageSize;
        var nextCursor = hasMore ? EncodeOffsetCursor(offset + pageSize) : null;

        var items = rows.Take(pageSize)
            .Select(x => ToAuditSummaryDto(x.Entry, x.Merchant?.PublicId, x.Merchant?.Name))
            .ToArray();

        return new PagedResult<AdminAuditLogSummaryDto>(items, pageSize, nextCursor, hasMore);
    }

    public async Task<AdminAuditLogDetailsDto> GetAuditLogDetailsAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var row = await (
            from a in _dbContext.AuditEntries.AsNoTracking()
            join m in _dbContext.Merchants.AsNoTracking() on a.MerchantId equals m.Id into merchantGroup
            from merchant in merchantGroup.DefaultIfEmpty()
            where a.Id == id
            select new { Entry = a, Merchant = merchant })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("audit_log_not_found", $"Audit entry '{id}' was not found.");

        return new AdminAuditLogDetailsDto(
            row.Entry.Id,
            row.Merchant?.PublicId,
            row.Merchant?.Name,
            DiagnosticSanitizer.SanitizeText(row.Entry.Actor, 128) ?? row.Entry.Actor,
            ClassifyActorType(row.Entry.Actor),
            row.Entry.Action,
            row.Entry.ResourceType,
            row.Entry.ResourceId,
            row.Entry.Outcome,
            row.Entry.CorrelationId,
            row.Entry.TimestampUtc,
            DiagnosticSanitizer.SanitizeText(row.Entry.Details, 1000));
    }

    public async Task<PagedResult<AdminOutboxSummaryDto>> ListOutboxMessagesAsync(
        AdminListOutboxQuery query,
        CancellationToken cancellationToken = default)
    {
        await _outboxValidator.ValidateAndThrowAsync(query, cancellationToken);

        var pageSize = Math.Clamp(query.PageSize, 1, PageRequestValidator.MaxPageSize);
        var offset = DecodeOffsetCursor(query.Cursor);

        var q = _dbContext.OutboxMessages.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Status) &&
            Enum.TryParse<OutboxMessageStatus>(query.Status.Trim(), ignoreCase: true, out var statusFilter))
        {
            q = q.Where(m => m.Status == statusFilter);
        }

        if (!string.IsNullOrWhiteSpace(query.EventType))
        {
            var eventTerm = query.EventType.Trim();
            q = q.Where(m => m.EventType.Contains(eventTerm));
        }

        if (query.FromUtc.HasValue)
        {
            var from = query.FromUtc.Value;
            q = q.Where(m => m.CreatedAtUtc >= from);
        }

        if (query.ToUtc.HasValue)
        {
            var to = query.ToUtc.Value;
            q = q.Where(m => m.CreatedAtUtc <= to);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            var parsedGuid = Guid.TryParse(term, out var guidSearch);
            q = q.Where(m =>
                (parsedGuid && (m.Id == guidSearch || m.AggregateId == guidSearch)) ||
                m.EventType.Contains(term) ||
                m.AggregateType.Contains(term) ||
                (m.CorrelationId != null && m.CorrelationId.Contains(term)));
        }

        var ascending = string.Equals(query.SortDirection, "asc", StringComparison.OrdinalIgnoreCase);
        var ordered = ascending
            ? q.OrderBy(m => m.CreatedAtUtc).ThenBy(m => m.Id)
            : q.OrderByDescending(m => m.CreatedAtUtc).ThenByDescending(m => m.Id);

        var rows = await ordered
            .Skip(offset)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > pageSize;
        var nextCursor = hasMore ? EncodeOffsetCursor(offset + pageSize) : null;

        var items = rows.Take(pageSize)
            .Select(ToOutboxSummaryDto)
            .ToArray();

        return new PagedResult<AdminOutboxSummaryDto>(items, pageSize, nextCursor, hasMore);
    }

    public async Task<AdminOutboxDetailsDto> GetOutboxMessageDetailsAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var message = await _dbContext.OutboxMessages
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.Id == id, cancellationToken)
            ?? throw new NotFoundException("outbox_message_not_found", $"Outbox message '{id}' was not found.");

        var deliveries = await (
            from d in _dbContext.WebhookDeliveries.AsNoTracking()
            join ep in _dbContext.MerchantWebhookEndpoints.AsNoTracking() on d.MerchantWebhookEndpointId equals ep.Id
            where d.OutboxMessageId == id
            orderby d.CreatedAtUtc descending
            select new AdminOutboxDeliveryLinkDto(
                d.Id,
                ep.PublicId,
                d.EventType,
                d.Status.ToString(),
                d.AttemptCount,
                d.LastResponseStatusCode,
                d.NextAttemptAtUtc))
            .ToListAsync(cancellationToken);

        return new AdminOutboxDetailsDto(
            message.Id,
            message.AggregateType,
            message.AggregateId,
            message.EventType,
            message.Status.ToString(),
            message.RetryCount,
            message.CreatedAtUtc,
            message.ProcessedAtUtc,
            message.NextAttemptAtUtc,
            message.LockedUntilUtc,
            message.CorrelationId,
            DiagnosticSanitizer.SanitizeText(message.Error, 500),
            DiagnosticSanitizer.SanitizeOutboxPayload(message.Payload),
            deliveries);
    }

    public async Task<PagedResult<AdminReconciliationSummaryDto>> ListReconciliationsAsync(
        AdminListReconciliationQuery query,
        CancellationToken cancellationToken = default)
    {
        await _reconciliationValidator.ValidateAndThrowAsync(query, cancellationToken);

        var pageSize = Math.Clamp(query.PageSize, 1, PageRequestValidator.MaxPageSize);
        var offset = DecodeOffsetCursor(query.Cursor);

        var records = await BuildReconciliationRecordsAsync(query, cancellationToken);

        var ascending = string.Equals(query.SortDirection, "asc", StringComparison.OrdinalIgnoreCase);
        IEnumerable<AdminReconciliationSummaryDto> ordered = ascending
            ? records.OrderBy(r => r.CreatedAtUtc).ThenBy(r => r.ReconciliationId, StringComparer.Ordinal)
            : records.OrderByDescending(r => r.CreatedAtUtc).ThenByDescending(r => r.ReconciliationId, StringComparer.Ordinal);

        var slice = ordered.Skip(offset).Take(pageSize + 1).ToArray();
        var hasMore = slice.Length > pageSize;
        var nextCursor = hasMore ? EncodeOffsetCursor(offset + pageSize) : null;

        return new PagedResult<AdminReconciliationSummaryDto>(
            slice.Take(pageSize).ToArray(),
            pageSize,
            nextCursor,
            hasMore);
    }

    public async Task<AdminReconciliationDetailsDto> GetReconciliationDetailsAsync(
        string reconciliationId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reconciliationId))
        {
            throw new NotFoundException("reconciliation_not_found", "Reconciliation identifier is required.");
        }

        var normalizedId = reconciliationId.Trim();

        if (normalizedId.StartsWith("evt:", StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParse(normalizedId[4..], out var evtGuid))
        {
            var evt = await _dbContext.ProviderEvents
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == evtGuid, cancellationToken)
                ?? throw new NotFoundException("reconciliation_not_found", $"Reconciliation record '{reconciliationId}' was not found.");

            var evtSummary = BuildUnlinkedProviderEventSummary(evt);
            return new AdminReconciliationDetailsDto(
                evtSummary.ReconciliationId,
                evtSummary.RecordType,
                evtSummary.Provider,
                null,
                null,
                null,
                evt.ProviderEventId,
                evtSummary.InternalStatus,
                evtSummary.ProviderStatus,
                evtSummary.ReconciliationResult,
                evtSummary.HasMismatch,
                evtSummary.DifferenceSummary,
                evtSummary.CreatedAtUtc,
                evtSummary.LastEvaluatedAtUtc,
                null,
                null,
                [],
                []);
        }

        if (normalizedId.StartsWith("ref_", StringComparison.OrdinalIgnoreCase))
        {
            var refundRow = await (
                from r in _dbContext.Refunds.AsNoTracking()
                join p in _dbContext.Payments.AsNoTracking() on r.PaymentId equals p.Id
                join m in _dbContext.Merchants.AsNoTracking() on r.MerchantId equals m.Id
                where r.PublicId == normalizedId
                select new { Refund = r, Payment = p, Merchant = m })
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new NotFoundException("reconciliation_not_found", $"Reconciliation record '{reconciliationId}' was not found.");

            var refundAudits = await LoadResourceAuditHistoryAsync("Refund", refundRow.Refund.PublicId, cancellationToken);
            var lastRecAudit = refundAudits.FirstOrDefault(a => a.Actor == "worker:reconciliation");
            var summary = BuildRefundReconciliationSummary(
                refundRow.Refund,
                refundRow.Payment.PublicId,
                refundRow.Merchant.PublicId,
                refundRow.Merchant.Name,
                lastRecAudit?.TimestampUtc);

            return new AdminReconciliationDetailsDto(
                summary.ReconciliationId,
                summary.RecordType,
                summary.Provider,
                summary.MerchantPublicId,
                summary.MerchantName,
                summary.PaymentReference,
                summary.ProviderReference,
                summary.InternalStatus,
                summary.ProviderStatus,
                summary.ReconciliationResult,
                summary.HasMismatch,
                summary.DifferenceSummary,
                summary.CreatedAtUtc,
                summary.LastEvaluatedAtUtc,
                refundRow.Refund.Amount.MinorUnits,
                refundRow.Refund.Amount.Currency.Code,
                [],
                refundAudits);
        }

        var paymentRow = await (
            from p in _dbContext.Payments.AsNoTracking().Include(x => x.Attempts)
            join m in _dbContext.Merchants.AsNoTracking() on p.MerchantId equals m.Id
            where p.PublicId == normalizedId
            select new { Payment = p, Merchant = m })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("reconciliation_not_found", $"Reconciliation record '{reconciliationId}' was not found.");

        var latestEvent = await _dbContext.ProviderEvents
            .AsNoTracking()
            .Where(e => e.PaymentId == paymentRow.Payment.Id)
            .OrderByDescending(e => e.ReceivedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        var paymentAudits = await LoadResourceAuditHistoryAsync("Payment", paymentRow.Payment.PublicId, cancellationToken);
        var lastPaymentRecAudit = paymentAudits.FirstOrDefault(a => a.Actor == "worker:reconciliation");

        var paymentSummary = BuildPaymentReconciliationSummary(
            paymentRow.Payment,
            paymentRow.Merchant.PublicId,
            paymentRow.Merchant.Name,
            latestEvent,
            lastPaymentRecAudit?.TimestampUtc);

        var attempts = paymentRow.Payment.Attempts
            .OrderByDescending(a => a.AttemptNumber)
            .Take(20)
            .Select(a => new AdminReconciliationAttemptDto(
                a.AttemptNumber,
                a.Operation.ToString(),
                a.Status.ToString(),
                a.Provider,
                a.ProviderReference,
                a.FailureCode,
                DiagnosticSanitizer.SanitizeText(a.FailureMessage, 300),
                a.StartedAtUtc,
                a.CompletedAtUtc))
            .ToArray();

        return new AdminReconciliationDetailsDto(
            paymentSummary.ReconciliationId,
            paymentSummary.RecordType,
            paymentSummary.Provider,
            paymentSummary.MerchantPublicId,
            paymentSummary.MerchantName,
            paymentSummary.PaymentReference,
            paymentSummary.ProviderReference,
            paymentSummary.InternalStatus,
            paymentSummary.ProviderStatus,
            paymentSummary.ReconciliationResult,
            paymentSummary.HasMismatch,
            paymentSummary.DifferenceSummary,
            paymentSummary.CreatedAtUtc,
            paymentSummary.LastEvaluatedAtUtc,
            paymentRow.Payment.Amount.MinorUnits,
            paymentRow.Payment.Amount.Currency.Code,
            attempts,
            paymentAudits);
    }

    public async Task<AdminWorkersHealthResponseDto> GetWorkersHealthAsync(
        CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;

        var heartbeats = await _dbContext.WorkerHeartbeats
            .AsNoTracking()
            .ToDictionaryAsync(w => w.WorkerName, StringComparer.Ordinal, cancellationToken);

        // Real Outbox statistics
        var outboxPendingCount = await _dbContext.OutboxMessages
            .AsNoTracking()
            .CountAsync(m => m.Status == OutboxMessageStatus.Pending || m.Status == OutboxMessageStatus.Processing, cancellationToken);

        var outboxFailedCount = await _dbContext.OutboxMessages
            .AsNoTracking()
            .CountAsync(m => m.Status == OutboxMessageStatus.Failed, cancellationToken);

        var outboxProcessedCount = await _dbContext.OutboxMessages
            .AsNoTracking()
            .CountAsync(m => m.Status == OutboxMessageStatus.Processed, cancellationToken);

        var oldestPendingOutbox = await _dbContext.OutboxMessages
            .AsNoTracking()
            .Where(m => m.Status == OutboxMessageStatus.Pending || m.Status == OutboxMessageStatus.Failed)
            .OrderBy(m => m.CreatedAtUtc)
            .Select(m => (DateTimeOffset?)m.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        // Real WebhookDelivery statistics
        var deliveryPendingCount = await _dbContext.WebhookDeliveries
            .AsNoTracking()
            .CountAsync(d =>
                d.Status == WebhookDeliveryStatus.Pending ||
                d.Status == WebhookDeliveryStatus.Retrying ||
                d.Status == WebhookDeliveryStatus.Processing,
                cancellationToken);

        var deliveryFailedCount = await _dbContext.WebhookDeliveries
            .AsNoTracking()
            .CountAsync(d =>
                d.Status == WebhookDeliveryStatus.Failed ||
                d.Status == WebhookDeliveryStatus.DeadLettered,
                cancellationToken);

        var deliverySucceededCount = await _dbContext.WebhookDeliveries
            .AsNoTracking()
            .CountAsync(d => d.Status == WebhookDeliveryStatus.Succeeded, cancellationToken);

        var oldestPendingDelivery = await _dbContext.WebhookDeliveries
            .AsNoTracking()
            .Where(d => d.Status == WebhookDeliveryStatus.Pending || d.Status == WebhookDeliveryStatus.Retrying)
            .OrderBy(d => d.CreatedAtUtc)
            .Select(d => (DateTimeOffset?)d.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        // Real Reconciliation statistics
        var staleThreshold = TimeSpan.FromSeconds(Math.Max(0, _reconciliationOptions.CurrentValue.StaleThresholdSeconds));
        var cutoff = now - staleThreshold;

        var pendingRecPayments = await _dbContext.Payments
            .AsNoTracking()
            .CountAsync(p =>
                p.Status == PaymentStatus.Processing &&
                (p.UpdatedAtUtc == null || p.UpdatedAtUtc <= cutoff ||
                 p.Attempts.Any(a => a.Status == PaymentAttemptStatus.Unknown)),
                cancellationToken);

        var pendingRecRefunds = await _dbContext.Refunds
            .AsNoTracking()
            .CountAsync(r =>
                r.Status == RefundStatus.Processing &&
                (r.UpdatedAtUtc == null || r.UpdatedAtUtc <= cutoff),
                cancellationToken);

        var failedProviderEvents = await _dbContext.ProviderEvents
            .AsNoTracking()
            .CountAsync(e => e.Outcome == ProviderEventOutcome.Failed, cancellationToken);

        var reconciledAuditCount = await _dbContext.AuditEntries
            .AsNoTracking()
            .CountAsync(a =>
                a.Actor == "worker:reconciliation" &&
                (a.Action == "payment.reconciled" || a.Action == "refund.reconciled"),
                cancellationToken);

        var oldestPendingRecPayment = await _dbContext.Payments
            .AsNoTracking()
            .Where(p => p.Status == PaymentStatus.Processing)
            .OrderBy(p => p.CreatedAtUtc)
            .Select(p => (DateTimeOffset?)p.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        var workers = new List<AdminWorkerHealthDto>(KnownWorkerNames.Length)
        {
            BuildWorkerHealthDto(
                "OutboxWorker",
                heartbeats.GetValueOrDefault("OutboxWorker"),
                now,
                outboxPendingCount,
                outboxFailedCount,
                outboxProcessedCount,
                oldestPendingOutbox),
            BuildWorkerHealthDto(
                "WebhookDeliveryWorker",
                heartbeats.GetValueOrDefault("WebhookDeliveryWorker"),
                now,
                deliveryPendingCount,
                deliveryFailedCount,
                deliverySucceededCount,
                oldestPendingDelivery),
            BuildWorkerHealthDto(
                "ReconciliationWorker",
                heartbeats.GetValueOrDefault("ReconciliationWorker"),
                now,
                pendingRecPayments + pendingRecRefunds,
                failedProviderEvents,
                reconciledAuditCount,
                oldestPendingRecPayment)
        };

        return new AdminWorkersHealthResponseDto(now, workers);
    }

    private async Task<List<AdminReconciliationSummaryDto>> BuildReconciliationRecordsAsync(
        AdminListReconciliationQuery query,
        CancellationToken cancellationToken)
    {
        var results = new List<AdminReconciliationSummaryDto>();

        var recAuditRows = await _dbContext.AuditEntries
            .AsNoTracking()
            .Where(a => a.Actor == "worker:reconciliation")
            .OrderByDescending(a => a.TimestampUtc)
            .Take(500)
            .ToListAsync(cancellationToken);

        var recPaymentIds = recAuditRows
            .Where(a => a.ResourceType == "Payment")
            .Select(a => a.ResourceId)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var recPaymentTimeMap = recAuditRows
            .Where(a => a.ResourceType == "Payment")
            .GroupBy(a => a.ResourceId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (DateTimeOffset?)g.First().TimestampUtc, StringComparer.Ordinal);

        var recRefundIds = recAuditRows
            .Where(a => a.ResourceType == "Refund")
            .Select(a => a.ResourceId)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var recRefundTimeMap = recAuditRows
            .Where(a => a.ResourceType == "Refund")
            .GroupBy(a => a.ResourceId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (DateTimeOffset?)g.First().TimestampUtc, StringComparer.Ordinal);

        // Payments needing reconciliation, having failed/invalid provider events, unknown attempts, or already reconciled
        var paymentQuery =
            from p in _dbContext.Payments.AsNoTracking().Include(x => x.Attempts)
            join m in _dbContext.Merchants.AsNoTracking() on p.MerchantId equals m.Id
            where p.Status == PaymentStatus.Processing ||
                  p.Attempts.Any(a => a.Status == PaymentAttemptStatus.Unknown) ||
                  recPaymentIds.Contains(p.PublicId) ||
                  _dbContext.ProviderEvents.Any(e =>
                      e.PaymentId == p.Id &&
                      (e.Outcome == ProviderEventOutcome.Failed || e.SignatureStatus == ProviderEventSignatureStatus.Invalid))
            select new { Payment = p, Merchant = m };

        if (!string.IsNullOrWhiteSpace(query.MerchantPublicId))
        {
            var mId = query.MerchantPublicId.Trim();
            paymentQuery = paymentQuery.Where(x => x.Merchant.PublicId == mId);
        }

        if (!string.IsNullOrWhiteSpace(query.Provider))
        {
            var provider = query.Provider.Trim().ToLowerInvariant();
            paymentQuery = paymentQuery.Where(x => x.Payment.Provider == provider);
        }

        if (query.FromUtc.HasValue)
        {
            var from = query.FromUtc.Value;
            paymentQuery = paymentQuery.Where(x => x.Payment.CreatedAtUtc >= from);
        }

        if (query.ToUtc.HasValue)
        {
            var to = query.ToUtc.Value;
            paymentQuery = paymentQuery.Where(x => x.Payment.CreatedAtUtc <= to);
        }

        var paymentRows = await paymentQuery
            .OrderByDescending(x => x.Payment.CreatedAtUtc)
            .Take(250)
            .ToListAsync(cancellationToken);

        var matchedPaymentIds = paymentRows.Select(x => x.Payment.Id).ToArray();
        var latestEventsByPayment = (await _dbContext.ProviderEvents
            .AsNoTracking()
            .Where(e => e.PaymentId != null && matchedPaymentIds.Contains(e.PaymentId.Value))
            .OrderByDescending(e => e.ReceivedAtUtc)
            .ToListAsync(cancellationToken))
            .GroupBy(e => e.PaymentId!.Value)
            .ToDictionary(g => g.Key, g => g.First());

        foreach (var row in paymentRows)
        {
            latestEventsByPayment.TryGetValue(row.Payment.Id, out var latestEvt);
            recPaymentTimeMap.TryGetValue(row.Payment.PublicId, out var lastEval);
            results.Add(BuildPaymentReconciliationSummary(
                row.Payment,
                row.Merchant.PublicId,
                row.Merchant.Name,
                latestEvt,
                lastEval));
        }

        // Refunds needing reconciliation or previously reconciled
        var refundQuery =
            from r in _dbContext.Refunds.AsNoTracking()
            join p in _dbContext.Payments.AsNoTracking() on r.PaymentId equals p.Id
            join m in _dbContext.Merchants.AsNoTracking() on r.MerchantId equals m.Id
            where r.Status == RefundStatus.Processing || recRefundIds.Contains(r.PublicId)
            select new { Refund = r, PaymentPublicId = p.PublicId, Merchant = m };

        if (!string.IsNullOrWhiteSpace(query.MerchantPublicId))
        {
            var mId = query.MerchantPublicId.Trim();
            refundQuery = refundQuery.Where(x => x.Merchant.PublicId == mId);
        }

        if (!string.IsNullOrWhiteSpace(query.Provider))
        {
            var provider = query.Provider.Trim().ToLowerInvariant();
            refundQuery = refundQuery.Where(x => x.Refund.Provider == provider);
        }

        if (query.FromUtc.HasValue)
        {
            var from = query.FromUtc.Value;
            refundQuery = refundQuery.Where(x => x.Refund.CreatedAtUtc >= from);
        }

        if (query.ToUtc.HasValue)
        {
            var to = query.ToUtc.Value;
            refundQuery = refundQuery.Where(x => x.Refund.CreatedAtUtc <= to);
        }

        var refundRows = await refundQuery
            .OrderByDescending(x => x.Refund.CreatedAtUtc)
            .Take(100)
            .ToListAsync(cancellationToken);

        foreach (var row in refundRows)
        {
            recRefundTimeMap.TryGetValue(row.Refund.PublicId, out var lastEval);
            results.Add(BuildRefundReconciliationSummary(
                row.Refund,
                row.PaymentPublicId,
                row.Merchant.PublicId,
                row.Merchant.Name,
                lastEval));
        }

        // Unlinked failed/invalid provider events (when no merchant filter is applied)
        if (string.IsNullOrWhiteSpace(query.MerchantPublicId))
        {
            var orphanQuery = _dbContext.ProviderEvents
                .AsNoTracking()
                .Where(e => e.PaymentId == null &&
                    (e.Outcome == ProviderEventOutcome.Failed || e.SignatureStatus == ProviderEventSignatureStatus.Invalid));

            if (!string.IsNullOrWhiteSpace(query.Provider))
            {
                var provider = query.Provider.Trim().ToLowerInvariant();
                orphanQuery = orphanQuery.Where(e => e.Provider == provider);
            }

            if (query.FromUtc.HasValue)
            {
                var from = query.FromUtc.Value;
                orphanQuery = orphanQuery.Where(e => e.ReceivedAtUtc >= from);
            }

            if (query.ToUtc.HasValue)
            {
                var to = query.ToUtc.Value;
                orphanQuery = orphanQuery.Where(e => e.ReceivedAtUtc <= to);
            }

            var orphanEvents = await orphanQuery
                .OrderByDescending(e => e.ReceivedAtUtc)
                .Take(100)
                .ToListAsync(cancellationToken);

            results.AddRange(orphanEvents.Select(BuildUnlinkedProviderEventSummary));
        }

        // Apply post-evaluation filters (Result & Search)
        if (!string.IsNullOrWhiteSpace(query.Result))
        {
            var desiredResult = query.Result.Trim();
            results = results
                .Where(r => r.ReconciliationResult.Equals(desiredResult, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            results = results
                .Where(r =>
                    r.ReconciliationId.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (r.PaymentReference != null && r.PaymentReference.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (r.ProviderReference != null && r.ProviderReference.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (r.MerchantPublicId != null && r.MerchantPublicId.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (r.MerchantName != null && r.MerchantName.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    r.Provider.Contains(term, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        return results;
    }

    private async Task<IReadOnlyCollection<AdminAuditLogSummaryDto>> LoadResourceAuditHistoryAsync(
        string resourceType,
        string resourceId,
        CancellationToken cancellationToken)
    {
        var rows = await (
            from a in _dbContext.AuditEntries.AsNoTracking()
            join m in _dbContext.Merchants.AsNoTracking() on a.MerchantId equals m.Id into merchantGroup
            from merchant in merchantGroup.DefaultIfEmpty()
            where a.ResourceType == resourceType && a.ResourceId == resourceId
            orderby a.TimestampUtc descending
            select new { Entry = a, Merchant = merchant })
            .Take(25)
            .ToListAsync(cancellationToken);

        return rows
            .Select(x => ToAuditSummaryDto(x.Entry, x.Merchant?.PublicId, x.Merchant?.Name))
            .ToArray();
    }

    private static AdminReconciliationSummaryDto BuildPaymentReconciliationSummary(
        Payment payment,
        string merchantPublicId,
        string merchantName,
        ProviderEvent? latestEvent,
        DateTimeOffset? lastReconciledAtUtc)
    {
        var hasUnknownAttempt = payment.Attempts.Any(a => a.Status == PaymentAttemptStatus.Unknown);
        var providerStatus = payment.ProviderStatus ?? latestEvent?.EventType;
        var hasFailedEvent = latestEvent is not null &&
            (latestEvent.Outcome == ProviderEventOutcome.Failed ||
             latestEvent.SignatureStatus == ProviderEventSignatureStatus.Invalid);

        var (result, hasMismatch, difference) = (payment.Status, hasUnknownAttempt, hasFailedEvent) switch
        {
            (PaymentStatus.Processing, _, _) when hasUnknownAttempt => (
                "Mismatch",
                true,
                $"Payment remains {payment.Status} while a provider attempt ended with Unknown outcome; awaiting reconciliation."),
            (PaymentStatus.Processing, _, _) => (
                "Pending",
                false,
                "Payment is currently Processing and queued for provider status confirmation."),
            (_, _, true) => (
                "Mismatch",
                true,
                DiagnosticSanitizer.SanitizeText(latestEvent?.FailureReason, 300)
                ?? $"Provider event '{latestEvent?.EventType}' failed against internal status '{payment.Status}'."),
            _ => (
                "Reconciled",
                false,
                $"Internal status '{payment.Status}' matches reconciled provider state.")
        };

        return new AdminReconciliationSummaryDto(
            payment.PublicId,
            "Payment",
            payment.Provider,
            merchantPublicId,
            merchantName,
            payment.PublicId,
            payment.ProviderReference,
            payment.Status.ToString(),
            providerStatus,
            result,
            hasMismatch,
            difference,
            payment.CreatedAtUtc,
            lastReconciledAtUtc ?? payment.UpdatedAtUtc);
    }

    private static AdminReconciliationSummaryDto BuildRefundReconciliationSummary(
        Refund refund,
        string paymentPublicId,
        string merchantPublicId,
        string merchantName,
        DateTimeOffset? lastReconciledAtUtc)
    {
        var pending = refund.Status == RefundStatus.Processing;
        return new AdminReconciliationSummaryDto(
            refund.PublicId,
            "Refund",
            refund.Provider,
            merchantPublicId,
            merchantName,
            paymentPublicId,
            refund.ProviderReference,
            refund.Status.ToString(),
            refund.ProviderStatus,
            pending ? "Pending" : "Reconciled",
            false,
            pending
                ? "Refund remains Processing and awaits provider reconciliation."
                : $"Refund status '{refund.Status}' confirmed via reconciliation.",
            refund.CreatedAtUtc,
            lastReconciledAtUtc ?? refund.UpdatedAtUtc);
    }

    private static AdminReconciliationSummaryDto BuildUnlinkedProviderEventSummary(ProviderEvent evt) =>
        new(
            $"evt:{evt.Id:D}",
            "ProviderEvent",
            evt.Provider,
            null,
            null,
            null,
            evt.ProviderEventId,
            "Unlinked",
            evt.EventType,
            evt.Outcome == ProviderEventOutcome.Failed ? "Failed" : "Mismatch",
            true,
            DiagnosticSanitizer.SanitizeText(evt.FailureReason, 300) ?? "Inbound provider event could not be matched.",
            evt.ReceivedAtUtc,
            evt.ProcessedAtUtc);

    private static AdminWorkerHealthDto BuildWorkerHealthDto(
        string workerName,
        WorkerHeartbeat? heartbeat,
        DateTimeOffset now,
        long pendingWorkload,
        long failedWorkload,
        long processedCount,
        DateTimeOffset? oldestPendingAtUtc)
    {
        if (heartbeat is null || !heartbeat.LastExecutionAtUtc.HasValue)
        {
            return new AdminWorkerHealthDto(
                workerName,
                "Unavailable",
                false,
                "No live worker execution heartbeat recorded. Worker process may be offline or not running against this database.",
                null,
                null,
                null,
                null,
                null,
                null,
                pendingWorkload,
                failedWorkload,
                processedCount,
                oldestPendingAtUtc);
        }

        var staleAfter = TimeSpan.FromSeconds(Math.Max(60, heartbeat.PollIntervalSeconds * 3));
        var isLive = (now - heartbeat.LastExecutionAtUtc.Value) <= staleAfter;
        var currentStatus = !isLive ? "Stale" : heartbeat.Status;
        var statusNote = !isLive
            ? $"Last heartbeat at {heartbeat.LastExecutionAtUtc:yyyy-MM-dd HH:mm:ss} UTC exceeded {staleAfter.TotalSeconds:0}s freshness window."
            : heartbeat.ConsecutiveFailures > 0
                ? $"Last cycle failed ({heartbeat.ConsecutiveFailures} consecutive failures)."
                : "Worker heartbeat active within configured polling interval.";

        var avgCycleMs = heartbeat.TotalDurationMs > 0 && (heartbeat.SuccessfulCycleCount + heartbeat.TotalFailureCount) > 0
            ? Math.Round((double)heartbeat.TotalDurationMs / (heartbeat.SuccessfulCycleCount + heartbeat.TotalFailureCount), 2)
            : (double?)null;

        return new AdminWorkerHealthDto(
            workerName,
            currentStatus,
            isLive,
            statusNote,
            heartbeat.PollIntervalSeconds,
            heartbeat.LastExecutionAtUtc,
            heartbeat.LastSucceededAtUtc,
            heartbeat.LastFailedAtUtc,
            DiagnosticSanitizer.SanitizeText(heartbeat.LastErrorSummary, 500),
            heartbeat.LastBatchProcessedCount,
            pendingWorkload,
            failedWorkload,
            Math.Max(processedCount, heartbeat.TotalProcessedCount),
            oldestPendingAtUtc,
            heartbeat.SuccessfulCycleCount,
            heartbeat.TotalFailureCount,
            heartbeat.LastCycleDurationMs,
            avgCycleMs);
    }

    private static AdminAuditLogSummaryDto ToAuditSummaryDto(
        AuditEntry entry,
        string? merchantPublicId,
        string? merchantName) =>
        new(
            entry.Id,
            merchantPublicId,
            merchantName,
            DiagnosticSanitizer.SanitizeText(entry.Actor, 128) ?? entry.Actor,
            ClassifyActorType(entry.Actor),
            entry.Action,
            entry.ResourceType,
            entry.ResourceId,
            entry.Outcome,
            entry.CorrelationId,
            entry.TimestampUtc);

    private static AdminOutboxSummaryDto ToOutboxSummaryDto(OutboxMessage message) =>
        new(
            message.Id,
            message.AggregateType,
            message.AggregateId,
            message.EventType,
            message.Status.ToString(),
            message.RetryCount,
            message.CreatedAtUtc,
            message.ProcessedAtUtc,
            message.NextAttemptAtUtc,
            message.LockedUntilUtc,
            message.CorrelationId,
            DiagnosticSanitizer.SanitizeText(message.Error, 300));

    private static string ClassifyActorType(string? actor)
    {
        if (string.IsNullOrWhiteSpace(actor)) return "System";
        if (actor.StartsWith("admin:", StringComparison.OrdinalIgnoreCase)) return "Admin";
        if (actor.StartsWith("worker:", StringComparison.OrdinalIgnoreCase)) return "Worker";
        if (actor.StartsWith("webhook:", StringComparison.OrdinalIgnoreCase)) return "ProviderWebhook";
        if (actor.StartsWith("api_key:", StringComparison.OrdinalIgnoreCase) ||
            actor.StartsWith("merchant:", StringComparison.OrdinalIgnoreCase) ||
            actor.StartsWith("mrc_", StringComparison.OrdinalIgnoreCase)) return "Merchant";
        return "System";
    }

    private static string EncodeOffsetCursor(int offset) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"off|{offset}"));

    private static int DecodeOffsetCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return 0;
        }

        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            var parts = decoded.Split('|');
            if (parts.Length == 2 &&
                parts[0] == "off" &&
                int.TryParse(parts[1], out var offset) &&
                offset >= 0)
            {
                return offset;
            }
        }
        catch
        {
            // Fall back cleanly to first page on malformed cursor
        }

        return 0;
    }
}
