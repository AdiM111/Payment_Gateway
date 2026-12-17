using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Webhooks;

public sealed class ReconciliationOptions
{
    public const string SectionName = "Reconciliation";

    public int StaleThresholdSeconds { get; set; } = 30;
}

/// <summary>
/// Reconciles payments and refunds left in Processing/Unknown states by querying authoritative provider status
/// outside database transactions and applying transitions through domain rules.
/// </summary>
public sealed class ReconciliationProcessor : IReconciliationProcessor
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IPaymentProviderResolver _providerResolver;
    private readonly IOutboxWriter _outboxWriter;
    private readonly IAuditRecorder _auditRecorder;
    private readonly IClock _clock;
    private readonly ICorrelationContext _correlationContext;
    private readonly IGatewayMetrics _metrics;
    private readonly IOptionsMonitor<ReconciliationOptions> _options;
    private readonly ILogger<ReconciliationProcessor> _logger;

    public ReconciliationProcessor(
        PaymentGatewayDbContext dbContext,
        IPaymentProviderResolver providerResolver,
        IOutboxWriter outboxWriter,
        IAuditRecorder auditRecorder,
        IClock clock,
        ICorrelationContext correlationContext,
        IGatewayMetrics metrics,
        IOptionsMonitor<ReconciliationOptions> options,
        ILogger<ReconciliationProcessor> logger)
    {
        _dbContext = dbContext;
        _providerResolver = providerResolver;
        _outboxWriter = outboxWriter;
        _auditRecorder = auditRecorder;
        _clock = clock;
        _correlationContext = correlationContext;
        _metrics = metrics;
        _options = options;
        _logger = logger;
    }

    public async Task<int> ReconcilePendingAsync(int batchSize, CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        var staleThreshold = TimeSpan.FromSeconds(Math.Max(0, _options.CurrentValue.StaleThresholdSeconds));
        var cutoff = now - staleThreshold;
        var boundedBatch = Math.Clamp(batchSize, 1, 100);
        var reconciledCount = 0;

        reconciledCount += await ReconcilePaymentsAsync(boundedBatch, cutoff, cancellationToken);
        reconciledCount += await ReconcileRefundsAsync(boundedBatch, cutoff, cancellationToken);

        return reconciledCount;
    }

    private async Task<int> ReconcilePaymentsAsync(
        int batchSize,
        DateTimeOffset cutoff,
        CancellationToken cancellationToken)
    {
        var unknownAttemptPaymentIds = await _dbContext.PaymentAttempts
            .AsNoTracking()
            .Where(a => a.Status == PaymentAttemptStatus.Unknown)
            .Select(a => a.PaymentId)
            .Distinct()
            .Take(batchSize)
            .ToListAsync(cancellationToken);

        var candidates = await _dbContext.Payments
            .AsNoTracking()
            .AsSplitQuery()
            .Include(p => p.Attempts)
            .Where(p => p.Status == PaymentStatus.Processing &&
                        (p.UpdatedAtUtc == null || p.UpdatedAtUtc <= cutoff ||
                         unknownAttemptPaymentIds.Contains(p.Id)))
            .OrderBy(p => p.CreatedAtUtc)
            .Take(batchSize)
            .ToListAsync(cancellationToken);

        var candidateMerchantIds = candidates.Select(c => c.MerchantId).Distinct().ToArray();
        var merchantPublicIds = candidateMerchantIds.Length > 0
            ? await _dbContext.Merchants
                .AsNoTracking()
                .Where(m => candidateMerchantIds.Contains(m.Id))
                .ToDictionaryAsync(m => m.Id, m => m.PublicId, cancellationToken)
            : new Dictionary<Guid, string>();

        var count = 0;
        foreach (var snapshot in candidates)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            var lastAttempt = snapshot.Attempts.OrderByDescending(a => a.AttemptNumber).FirstOrDefault();

            ProviderOperationResult providerResult;
            try
            {
                var provider = _providerResolver.Resolve(snapshot.Provider);
                providerResult = await provider.GetPaymentStatusAsync(
                    new ProviderStatusRequest(
                        snapshot.PublicId,
                        snapshot.ProviderReference ?? snapshot.ProviderOrderId,
                        lastAttempt?.ProviderIdempotencyKey),
                    cancellationToken);
            }
            catch (Exception ex)
            {
                _metrics.RecordReconciliationFailure("Payment");
                _logger.LogWarning(ex, "Failed to query provider status for payment {PaymentPublicId}.", snapshot.PublicId);
                continue;
            }

            if (providerResult.Outcome is ProviderOutcomeKind.Pending or ProviderOutcomeKind.Timeout or ProviderOutcomeKind.Unknown)
            {
                continue;
            }

            try
            {
                var now = _clock.UtcNow;
                var payment = await _dbContext.Payments
                    .Include(p => p.Attempts)
                    .FirstAsync(p => p.Id == snapshot.Id, cancellationToken);

                if (payment.Status != PaymentStatus.Processing)
                {
                    continue;
                }

                var unknownAttempt = payment.Attempts
                    .OrderByDescending(a => a.AttemptNumber)
                    .FirstOrDefault(a => a.Status == PaymentAttemptStatus.Unknown);

                switch (providerResult.Outcome)
                {
                    case ProviderOutcomeKind.Authorized:
                        unknownAttempt?.MarkSucceeded(providerResult.ProviderReference, now);
                        payment.Authorize(providerResult.ProviderReference, providerResult.ProviderStatus, now);
                        break;

                    case ProviderOutcomeKind.Captured:
                        unknownAttempt?.MarkSucceeded(providerResult.ProviderReference, now);
                        payment.Capture(
                            providerResult.CapturedMinorUnits ?? payment.Amount.MinorUnits,
                            providerResult.ProviderReference,
                            providerResult.ProviderStatus,
                            now);
                        break;

                    case ProviderOutcomeKind.Failed:
                        unknownAttempt?.MarkFailed(providerResult.FailureCode, providerResult.FailureReason, now);
                        payment.Fail(
                            providerResult.FailureCode,
                            providerResult.FailureReason,
                            providerResult.ProviderReference,
                            providerResult.ProviderStatus,
                            now);
                        break;

                    case ProviderOutcomeKind.RequiresAction:
                        unknownAttempt?.MarkSucceeded(providerResult.ProviderReference, now);
                        payment.MarkRequiresAction(
                            providerResult.ProviderReference,
                            providerResult.ProviderStatus,
                            now,
                            providerResult.NextActionUrl);
                        break;

                    default:
                        continue;
                }

                var merchantPublicId = merchantPublicIds.TryGetValue(payment.MerchantId, out var pubId)
                    ? pubId
                    : payment.MerchantId.ToString("N");

                _outboxWriter.Enqueue(OutboxMessage.Create(
                    "Payment",
                    payment.Id,
                    $"payment.{payment.Status.ToString().ToLowerInvariant()}",
                    JsonSerializer.Serialize(new
                    {
                        paymentPublicId = payment.PublicId,
                        merchantPublicId,
                        status = payment.Status.ToString(),
                        amountMinorUnits = payment.Amount.MinorUnits,
                        capturedMinorUnits = payment.CapturedMinorUnits,
                        currency = payment.Amount.Currency.Code,
                        provider = payment.Provider,
                        providerReference = payment.ProviderReference,
                        source = "reconciliation",
                        isSimulated = providerResult.IsSimulated,
                        occurredAtUtc = now
                    }, JsonOptions),
                    now,
                    _correlationContext.CorrelationId));

                _auditRecorder.Record(AuditEntry.Record(
                    actor: "worker:reconciliation",
                    action: "payment.reconciled",
                    resourceType: "Payment",
                    resourceId: payment.PublicId,
                    outcome: payment.Status.ToString(),
                    utcNow: now,
                    merchantId: payment.MerchantId,
                    correlationId: _correlationContext.CorrelationId));

                await _dbContext.SaveChangesAsync(cancellationToken);
                count++;
            }
            catch (DbUpdateConcurrencyException)
            {
                _dbContext.ChangeTracker.Clear();
                _logger.LogInformation(
                    "Skipped payment reconciliation update for {PaymentPublicId} because it was updated concurrently.",
                    snapshot.PublicId);
            }
            catch (Exception ex)
            {
                _dbContext.ChangeTracker.Clear();
                _metrics.RecordReconciliationFailure("Payment");
                _logger.LogWarning(ex, "Reconciliation update failed for payment {PaymentPublicId}.", snapshot.PublicId);
            }
        }

        return count;
    }

    private async Task<int> ReconcileRefundsAsync(
        int batchSize,
        DateTimeOffset cutoff,
        CancellationToken cancellationToken)
    {
        var candidates = await _dbContext.Refunds
            .AsNoTracking()
            .Where(r => (r.Status == RefundStatus.Processing ||
                         (r.Status == RefundStatus.Pending && r.ProviderReference != null)) &&
                        ((r.UpdatedAtUtc == null && r.CreatedAtUtc <= cutoff) || r.UpdatedAtUtc <= cutoff))
            .OrderBy(r => r.CreatedAtUtc)
            .Take(batchSize)
            .ToListAsync(cancellationToken);

        var count = 0;
        foreach (var snapshot in candidates)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            ProviderRefundResult providerResult;
            try
            {
                var provider = _providerResolver.Resolve(snapshot.Provider);
                providerResult = await provider.GetRefundStatusAsync(
                    new ProviderRefundStatusRequest(
                        snapshot.PublicId,
                        snapshot.ProviderReference,
                        snapshot.ProviderIdempotencyKey),
                    cancellationToken);
            }
            catch (Exception ex)
            {
                _metrics.RecordReconciliationFailure("Refund");
                _logger.LogWarning(ex, "Failed to query provider status for refund {RefundPublicId}.", snapshot.PublicId);
                continue;
            }

            if (providerResult.Outcome is ProviderRefundOutcomeKind.Pending or ProviderRefundOutcomeKind.Processing or ProviderRefundOutcomeKind.Timeout or ProviderRefundOutcomeKind.Unknown)
            {
                continue;
            }

            try
            {
                var now = _clock.UtcNow;
                var refund = await _dbContext.Refunds.FirstAsync(r => r.Id == snapshot.Id, cancellationToken);
                if (refund.Status is not RefundStatus.Processing and not RefundStatus.Pending)
                {
                    continue;
                }

                var payment = await _dbContext.Payments
                    .Include(p => p.Attempts)
                    .FirstAsync(p => p.Id == refund.PaymentId, cancellationToken);

                var unknownAttempt = payment.Attempts
                    .Where(a => a.Operation == PaymentOperationType.Refund && a.Status == PaymentAttemptStatus.Unknown)
                    .OrderByDescending(a => a.AttemptNumber)
                    .FirstOrDefault();

                if (providerResult.Outcome == ProviderRefundOutcomeKind.Succeeded)
                {
                    unknownAttempt?.MarkSucceeded(providerResult.ProviderReference, now);
                    refund.MarkSucceeded(providerResult.ProviderReference, providerResult.ProviderStatus, now);
                    payment.ApplySucceededRefund(refund, now);
                }
                else if (providerResult.Outcome == ProviderRefundOutcomeKind.Failed)
                {
                    unknownAttempt?.MarkFailed(providerResult.FailureCode, providerResult.FailureReason, now);
                    refund.MarkFailed(
                        providerResult.FailureCode,
                        providerResult.FailureReason,
                        providerResult.ProviderReference,
                        providerResult.ProviderStatus,
                        now);
                }

                var merchantPublicId = await _dbContext.Merchants
                    .AsNoTracking()
                    .Where(m => m.Id == refund.MerchantId)
                    .Select(m => m.PublicId)
                    .FirstAsync(cancellationToken);

                _outboxWriter.Enqueue(OutboxMessage.Create(
                    "Refund",
                    refund.Id,
                    $"refund.{refund.Status.ToString().ToLowerInvariant()}",
                    JsonSerializer.Serialize(new
                    {
                        refundPublicId = refund.PublicId,
                        paymentPublicId = payment.PublicId,
                        merchantPublicId,
                        status = refund.Status.ToString(),
                        paymentStatus = payment.Status.ToString(),
                        amountMinorUnits = refund.Amount.MinorUnits,
                        currency = refund.Amount.Currency.Code,
                        provider = refund.Provider,
                        providerReference = refund.ProviderReference,
                        source = "reconciliation",
                        isSimulated = providerResult.IsSimulated,
                        occurredAtUtc = now
                    }, JsonOptions),
                    now,
                    _correlationContext.CorrelationId));

                _auditRecorder.Record(AuditEntry.Record(
                    actor: "worker:reconciliation",
                    action: "refund.reconciled",
                    resourceType: "Refund",
                    resourceId: refund.PublicId,
                    outcome: refund.Status.ToString(),
                    utcNow: now,
                    merchantId: refund.MerchantId,
                    correlationId: _correlationContext.CorrelationId));

                await _dbContext.SaveChangesAsync(cancellationToken);
                count++;
            }
            catch (DbUpdateConcurrencyException)
            {
                _dbContext.ChangeTracker.Clear();
                _logger.LogInformation(
                    "Skipped refund reconciliation update for {RefundPublicId} because it was updated concurrently.",
                    snapshot.PublicId);
            }
            catch (Exception ex)
            {
                _dbContext.ChangeTracker.Clear();
                _metrics.RecordReconciliationFailure("Refund");
                _logger.LogWarning(ex, "Reconciliation update failed for refund {RefundPublicId}.", snapshot.PublicId);
            }
        }

        return count;
    }
}
