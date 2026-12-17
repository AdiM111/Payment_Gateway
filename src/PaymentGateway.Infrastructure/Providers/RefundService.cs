using System.Text;
using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Exceptions;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Application.Validators;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Exceptions;
using PaymentGateway.Domain.Rules;
using PaymentGateway.Domain.ValueObjects;
using PaymentGateway.Infrastructure.Persistence;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Providers;

/// <summary>
/// Coordinates refund validation, balance reservation, idempotency, provider calls, and atomic state updates.
/// Never holds database transactions open during external provider calls.
/// </summary>
public sealed class RefundService : IRefundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IMerchantContext _merchantContext;
    private readonly IPaymentProviderResolver _providerResolver;
    private readonly IIdempotencyService _idempotencyService;
    private readonly IOutboxWriter _outboxWriter;
    private readonly IAuditRecorder _auditRecorder;
    private readonly IClock _clock;
    private readonly ICorrelationContext _correlationContext;
    private readonly IValidator<CreateRefundRequest> _createValidator;
    private readonly IValidator<ListRefundsQuery> _listValidator;
    private readonly ILogger<RefundService> _logger;

    public RefundService(
        PaymentGatewayDbContext dbContext,
        IMerchantContext merchantContext,
        IPaymentProviderResolver providerResolver,
        IIdempotencyService idempotencyService,
        IOutboxWriter outboxWriter,
        IAuditRecorder auditRecorder,
        IClock clock,
        ICorrelationContext correlationContext,
        IValidator<CreateRefundRequest> createValidator,
        IValidator<ListRefundsQuery> listValidator,
        ILogger<RefundService> logger)
    {
        _dbContext = dbContext;
        _merchantContext = merchantContext;
        _providerResolver = providerResolver;
        _idempotencyService = idempotencyService;
        _outboxWriter = outboxWriter;
        _auditRecorder = auditRecorder;
        _clock = clock;
        _correlationContext = correlationContext;
        _createValidator = createValidator;
        _listValidator = listValidator;
        _logger = logger;
    }

    public async Task<RefundOperationResult> CreateRefundAsync(
        string paymentPublicId,
        CreateRefundRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        var (merchantId, merchantPublicId) = RequireAuthenticatedMerchant();
        return await CreateRefundInternalAsync(
            merchantId,
            merchantPublicId,
            $"merchant:{merchantPublicId}",
            paymentPublicId,
            request,
            idempotencyKey,
            cancellationToken);
    }

    public async Task<RefundOperationResult> CreateAdminRefundAsync(
        string paymentPublicId,
        CreateRefundRequest request,
        string idempotencyKey,
        string adminActor,
        CancellationToken cancellationToken = default)
    {
        var paymentOwner = await (
            from p in _dbContext.Payments.AsNoTracking()
            join m in _dbContext.Merchants.AsNoTracking() on p.MerchantId equals m.Id
            where p.PublicId == paymentPublicId
            select new { p.MerchantId, MerchantPublicId = m.PublicId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("payment_not_found", $"Payment '{paymentPublicId}' was not found.");

        var actor = string.IsNullOrWhiteSpace(adminActor) ? "admin:unknown" : adminActor.Trim();

        return await CreateRefundInternalAsync(
            paymentOwner.MerchantId,
            paymentOwner.MerchantPublicId,
            actor,
            paymentPublicId,
            request,
            idempotencyKey,
            cancellationToken);
    }

    private async Task<RefundOperationResult> CreateRefundInternalAsync(
        Guid merchantId,
        string merchantPublicId,
        string auditActor,
        string paymentPublicId,
        CreateRefundRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        RequireIdempotencyKey(idempotencyKey);
        await _createValidator.ValidateAndThrowAsync(request, cancellationToken);

        var merchant = await _dbContext.Merchants
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.Id == merchantId, cancellationToken)
            ?? throw new NotFoundException("merchant_not_found", "Authenticated merchant was not found.");

        if (merchant.Status != MerchantStatus.Active)
        {
            throw new DomainException("merchant_not_active", "Merchant account is not active.");
        }

        var paymentSnapshot = await _dbContext.Payments
            .AsNoTracking()
            .Include(p => p.Refunds)
            .FirstOrDefaultAsync(
                p => p.PublicId == paymentPublicId && p.MerchantId == merchantId,
                cancellationToken)
            ?? throw new NotFoundException("payment_not_found", $"Payment '{paymentPublicId}' was not found.");

        var requestedAmountMinorUnits = request.Amount ?? paymentSnapshot.RemainingRefundableMinorUnits;
        var normalizedMetadata = NormalizeMetadata(request.Metadata);
        var canonicalPayload = new
        {
            paymentId = paymentSnapshot.PublicId,
            amount = requestedAmountMinorUnits,
            reason = request.Reason?.Trim(),
            merchantReference = request.MerchantReference?.Trim(),
            metadata = normalizedMetadata
        };

        var operation = $"create_refund:{paymentSnapshot.PublicId}";
        var requestHash = _idempotencyService.ComputeRequestHash(operation, canonicalPayload);
        var claim = await _idempotencyService.ClaimAsync(
            merchantId,
            operation,
            idempotencyKey,
            requestHash,
            cancellationToken);

        if (claim.Outcome != IdempotencyClaimOutcome.Claimed)
        {
            return HandleExistingClaim(claim);
        }

        var provider = _providerResolver.Resolve(paymentSnapshot.Provider);

        Guid reservedRefundId;
        Guid reservedAttemptId;
        string refundPublicId;
        string providerIdempotencyKey;
        string? paymentProviderReference;
        string currencyCode;

        try
        {
            var strategy = _dbContext.Database.CreateExecutionStrategy();
            (reservedRefundId, reservedAttemptId, refundPublicId, providerIdempotencyKey, paymentProviderReference, currencyCode) =
                await strategy.ExecuteAsync(async () =>
                {
                    await using var tx = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

                    // Serialize concurrent refund balance reservations for this payment without holding locks during PSP I/O.
                    await _dbContext.Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT 1 FROM Payments WITH (UPDLOCK, ROWLOCK) WHERE Id = {paymentSnapshot.Id}",
                        cancellationToken);

                    var payment = await _dbContext.Payments
                        .Include(p => p.Attempts)
                        .Include(p => p.Refunds)
                        .FirstAsync(p => p.Id == paymentSnapshot.Id, cancellationToken);

                    if (!provider.SupportsMultiplePartialRefunds &&
                        payment.Refunds.Any(r => r.Status is RefundStatus.Succeeded or RefundStatus.Pending or RefundStatus.Processing))
                    {
                        throw new DomainException(
                            "multiple_partial_refunds_not_supported",
                            $"Provider '{payment.Provider}' does not support multiple partial refunds.");
                    }

                    var pendingRefundMinorUnits = payment.Refunds
                        .Where(r => r.Status is RefundStatus.Created or RefundStatus.Pending or RefundStatus.Processing)
                        .Sum(r => r.Amount.MinorUnits);

                    var now = _clock.UtcNow;
                    var money = Money.Positive(requestedAmountMinorUnits, payment.Amount.Currency);
                    var metadataJson = normalizedMetadata is { Count: > 0 }
                        ? JsonSerializer.Serialize(normalizedMetadata, JsonOptions)
                        : null;

                    var refund = payment.CreateRefund(
                        money,
                        idempotencyKey,
                        now,
                        request.Reason,
                        pendingRefundMinorUnits,
                        request.MerchantReference,
                        metadataJson);

                    var attempt = payment.RecordAttempt(
                        PaymentOperationType.Refund,
                        refund.ProviderIdempotencyKey,
                        now);

                    _dbContext.Refunds.Add(refund);
                    await _dbContext.SaveChangesAsync(cancellationToken);
                    await tx.CommitAsync(cancellationToken);

                    return (
                        refund.Id,
                        attempt.Id,
                        refund.PublicId,
                        refund.ProviderIdempotencyKey,
                        payment.ProviderReference,
                        payment.Amount.Currency.Code);
                });
        }
        catch (Exception ex) when (ex is DomainException or BusinessRuleValidationException)
        {
            _dbContext.ChangeTracker.Clear();
            var errorBody = JsonSerializer.Serialize(new { error = ex.Message }, JsonOptions);
            await _idempotencyService.FailAsync(claim.RecordId, 422, errorBody, cancellationToken);
            throw;
        }
        catch (DbUpdateException ex) when (IdempotencyService.IsUniqueConstraintViolation(ex))
        {
            _dbContext.ChangeTracker.Clear();
            await _idempotencyService.FailAsync(
                claim.RecordId,
                409,
                "{\"errorCode\":\"duplicate_refund_idempotency\"}",
                cancellationToken);
            throw new ConflictException(
                "duplicate_refund_idempotency",
                "A refund with this Idempotency-Key already exists for the payment.");
        }

        // External provider call runs OUTSIDE any database transaction.
        ProviderRefundResult providerResult;
        try
        {
            providerResult = await provider.CreateRefundAsync(
                new ProviderCreateRefundRequest(
                    refundPublicId,
                    paymentSnapshot.PublicId,
                    paymentProviderReference,
                    requestedAmountMinorUnits,
                    currencyCode,
                    providerIdempotencyKey,
                    request.Reason,
                    request.MerchantReference,
                    normalizedMetadata),
                cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            providerResult = new ProviderRefundResult(
                paymentSnapshot.Provider,
                ProviderRefundOutcomeKind.Timeout,
                null,
                "refund_timeout",
                "provider_timeout",
                "Provider refund request timed out; outcome requires reconciliation.",
                IsSimulatedProviderName(paymentSnapshot.Provider));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Provider error during CreateRefund for {RefundPublicId}. Marking outcome unknown. CorrelationId={CorrelationId}",
                refundPublicId,
                _correlationContext.CorrelationId);

            providerResult = new ProviderRefundResult(
                paymentSnapshot.Provider,
                ProviderRefundOutcomeKind.Unknown,
                null,
                "provider_exception",
                "provider_error",
                "Provider communication failed; refund outcome requires reconciliation.",
                IsSimulatedProviderName(paymentSnapshot.Provider));
        }

        // Persist the provider outcome cleanly: UPDLOCK + concurrency retry prevents dropped concurrent partial refunds on the same payment.
        var completedAt = _clock.UtcNow;
        var completionStrategy = _dbContext.Database.CreateExecutionStrategy();
        var (finalHttpStatus, finalDto) = await completionStrategy.ExecuteAsync(async () =>
        {
            const int maxConcurrencyRetries = 8;
            for (var attemptIndex = 0; ; attemptIndex++)
            {
                _dbContext.ChangeTracker.Clear();
                await using var tx = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

                try
                {
                    await _dbContext.Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT 1 FROM Payments WITH (UPDLOCK, ROWLOCK) WHERE Id = {paymentSnapshot.Id}",
                        cancellationToken);

                    var trackedPayment = await _dbContext.Payments
                        .Include(p => p.Attempts)
                        .FirstAsync(p => p.Id == paymentSnapshot.Id, cancellationToken);

                    var trackedRefund = await _dbContext.Refunds
                        .FirstAsync(r => r.Id == reservedRefundId, cancellationToken);

                    var trackedAttempt = trackedPayment.Attempts.First(a => a.Id == reservedAttemptId);

                    var httpStatus = ApplyRefundOutcome(
                        trackedPayment,
                        trackedRefund,
                        trackedAttempt,
                        providerResult,
                        completedAt);

                    EnqueueOutboxAndAudit(
                        trackedPayment,
                        trackedRefund,
                        merchantPublicId,
                        auditActor,
                        providerResult,
                        completedAt);

                    var dto = ToDto(trackedRefund, trackedPayment.PublicId, providerResult.IsSimulated);
                    await _idempotencyService.StageCompletionAsync(
                        claim.RecordId,
                        httpStatus,
                        trackedRefund.PublicId,
                        JsonSerializer.Serialize(dto, JsonOptions),
                        cancellationToken);

                    await _dbContext.SaveChangesAsync(cancellationToken);
                    await tx.CommitAsync(cancellationToken);
                    return (httpStatus, dto);
                }
                catch (DbUpdateConcurrencyException) when (attemptIndex < maxConcurrencyRetries - 1)
                {
                    await tx.RollbackAsync(cancellationToken);
                    _dbContext.ChangeTracker.Clear();
                }
            }
        });

        return new RefundOperationResult(finalHttpStatus, finalDto, IsIdempotentReplay: false);
    }

    public async Task<RefundDto> GetRefundAsync(
        string refundPublicId,
        CancellationToken cancellationToken = default)
    {
        var (merchantId, _) = RequireAuthenticatedMerchant();

        var refund = await _dbContext.Refunds
            .AsNoTracking()
            .FirstOrDefaultAsync(
                r => r.PublicId == refundPublicId && r.MerchantId == merchantId,
                cancellationToken)
            ?? throw new NotFoundException("refund_not_found", $"Refund '{refundPublicId}' was not found.");

        var paymentPublicId = await _dbContext.Payments
            .AsNoTracking()
            .Where(p => p.Id == refund.PaymentId && p.MerchantId == merchantId)
            .Select(p => p.PublicId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("refund_not_found", $"Refund '{refundPublicId}' was not found.");

        return ToDto(refund, paymentPublicId, IsSimulatedProviderName(refund.Provider));
    }

    public async Task<PagedResult<RefundDto>> ListByPaymentAsync(
        string paymentPublicId,
        ListRefundsQuery query,
        CancellationToken cancellationToken = default)
    {
        var (merchantId, _) = RequireAuthenticatedMerchant();
        await _listValidator.ValidateAndThrowAsync(query, cancellationToken);

        var payment = await _dbContext.Payments
            .AsNoTracking()
            .Where(p => p.PublicId == paymentPublicId && p.MerchantId == merchantId)
            .Select(p => new { p.Id, p.PublicId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("payment_not_found", $"Payment '{paymentPublicId}' was not found.");

        var pageSize = Math.Clamp(query.PageSize, 1, PageRequestValidator.MaxPageSize);
        var dbQuery = _dbContext.Refunds
            .AsNoTracking()
            .Where(r => r.PaymentId == payment.Id && r.MerchantId == merchantId);

        if (TryDecodeCursor(query.Cursor, out var cursorCreatedAt, out var cursorId))
        {
            dbQuery = dbQuery.Where(r =>
                r.CreatedAtUtc < cursorCreatedAt ||
                (r.CreatedAtUtc == cursorCreatedAt && r.Id.CompareTo(cursorId) < 0));
        }

        var items = await dbQuery
            .OrderByDescending(r => r.CreatedAtUtc)
            .ThenByDescending(r => r.Id)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hasMore = items.Count > pageSize;
        var pageItems = hasMore ? items.Take(pageSize).ToList() : items;
        var nextCursor = hasMore && pageItems.Count > 0
            ? EncodeCursor(pageItems[^1].CreatedAtUtc, pageItems[^1].Id)
            : null;

        return new PagedResult<RefundDto>(
            pageItems.Select(r => ToDto(r, payment.PublicId, IsSimulatedProviderName(r.Provider))).ToArray(),
            pageSize,
            nextCursor,
            hasMore);
    }

    private static int ApplyRefundOutcome(
        Payment payment,
        Refund refund,
        PaymentAttempt attempt,
        ProviderRefundResult result,
        DateTimeOffset utcNow)
    {
        switch (result.Outcome)
        {
            case ProviderRefundOutcomeKind.Succeeded:
                attempt.MarkSucceeded(result.ProviderReference, utcNow);
                refund.MarkSucceeded(result.ProviderReference, result.ProviderStatus, utcNow);
                payment.ApplySucceededRefund(refund, utcNow);
                return 201;

            case ProviderRefundOutcomeKind.Pending:
                attempt.MarkSucceeded(result.ProviderReference, utcNow);
                refund.MarkPending(result.ProviderReference, result.ProviderStatus, utcNow);
                return 202;

            case ProviderRefundOutcomeKind.Processing:
                attempt.MarkSucceeded(result.ProviderReference, utcNow);
                refund.MarkProcessing(result.ProviderReference, result.ProviderStatus, utcNow);
                return 202;

            case ProviderRefundOutcomeKind.Failed:
                attempt.MarkFailed(result.FailureCode, result.FailureReason, utcNow);
                refund.MarkFailed(
                    result.FailureCode,
                    result.FailureReason,
                    result.ProviderReference,
                    result.ProviderStatus,
                    utcNow);
                return 201;

            case ProviderRefundOutcomeKind.Timeout:
            case ProviderRefundOutcomeKind.Unknown:
            default:
                attempt.MarkUnknown(result.FailureReason, utcNow);
                refund.MarkProcessing(result.ProviderReference, result.ProviderStatus ?? "unknown_outcome", utcNow);
                return 202;
        }
    }

    private void EnqueueOutboxAndAudit(
        Payment payment,
        Refund refund,
        string merchantPublicId,
        string auditActor,
        ProviderRefundResult providerResult,
        DateTimeOffset utcNow)
    {
        var eventType = providerResult.Outcome is ProviderRefundOutcomeKind.Timeout or ProviderRefundOutcomeKind.Unknown
            ? "refund.reconciliation_required"
            : $"refund.{refund.Status.ToString().ToLowerInvariant()}";

        var payload = JsonSerializer.Serialize(new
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
            outcome = providerResult.Outcome.ToString(),
            isSimulated = providerResult.IsSimulated,
            occurredAtUtc = utcNow
        }, JsonOptions);

        _outboxWriter.Enqueue(OutboxMessage.Create(
            "Refund",
            refund.Id,
            eventType,
            payload,
            utcNow,
            _correlationContext.CorrelationId));

        _auditRecorder.Record(AuditEntry.Record(
            actor: auditActor,
            action: "refund.created",
            resourceType: "Refund",
            resourceId: refund.PublicId,
            outcome: providerResult.Outcome.ToString(),
            utcNow: utcNow,
            merchantId: refund.MerchantId,
            correlationId: _correlationContext.CorrelationId,
            details: $"Payment={payment.PublicId};Status={refund.Status};Amount={refund.Amount.MinorUnits} {refund.Amount.Currency.Code}"));
    }

    private static RefundOperationResult HandleExistingClaim(IdempotencyClaimResult claim)
    {
        switch (claim.Outcome)
        {
            case IdempotencyClaimOutcome.PayloadMismatch:
                throw new ConflictException(
                    "idempotency_payload_mismatch",
                    "The Idempotency-Key was already used with a different refund payload.");

            case IdempotencyClaimOutcome.InProgress:
                throw new ConflictException(
                    "idempotency_in_progress",
                    "A refund request with this Idempotency-Key is currently being processed.");

            case IdempotencyClaimOutcome.FailedPreviously:
                throw new ConflictException(
                    "idempotency_previous_failure",
                    "A previous refund attempt with this Idempotency-Key failed. Use a new Idempotency-Key to retry.");

            case IdempotencyClaimOutcome.ReplayCompleted when !string.IsNullOrWhiteSpace(claim.StoredResponseBody):
                var replayedDto = JsonSerializer.Deserialize<RefundDto>(claim.StoredResponseBody, JsonOptions)
                    ?? throw new InvalidOperationException("Stored idempotency refund response could not be deserialized.");
                return new RefundOperationResult(
                    claim.StoredStatusCode ?? 200,
                    replayedDto,
                    IsIdempotentReplay: true);

            default:
                throw new ConflictException("idempotency_conflict", "Unable to replay idempotent refund request.");
        }
    }

    private (Guid MerchantId, string MerchantPublicId) RequireAuthenticatedMerchant()
    {
        if (!_merchantContext.IsAuthenticated ||
            !_merchantContext.MerchantId.HasValue ||
            string.IsNullOrWhiteSpace(_merchantContext.MerchantPublicId))
        {
            throw new ForbiddenException("missing_merchant_context", "Authenticated merchant context is required.");
        }

        return (_merchantContext.MerchantId.Value, _merchantContext.MerchantPublicId);
    }

    private static void RequireIdempotencyKey(string? idempotencyKey)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Trim().Length > 256)
        {
            throw new DomainException(
                "missing_idempotency_key",
                "A valid Idempotency-Key header (1-256 characters) is required for refund creation.");
        }
    }

    private static Dictionary<string, string>? NormalizeMetadata(Dictionary<string, string>? metadata)
    {
        if (metadata is null || metadata.Count == 0)
        {
            return null;
        }

        return metadata
            .OrderBy(kvp => kvp.Key, StringComparer.Ordinal)
            .ToDictionary(kvp => kvp.Key.Trim(), kvp => kvp.Value?.Trim() ?? string.Empty, StringComparer.Ordinal);
    }

    private static RefundDto ToDto(Refund refund, string paymentPublicId, bool isSimulated)
    {
        IReadOnlyDictionary<string, string>? metadata = null;
        if (!string.IsNullOrWhiteSpace(refund.MetadataJson))
        {
            metadata = JsonSerializer.Deserialize<Dictionary<string, string>>(refund.MetadataJson, JsonOptions);
        }

        return new RefundDto(
            refund.PublicId,
            paymentPublicId,
            refund.Amount.MinorUnits,
            refund.Amount.Currency.Code,
            refund.Status.ToString(),
            refund.Provider,
            refund.ProviderReference,
            refund.ProviderStatus,
            refund.MerchantReference,
            refund.Reason,
            metadata,
            refund.FailureCode,
            refund.FailureReason,
            refund.CreatedAtUtc,
            refund.UpdatedAtUtc,
            refund.CompletedAtUtc,
            isSimulated);
    }

    private static bool IsSimulatedProviderName(string? provider) =>
        string.Equals(provider, "mock", StringComparison.OrdinalIgnoreCase);

    private static string EncodeCursor(DateTimeOffset createdAtUtc, Guid id)
    {
        var raw = $"{createdAtUtc.UtcTicks}|{id:N}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
    }

    private static bool TryDecodeCursor(string? cursor, out DateTimeOffset createdAtUtc, out Guid id)
    {
        createdAtUtc = default;
        id = Guid.Empty;

        if (string.IsNullOrWhiteSpace(cursor))
        {
            return false;
        }

        try
        {
            var raw = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            var parts = raw.Split('|');
            if (parts.Length != 2 ||
                !long.TryParse(parts[0], out var ticks) ||
                !Guid.TryParseExact(parts[1], "N", out id))
            {
                return false;
            }

            createdAtUtc = new DateTimeOffset(ticks, TimeSpan.Zero);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
