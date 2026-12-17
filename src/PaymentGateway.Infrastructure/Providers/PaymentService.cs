using System.Text;
using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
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

public sealed class ReturnUrlValidationOptions
{
    public const string SectionName = "Security:ReturnUrl";

    public bool AllowHttpLocalhostInDevelopment { get; set; } = true;

    public string[] GlobalAllowedDomains { get; set; } = [];
}

/// <summary>
/// Coordinates payment lifecycle operations, idempotency, provider calls, outbox events, and audit records.
/// Never holds a database transaction open across an external provider call.
/// </summary>
public sealed class PaymentService : IPaymentService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IMerchantContext _merchantContext;
    private readonly IPaymentProviderResolver _providerResolver;
    private readonly IProviderCheckoutSessionBuilder _checkoutSessionBuilder;
    private readonly IIdempotencyService _idempotencyService;
    private readonly IOutboxWriter _outboxWriter;
    private readonly IAuditRecorder _auditRecorder;
    private readonly IClock _clock;
    private readonly ICorrelationContext _correlationContext;
    private readonly IHostEnvironment _environment;
    private readonly IOptionsMonitor<ReturnUrlValidationOptions> _returnUrlOptions;
    private readonly IValidator<CreatePaymentRequest> _createValidator;
    private readonly IValidator<CapturePaymentRequest> _captureValidator;
    private readonly IValidator<VerifyPaymentRequest> _verifyValidator;
    private readonly IValidator<ListPaymentsQuery> _listValidator;
    private readonly ILogger<PaymentService> _logger;

    public PaymentService(
        PaymentGatewayDbContext dbContext,
        IMerchantContext merchantContext,
        IPaymentProviderResolver providerResolver,
        IProviderCheckoutSessionBuilder checkoutSessionBuilder,
        IIdempotencyService idempotencyService,
        IOutboxWriter outboxWriter,
        IAuditRecorder auditRecorder,
        IClock clock,
        ICorrelationContext correlationContext,
        IHostEnvironment environment,
        IOptionsMonitor<ReturnUrlValidationOptions> returnUrlOptions,
        IValidator<CreatePaymentRequest> createValidator,
        IValidator<CapturePaymentRequest> captureValidator,
        IValidator<VerifyPaymentRequest> verifyValidator,
        IValidator<ListPaymentsQuery> listValidator,
        ILogger<PaymentService> logger)
    {
        _dbContext = dbContext;
        _merchantContext = merchantContext;
        _providerResolver = providerResolver;
        _checkoutSessionBuilder = checkoutSessionBuilder;
        _idempotencyService = idempotencyService;
        _outboxWriter = outboxWriter;
        _auditRecorder = auditRecorder;
        _clock = clock;
        _correlationContext = correlationContext;
        _environment = environment;
        _returnUrlOptions = returnUrlOptions;
        _createValidator = createValidator;
        _captureValidator = captureValidator;
        _verifyValidator = verifyValidator;
        _listValidator = listValidator;
        _logger = logger;
    }

    public async Task<PaymentOperationResult> CreatePaymentAsync(
        CreatePaymentRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        var (merchantId, merchantPublicId) = RequireAuthenticatedMerchant();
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

        var currency = Currency.FromCode(request.Currency);
        if (!merchant.AllowsCurrency(currency.Code))
        {
            throw new BusinessRuleValidationException(
                new MerchantMustAllowCurrencyRule(merchant.AllowedCurrencies, currency.Code));
        }

        if (merchant.MaxPaymentAmountMinorUnits.HasValue &&
            request.Amount > merchant.MaxPaymentAmountMinorUnits.Value)
        {
            throw new DomainException(
                "payment_limit_exceeded",
                $"Payment amount ({request.Amount}) exceeds merchant limit ({merchant.MaxPaymentAmountMinorUnits.Value}).");
        }

        ValidateReturnUrl(request.ReturnUrl, merchant);

        var money = Money.Positive(request.Amount, currency);
        var normalizedMetadata = NormalizeMetadata(request.Metadata);
        var canonicalPayload = new
        {
            amount = money.MinorUnits,
            currency = currency.Code,
            merchantReference = request.MerchantReference?.Trim(),
            description = request.Description?.Trim(),
            returnUrl = request.ReturnUrl?.Trim(),
            metadata = normalizedMetadata,
            captureImmediately = request.CaptureImmediately
        };

        const string operation = "create_payment";
        var requestHash = _idempotencyService.ComputeRequestHash(operation, canonicalPayload);
        var claim = await _idempotencyService.ClaimAsync(
            merchantId,
            operation,
            idempotencyKey,
            requestHash,
            cancellationToken);

        if (claim.Outcome != IdempotencyClaimOutcome.Claimed)
        {
            return HandleExistingIdempotencyClaim(claim);
        }

        var now = _clock.UtcNow;
        var provider = _providerResolver.Resolve(merchant.DefaultProvider);
        var providerName = provider.ProviderName;

        var metadataJson = normalizedMetadata is { Count: > 0 }
            ? JsonSerializer.Serialize(normalizedMetadata, JsonOptions)
            : null;

        var payment = Payment.Create(
            merchantId,
            money,
            providerName,
            now,
            request.MerchantReference,
            request.Description,
            request.ReturnUrl,
            metadataJson);

        var attempt = payment.RecordAttempt(
            PaymentOperationType.Create,
            $"{payment.PublicId}:create:1",
            now);

        _dbContext.Payments.Add(payment);

        try
        {
            // Commit initial Created state and attempt BEFORE calling the external PSP.
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IdempotencyService.IsUniqueConstraintViolation(ex))
        {
            _dbContext.Entry(attempt).State = EntityState.Detached;
            _dbContext.Entry(payment).State = EntityState.Detached;
            await _idempotencyService.FailAsync(
                claim.RecordId,
                409,
                "{\"title\":\"Duplicate merchant reference.\"}",
                cancellationToken);
            throw new ConflictException(
                "duplicate_merchant_reference",
                $"A payment with merchantReference '{request.MerchantReference}' already exists.");
        }

        ProviderOperationResult providerResult;
        try
        {
            providerResult = await provider.CreatePaymentAsync(
                new ProviderCreatePaymentRequest(
                    payment.PublicId,
                    payment.Amount.MinorUnits,
                    payment.Amount.Currency.Code,
                    attempt.ProviderIdempotencyKey,
                    payment.MerchantReference,
                    payment.Description,
                    payment.ReturnUrl,
                    request.CaptureImmediately,
                    normalizedMetadata),
                cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            providerResult = TimeoutResult(providerName);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Provider error during CreatePayment for {PaymentPublicId}. Marking outcome unknown. CorrelationId={CorrelationId}",
                payment.PublicId,
                _correlationContext.CorrelationId);

            providerResult = new ProviderOperationResult(
                providerName,
                ProviderOutcomeKind.Unknown,
                null,
                "provider_exception",
                null,
                null,
                "provider_error",
                "Provider communication failed; outcome requires reconciliation.",
                IsSimulatedProviderName(providerName));
        }

        var completedAt = _clock.UtcNow;
        if (!string.IsNullOrWhiteSpace(providerResult.ProviderOrderId))
        {
            payment.AssignProviderOrderId(providerResult.ProviderOrderId);
        }

        var httpStatus = ApplyCreateOutcome(payment, attempt, providerResult, completedAt);

        EnqueueOutboxAndAudit(
            payment,
            merchantPublicId,
            $"payment.{payment.Status.ToString().ToLowerInvariant()}",
            "payment.created",
            providerResult,
            completedAt);

        var dto = ToDto(payment, providerResult.IsSimulated);
        var serializedDto = JsonSerializer.Serialize(dto, JsonOptions);

        await _idempotencyService.StageCompletionAsync(
            claim.RecordId,
            httpStatus,
            payment.PublicId,
            serializedDto,
            cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);

        return new PaymentOperationResult(httpStatus, dto, IsIdempotentReplay: false);
    }

    public async Task<PaymentOperationResult> AuthorizePaymentAsync(
        string paymentPublicId,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        var (merchantId, merchantPublicId) = RequireAuthenticatedMerchant();
        RequireIdempotencyKey(idempotencyKey);

        var payment = await LoadOwnedPaymentAsync(paymentPublicId, merchantId, cancellationToken);

        if (!Payment.CanTransition(payment.Status, PaymentStatus.Authorized))
        {
            throw new InvalidPaymentStateTransitionException(payment.Status, PaymentStatus.Authorized);
        }

        var operation = $"authorize:{payment.PublicId}";
        var requestHash = _idempotencyService.ComputeRequestHash(operation, new { paymentId = payment.PublicId });
        var claim = await _idempotencyService.ClaimAsync(
            merchantId,
            operation,
            idempotencyKey,
            requestHash,
            cancellationToken);

        if (claim.Outcome != IdempotencyClaimOutcome.Claimed)
        {
            return HandleExistingIdempotencyClaim(claim);
        }

        var claimedRecordId = claim.RecordId;
        var provider = _providerResolver.Resolve(payment.Provider);

        var (reservedPayment, attempt) = await ReservePaymentOperationAsync(
            payment.Id,
            PaymentOperationType.Authorize,
            "authorize",
            claimedRecordId,
            locked => !Payment.CanTransition(locked.Status, PaymentStatus.Authorized)
                ? new InvalidPaymentStateTransitionException(locked.Status, PaymentStatus.Authorized)
                : null,
            cancellationToken);

        var providerResult = await ExecuteSafelyAsync(
            reservedPayment.Provider,
            reservedPayment.PublicId,
            () => provider.AuthorizePaymentAsync(
                new ProviderAuthorizePaymentRequest(
                    reservedPayment.PublicId,
                    reservedPayment.ProviderReference,
                    reservedPayment.Amount.MinorUnits,
                    reservedPayment.Amount.Currency.Code,
                    attempt.ProviderIdempotencyKey,
                    reservedPayment.MerchantReference),
                cancellationToken),
            cancellationToken);

        var completedAt = _clock.UtcNow;
        var httpStatus = ApplyAuthorizeOutcome(reservedPayment, attempt, providerResult, completedAt);

        EnqueueOutboxAndAudit(
            reservedPayment,
            merchantPublicId,
            $"payment.{reservedPayment.Status.ToString().ToLowerInvariant()}",
            "payment.authorized",
            providerResult,
            completedAt);

        var dto = ToDto(reservedPayment, providerResult.IsSimulated);
        await _idempotencyService.StageCompletionAsync(
            claimedRecordId,
            httpStatus,
            reservedPayment.PublicId,
            JsonSerializer.Serialize(dto, JsonOptions),
            cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);

        return new PaymentOperationResult(httpStatus, dto, IsIdempotentReplay: false);
    }

    public async Task<PaymentOperationResult> VerifyPaymentAsync(
        string paymentPublicId,
        VerifyPaymentRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        var (merchantId, merchantPublicId) = RequireAuthenticatedMerchant();
        RequireIdempotencyKey(idempotencyKey);
        await _verifyValidator.ValidateAndThrowAsync(request, cancellationToken);

        var payment = await LoadOwnedPaymentAsync(paymentPublicId, merchantId, cancellationToken);
        var operation = $"verify:{payment.PublicId}";
        var requestHash = _idempotencyService.ComputeRequestHash(
            operation,
            new
            {
                paymentId = payment.PublicId,
                orderId = request.ProviderOrderId.Trim(),
                providerPaymentId = request.ProviderPaymentId.Trim()
            });

        var claim = await _idempotencyService.ClaimAsync(
            merchantId,
            operation,
            idempotencyKey,
            requestHash,
            cancellationToken);

        if (claim.Outcome != IdempotencyClaimOutcome.Claimed)
        {
            return HandleExistingIdempotencyClaim(claim);
        }

        var provider = _providerResolver.Resolve(payment.Provider);
        var (reservedPayment, attempt) = await ReservePaymentOperationAsync(
            payment.Id,
            PaymentOperationType.Verify,
            "verify",
            claim.RecordId,
            locked => locked.Status is PaymentStatus.Failed or PaymentStatus.Cancelled or PaymentStatus.Refunded or PaymentStatus.PartiallyRefunded
                ? new InvalidPaymentStateTransitionException(locked.Status, PaymentStatus.Authorized)
                : null,
            cancellationToken);

        var expectedOrderId = reservedPayment.ProviderOrderId ?? reservedPayment.ProviderReference;
        var providerResult = await ExecuteSafelyAsync(
            reservedPayment.Provider,
            reservedPayment.PublicId,
            () => provider.VerifyPaymentAsync(
                new ProviderVerifyPaymentRequest(
                    reservedPayment.PublicId,
                    reservedPayment.Amount.MinorUnits,
                    reservedPayment.Amount.Currency.Code,
                    expectedOrderId,
                    request.ProviderOrderId.Trim(),
                    request.ProviderPaymentId.Trim(),
                    request.ProviderSignature.Trim()),
                cancellationToken),
            cancellationToken);

        var completedAt = _clock.UtcNow;

        if (providerResult.Outcome == ProviderOutcomeKind.Failed &&
            providerResult.FailureCode is "signature_verification_failed" or "order_mismatch" or "payment_attribute_mismatch")
        {
            attempt.MarkFailed(providerResult.FailureCode, providerResult.FailureReason, completedAt);
            _auditRecorder.Record(AuditEntry.Record(
                actor: $"merchant:{merchantPublicId}",
                action: "payment.verification_rejected",
                resourceType: "Payment",
                resourceId: reservedPayment.PublicId,
                outcome: "rejected",
                utcNow: completedAt,
                merchantId: reservedPayment.MerchantId,
                correlationId: _correlationContext.CorrelationId,
                details: $"Code={providerResult.FailureCode}"));

            var errorJson = JsonSerializer.Serialize(new
            {
                errorCode = providerResult.FailureCode,
                detail = providerResult.FailureReason
            }, JsonOptions);

            await _dbContext.SaveChangesAsync(cancellationToken);
            await _idempotencyService.FailAsync(claim.RecordId, 422, errorJson, cancellationToken);

            throw new DomainException(
                providerResult.FailureCode,
                providerResult.FailureReason ?? "Payment signature verification failed.");
        }

        if (!string.IsNullOrWhiteSpace(providerResult.ProviderOrderId))
        {
            reservedPayment.AssignProviderOrderId(providerResult.ProviderOrderId);
        }

        var httpStatus = ApplyVerifyOutcome(reservedPayment, attempt, providerResult, completedAt);

        EnqueueOutboxAndAudit(
            reservedPayment,
            merchantPublicId,
            $"payment.{reservedPayment.Status.ToString().ToLowerInvariant()}",
            "payment.verified",
            providerResult,
            completedAt);

        var dto = ToDto(reservedPayment, providerResult.IsSimulated);
        await _idempotencyService.StageCompletionAsync(
            claim.RecordId,
            httpStatus,
            reservedPayment.PublicId,
            JsonSerializer.Serialize(dto, JsonOptions),
            cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);

        return new PaymentOperationResult(httpStatus, dto, IsIdempotentReplay: false);
    }

    public async Task<PaymentOperationResult> CapturePaymentAsync(
        string paymentPublicId,
        CapturePaymentRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        var (merchantId, merchantPublicId) = RequireAuthenticatedMerchant();
        RequireIdempotencyKey(idempotencyKey);
        await _captureValidator.ValidateAndThrowAsync(request, cancellationToken);

        var payment = await LoadOwnedPaymentAsync(paymentPublicId, merchantId, cancellationToken);
        var captureAmount = request.Amount ?? payment.Amount.MinorUnits;

        var operation = $"capture:{payment.PublicId}";
        var requestHash = _idempotencyService.ComputeRequestHash(
            operation,
            new { paymentId = payment.PublicId, amount = captureAmount });

        var claim = await _idempotencyService.ClaimAsync(
            merchantId,
            operation,
            idempotencyKey,
            requestHash,
            cancellationToken);

        if (claim.Outcome != IdempotencyClaimOutcome.Claimed)
        {
            return HandleExistingIdempotencyClaim(claim);
        }

        var provider = _providerResolver.Resolve(payment.Provider);

        var (reservedPayment, attempt) = await ReservePaymentOperationAsync(
            payment.Id,
            PaymentOperationType.Capture,
            "capture",
            claim.RecordId,
            locked =>
            {
                if (locked.Status != PaymentStatus.Authorized)
                {
                    return new InvalidPaymentStateTransitionException(locked.Status, PaymentStatus.Captured);
                }

                if (captureAmount <= 0 || captureAmount > locked.Amount.MinorUnits)
                {
                    return new DomainException(
                        "invalid_capture_amount",
                        $"Capture amount ({captureAmount}) must be between 1 and {locked.Amount.MinorUnits} minor units.");
                }

                if (captureAmount < locked.Amount.MinorUnits && !provider.SupportsPartialCapture)
                {
                    return new DomainException(
                        "partial_capture_not_supported",
                        $"Provider '{provider.ProviderName}' does not support partial capture.");
                }

                return null;
            },
            cancellationToken);

        var providerResult = await ExecuteSafelyAsync(
            reservedPayment.Provider,
            reservedPayment.PublicId,
            () => provider.CapturePaymentAsync(
                new ProviderCapturePaymentRequest(
                    reservedPayment.PublicId,
                    reservedPayment.ProviderReference,
                    captureAmount,
                    reservedPayment.Amount.Currency.Code,
                    attempt.ProviderIdempotencyKey),
                cancellationToken),
            cancellationToken);

        var completedAt = _clock.UtcNow;
        var httpStatus = ApplyCaptureOutcome(reservedPayment, attempt, captureAmount, providerResult, completedAt);

        EnqueueOutboxAndAudit(
            reservedPayment,
            merchantPublicId,
            $"payment.{reservedPayment.Status.ToString().ToLowerInvariant()}",
            "payment.captured",
            providerResult,
            completedAt);

        var dto = ToDto(reservedPayment, providerResult.IsSimulated);
        await _idempotencyService.StageCompletionAsync(
            claim.RecordId,
            httpStatus,
            reservedPayment.PublicId,
            JsonSerializer.Serialize(dto, JsonOptions),
            cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);

        return new PaymentOperationResult(httpStatus, dto, IsIdempotentReplay: false);
    }

    public async Task<PaymentOperationResult> CancelPaymentAsync(
        string paymentPublicId,
        CancelPaymentRequest? request,
        string? idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        var (merchantId, merchantPublicId) = RequireAuthenticatedMerchant();
        var payment = await LoadOwnedPaymentAsync(paymentPublicId, merchantId, cancellationToken);

        Guid? claimedRecordId = null;
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            var operation = $"cancel:{payment.PublicId}";
            var requestHash = _idempotencyService.ComputeRequestHash(
                operation,
                new { paymentId = payment.PublicId, reason = request?.Reason?.Trim() });

            var claim = await _idempotencyService.ClaimAsync(
                merchantId,
                operation,
                idempotencyKey,
                requestHash,
                cancellationToken);

            if (claim.Outcome != IdempotencyClaimOutcome.Claimed)
            {
                return HandleExistingIdempotencyClaim(claim);
            }

            claimedRecordId = claim.RecordId;
        }

        var (reservedPayment, attempt) = await ReservePaymentOperationAsync(
            payment.Id,
            PaymentOperationType.Cancel,
            "cancel",
            claimedRecordId,
            locked => !Payment.CanTransition(locked.Status, PaymentStatus.Cancelled)
                ? new InvalidPaymentStateTransitionException(locked.Status, PaymentStatus.Cancelled)
                : null,
            cancellationToken);

        var provider = _providerResolver.Resolve(reservedPayment.Provider);
        var providerResult = await ExecuteSafelyAsync(
            reservedPayment.Provider,
            reservedPayment.PublicId,
            () => provider.CancelPaymentAsync(
                new ProviderCancelPaymentRequest(
                    reservedPayment.PublicId,
                    reservedPayment.ProviderReference,
                    attempt.ProviderIdempotencyKey,
                    request?.Reason),
                cancellationToken),
            cancellationToken);

        var completedAt = _clock.UtcNow;
        var httpStatus = ApplyCancelOutcome(reservedPayment, attempt, providerResult, completedAt);

        EnqueueOutboxAndAudit(
            reservedPayment,
            merchantPublicId,
            $"payment.{reservedPayment.Status.ToString().ToLowerInvariant()}",
            "payment.cancelled",
            providerResult,
            completedAt);

        var dto = ToDto(reservedPayment, providerResult.IsSimulated);
        if (claimedRecordId.HasValue)
        {
            await _idempotencyService.StageCompletionAsync(
                claimedRecordId.Value,
                httpStatus,
                reservedPayment.PublicId,
                JsonSerializer.Serialize(dto, JsonOptions),
                cancellationToken);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);

        return new PaymentOperationResult(httpStatus, dto, IsIdempotentReplay: false);
    }

    public async Task<PaymentDto> GetPaymentAsync(
        string paymentPublicId,
        CancellationToken cancellationToken = default)
    {
        var (merchantId, _) = RequireAuthenticatedMerchant();

        var payment = await _dbContext.Payments
            .AsNoTracking()
            .Include(p => p.Attempts)
            .FirstOrDefaultAsync(
                p => p.PublicId == paymentPublicId && p.MerchantId == merchantId,
                cancellationToken)
            ?? throw new NotFoundException("payment_not_found", $"Payment '{paymentPublicId}' was not found.");

        return ToDto(payment, IsSimulatedProviderName(payment.Provider));
    }

    public async Task<PagedResult<PaymentDto>> ListPaymentsAsync(
        ListPaymentsQuery query,
        CancellationToken cancellationToken = default)
    {
        var (merchantId, _) = RequireAuthenticatedMerchant();
        await _listValidator.ValidateAndThrowAsync(query, cancellationToken);

        var pageSize = Math.Clamp(query.PageSize, 1, PageRequestValidator.MaxPageSize);
        var dbQuery = _dbContext.Payments
            .AsNoTracking()
            .Include(p => p.Attempts)
            .Where(p => p.MerchantId == merchantId);

        if (!string.IsNullOrWhiteSpace(query.Status) &&
            Enum.TryParse<PaymentStatus>(query.Status, ignoreCase: true, out var statusFilter))
        {
            dbQuery = dbQuery.Where(p => p.Status == statusFilter);
        }

        if (query.FromUtc.HasValue)
        {
            dbQuery = dbQuery.Where(p => p.CreatedAtUtc >= query.FromUtc.Value);
        }

        if (query.ToUtc.HasValue)
        {
            dbQuery = dbQuery.Where(p => p.CreatedAtUtc <= query.ToUtc.Value);
        }

        if (!string.IsNullOrWhiteSpace(query.MerchantReference))
        {
            var reference = query.MerchantReference.Trim();
            dbQuery = dbQuery.Where(p => p.MerchantReference == reference);
        }

        if (TryDecodeCursor(query.Cursor, out var cursorCreatedAt, out var cursorId))
        {
            dbQuery = dbQuery.Where(p =>
                p.CreatedAtUtc < cursorCreatedAt ||
                (p.CreatedAtUtc == cursorCreatedAt && p.Id.CompareTo(cursorId) < 0));
        }

        var items = await dbQuery
            .OrderByDescending(p => p.CreatedAtUtc)
            .ThenByDescending(p => p.Id)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hasMore = items.Count > pageSize;
        var pageItems = hasMore ? items.Take(pageSize).ToList() : items;
        var nextCursor = hasMore && pageItems.Count > 0
            ? EncodeCursor(pageItems[^1].CreatedAtUtc, pageItems[^1].Id)
            : null;

        return new PagedResult<PaymentDto>(
            pageItems.Select(p => ToDto(p, IsSimulatedProviderName(p.Provider))).ToArray(),
            pageSize,
            nextCursor,
            hasMore);
    }

    private async Task<(Payment Payment, PaymentAttempt Attempt)> ReservePaymentOperationAsync(
        Guid paymentId,
        PaymentOperationType operationType,
        string operationKeySuffix,
        Guid? claimedRecordId,
        Func<Payment, Exception?> validateLockedPayment,
        CancellationToken cancellationToken)
    {
        try
        {
            var strategy = _dbContext.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                await using var tx = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

                // Briefly serialize concurrent mutations on this payment row; lock is released before PSP I/O.
                await _dbContext.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM Payments WITH (UPDLOCK, ROWLOCK) WHERE Id = {paymentId}",
                    cancellationToken);

                var locked = await _dbContext.Payments
                    .Include(p => p.Attempts)
                    .FirstAsync(p => p.Id == paymentId, cancellationToken);

                var validationFailure = validateLockedPayment(locked);
                if (validationFailure is not null)
                {
                    throw validationFailure;
                }

                if (locked.Attempts.Any(a =>
                    a.Operation == operationType &&
                    a.Status == PaymentAttemptStatus.Initiated))
                {
                    throw new ConflictException(
                        "concurrent_operation_in_progress",
                        $"Another {operationType} operation is already in progress for this payment.");
                }

                var now = _clock.UtcNow;
                var attemptNumber = locked.Attempts.Count + 1;
                var attempt = locked.RecordAttempt(
                    operationType,
                    $"{locked.PublicId}:{operationKeySuffix}:{attemptNumber}",
                    now);

                await _dbContext.SaveChangesAsync(cancellationToken);
                await tx.CommitAsync(cancellationToken);

                return (locked, attempt);
            });
        }
        catch (Exception ex) when (ex is DomainException or BusinessRuleValidationException)
        {
            _dbContext.ChangeTracker.Clear();
            if (claimedRecordId.HasValue)
            {
                var errorBody = JsonSerializer.Serialize(
                    new { errorCode = (ex as DomainException)?.Code ?? "business_rule_violation", detail = ex.Message },
                    JsonOptions);
                await _idempotencyService.FailAsync(claimedRecordId.Value, 422, errorBody, cancellationToken);
            }
            throw;
        }
        catch (ConflictException ex)
        {
            _dbContext.ChangeTracker.Clear();
            if (claimedRecordId.HasValue)
            {
                var errorBody = JsonSerializer.Serialize(
                    new { errorCode = ex.Code, detail = ex.Message },
                    JsonOptions);
                await _idempotencyService.FailAsync(claimedRecordId.Value, 409, errorBody, cancellationToken);
            }
            throw;
        }
    }

    private async Task<Payment> LoadOwnedPaymentAsync(
        string paymentPublicId,
        Guid merchantId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Payments
            .Include(p => p.Attempts)
            .FirstOrDefaultAsync(
                p => p.PublicId == paymentPublicId && p.MerchantId == merchantId,
                cancellationToken)
            ?? throw new NotFoundException("payment_not_found", $"Payment '{paymentPublicId}' was not found.");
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
                "A valid Idempotency-Key header (1-256 characters) is required for this operation.");
        }
    }

    private void ValidateReturnUrl(string? returnUrl, Merchant merchant)
    {
        if (string.IsNullOrWhiteSpace(returnUrl))
        {
            return;
        }

        if (!Uri.TryCreate(returnUrl.Trim(), UriKind.Absolute, out var uri))
        {
            throw new DomainException("invalid_return_url", "ReturnUrl must be a valid absolute URI.");
        }

        var options = _returnUrlOptions.CurrentValue;
        var isDevLocalhost =
            (_environment.IsDevelopment() || _environment.IsEnvironment("Testing")) &&
            options.AllowHttpLocalhostInDevelopment &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase));

        if (!isDevLocalhost && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainException("invalid_return_url_scheme", "ReturnUrl must use HTTPS.");
        }

        if (!merchant.IsReturnDomainAllowed(uri.Host))
        {
            throw new DomainException(
                "return_url_domain_not_allowed",
                $"ReturnUrl host '{uri.Host}' is not in the merchant's approved return domain allowlist.");
        }

        if (options.GlobalAllowedDomains.Length > 0 &&
            !options.GlobalAllowedDomains.Any(d =>
                string.Equals(uri.Host, d, StringComparison.OrdinalIgnoreCase) ||
                uri.Host.EndsWith($".{d}", StringComparison.OrdinalIgnoreCase)))
        {
            throw new DomainException(
                "return_url_domain_not_allowed",
                $"ReturnUrl host '{uri.Host}' is not permitted by gateway policy.");
        }
    }

    private async Task<ProviderOperationResult> ExecuteSafelyAsync(
        string providerName,
        string paymentPublicId,
        Func<Task<ProviderOperationResult>> action,
        CancellationToken cancellationToken)
    {
        try
        {
            return await action();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return TimeoutResult(providerName);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Provider exception for payment {PaymentPublicId}. Marking attempt unknown. CorrelationId={CorrelationId}",
                paymentPublicId,
                _correlationContext.CorrelationId);

            return new ProviderOperationResult(
                providerName,
                ProviderOutcomeKind.Unknown,
                null,
                "provider_exception",
                null,
                null,
                "provider_error",
                "Provider communication failed; outcome requires reconciliation.",
                IsSimulatedProviderName(providerName));
        }
    }

    private static ProviderOperationResult TimeoutResult(string providerName) =>
        new(
            providerName,
            ProviderOutcomeKind.Timeout,
            null,
            "timeout",
            null,
            null,
            "provider_timeout",
            "Provider request timed out; outcome requires reconciliation.",
            IsSimulatedProviderName(providerName));

    private static int ApplyCreateOutcome(
        Payment payment,
        PaymentAttempt attempt,
        ProviderOperationResult result,
        DateTimeOffset utcNow)
    {
        switch (result.Outcome)
        {
            case ProviderOutcomeKind.Captured:
                attempt.MarkSucceeded(result.ProviderReference, utcNow);
                payment.Capture(result.CapturedMinorUnits ?? payment.Amount.MinorUnits, result.ProviderReference, result.ProviderStatus, utcNow);
                return 201;

            case ProviderOutcomeKind.Authorized:
                attempt.MarkSucceeded(result.ProviderReference, utcNow);
                payment.Authorize(result.ProviderReference, result.ProviderStatus, utcNow);
                return 201;

            case ProviderOutcomeKind.RequiresAction:
                attempt.MarkSucceeded(result.ProviderReference, utcNow);
                payment.MarkRequiresAction(result.ProviderReference, result.ProviderStatus, utcNow, result.NextActionUrl);
                return 202;

            case ProviderOutcomeKind.Pending:
                attempt.MarkSucceeded(result.ProviderReference, utcNow);
                payment.MarkProcessing(result.ProviderReference, result.ProviderStatus, utcNow);
                return 202;

            case ProviderOutcomeKind.Failed:
                attempt.MarkFailed(result.FailureCode, result.FailureReason, utcNow);
                payment.Fail(result.FailureCode, result.FailureReason, result.ProviderReference, result.ProviderStatus, utcNow);
                return 201;

            case ProviderOutcomeKind.Timeout:
            case ProviderOutcomeKind.Unknown:
            default:
                attempt.MarkUnknown(result.FailureReason, utcNow);
                payment.MarkProcessing(result.ProviderReference, result.ProviderStatus, utcNow);
                return 202;
        }
    }

    private static int ApplyAuthorizeOutcome(
        Payment payment,
        PaymentAttempt attempt,
        ProviderOperationResult result,
        DateTimeOffset utcNow)
    {
        switch (result.Outcome)
        {
            case ProviderOutcomeKind.Authorized:
                attempt.MarkSucceeded(result.ProviderReference, utcNow);
                payment.Authorize(result.ProviderReference, result.ProviderStatus, utcNow);
                return 200;

            case ProviderOutcomeKind.Pending:
                attempt.MarkSucceeded(result.ProviderReference, utcNow);
                if (payment.Status != PaymentStatus.Processing)
                {
                    payment.MarkProcessing(result.ProviderReference, result.ProviderStatus, utcNow);
                }
                return 202;

            case ProviderOutcomeKind.Failed:
                attempt.MarkFailed(result.FailureCode, result.FailureReason, utcNow);
                payment.Fail(result.FailureCode, result.FailureReason, result.ProviderReference, result.ProviderStatus, utcNow);
                return 200;

            case ProviderOutcomeKind.Timeout:
            case ProviderOutcomeKind.Unknown:
            default:
                attempt.MarkUnknown(result.FailureReason, utcNow);
                if (payment.Status != PaymentStatus.Processing)
                {
                    payment.MarkProcessing(result.ProviderReference, result.ProviderStatus, utcNow);
                }
                return 202;
        }
    }

    private static int ApplyCaptureOutcome(
        Payment payment,
        PaymentAttempt attempt,
        long captureMinorUnits,
        ProviderOperationResult result,
        DateTimeOffset utcNow)
    {
        switch (result.Outcome)
        {
            case ProviderOutcomeKind.Captured:
                attempt.MarkSucceeded(result.ProviderReference, utcNow);
                payment.Capture(result.CapturedMinorUnits ?? captureMinorUnits, result.ProviderReference, result.ProviderStatus, utcNow);
                return 200;

            case ProviderOutcomeKind.Failed:
                attempt.MarkFailed(result.FailureCode, result.FailureReason, utcNow);
                payment.Fail(result.FailureCode, result.FailureReason, result.ProviderReference, result.ProviderStatus, utcNow);
                return 200;

            case ProviderOutcomeKind.Timeout:
            case ProviderOutcomeKind.Unknown:
            default:
                attempt.MarkUnknown(result.FailureReason, utcNow);
                return 202;
        }
    }

    private static int ApplyVerifyOutcome(
        Payment payment,
        PaymentAttempt attempt,
        ProviderOperationResult result,
        DateTimeOffset utcNow)
    {
        switch (result.Outcome)
        {
            case ProviderOutcomeKind.Captured:
                attempt.MarkSucceeded(result.ProviderReference, utcNow);
                if (payment.Status != PaymentStatus.Captured)
                {
                    payment.Capture(
                        result.CapturedMinorUnits ?? payment.Amount.MinorUnits,
                        result.ProviderReference,
                        result.ProviderStatus,
                        utcNow);
                }
                return 200;

            case ProviderOutcomeKind.Authorized:
                attempt.MarkSucceeded(result.ProviderReference, utcNow);
                if (payment.Status != PaymentStatus.Authorized && payment.Status != PaymentStatus.Captured)
                {
                    payment.Authorize(result.ProviderReference, result.ProviderStatus, utcNow);
                }
                return 200;

            case ProviderOutcomeKind.Failed:
                attempt.MarkFailed(result.FailureCode, result.FailureReason, utcNow);
                if (payment.Status != PaymentStatus.Failed)
                {
                    payment.Fail(result.FailureCode, result.FailureReason, result.ProviderReference, result.ProviderStatus, utcNow);
                }
                return 200;

            case ProviderOutcomeKind.Pending:
            case ProviderOutcomeKind.Timeout:
            case ProviderOutcomeKind.Unknown:
            default:
                if (result.Outcome == ProviderOutcomeKind.Pending)
                {
                    attempt.MarkSucceeded(result.ProviderReference, utcNow);
                }
                else
                {
                    attempt.MarkUnknown(result.FailureReason, utcNow);
                }

                if (payment.Status != PaymentStatus.Processing &&
                    payment.Status != PaymentStatus.Authorized &&
                    payment.Status != PaymentStatus.Captured)
                {
                    payment.MarkProcessing(result.ProviderReference, result.ProviderStatus, utcNow);
                }
                return 202;
        }
    }

    private static int ApplyCancelOutcome(
        Payment payment,
        PaymentAttempt attempt,
        ProviderOperationResult result,
        DateTimeOffset utcNow)
    {
        switch (result.Outcome)
        {
            case ProviderOutcomeKind.Failed:
                attempt.MarkFailed(result.FailureCode, result.FailureReason, utcNow);
                return 422;

            case ProviderOutcomeKind.Timeout:
            case ProviderOutcomeKind.Unknown:
                attempt.MarkUnknown(result.FailureReason, utcNow);
                return 202;

            default:
                attempt.MarkSucceeded(result.ProviderReference, utcNow);
                payment.Cancel(result.ProviderStatus, utcNow);
                return 200;
        }
    }

    private void EnqueueOutboxAndAudit(
        Payment payment,
        string merchantPublicId,
        string outboxEventType,
        string auditAction,
        ProviderOperationResult providerResult,
        DateTimeOffset utcNow)
    {
        var eventType = providerResult.Outcome is ProviderOutcomeKind.Timeout or ProviderOutcomeKind.Unknown
            ? "payment.reconciliation_required"
            : outboxEventType;

        var payload = JsonSerializer.Serialize(new
        {
            paymentPublicId = payment.PublicId,
            merchantPublicId,
            status = payment.Status.ToString(),
            amountMinorUnits = payment.Amount.MinorUnits,
            capturedMinorUnits = payment.CapturedMinorUnits,
            currency = payment.Amount.Currency.Code,
            provider = payment.Provider,
            providerReference = payment.ProviderReference,
            outcome = providerResult.Outcome.ToString(),
            isSimulated = providerResult.IsSimulated,
            occurredAtUtc = utcNow
        }, JsonOptions);

        _outboxWriter.Enqueue(OutboxMessage.Create(
            "Payment",
            payment.Id,
            eventType,
            payload,
            utcNow,
            _correlationContext.CorrelationId));

        _auditRecorder.Record(AuditEntry.Record(
            actor: $"merchant:{merchantPublicId}",
            action: auditAction,
            resourceType: "Payment",
            resourceId: payment.PublicId,
            outcome: providerResult.Outcome.ToString(),
            utcNow: utcNow,
            merchantId: payment.MerchantId,
            correlationId: _correlationContext.CorrelationId,
            details: $"Status={payment.Status};Amount={payment.Amount.MinorUnits} {payment.Amount.Currency.Code}"));
    }

    private static PaymentOperationResult HandleExistingIdempotencyClaim(IdempotencyClaimResult claim)
    {
        switch (claim.Outcome)
        {
            case IdempotencyClaimOutcome.PayloadMismatch:
                throw new ConflictException(
                    "idempotency_payload_mismatch",
                    "The Idempotency-Key was already used with a different request payload.");

            case IdempotencyClaimOutcome.InProgress:
                throw new ConflictException(
                    "idempotency_in_progress",
                    "A request with this Idempotency-Key is currently being processed.");

            case IdempotencyClaimOutcome.FailedPreviously:
                throw new ConflictException(
                    "idempotency_previous_failure",
                    "A previous attempt with this Idempotency-Key failed. Use a new Idempotency-Key if retrying a corrected request.");

            case IdempotencyClaimOutcome.ReplayCompleted when !string.IsNullOrWhiteSpace(claim.StoredResponseBody):
                var replayedDto = JsonSerializer.Deserialize<PaymentDto>(claim.StoredResponseBody, JsonOptions)
                    ?? throw new InvalidOperationException("Stored idempotency response body could not be deserialized.");
                return new PaymentOperationResult(
                    claim.StoredStatusCode ?? 200,
                    replayedDto,
                    IsIdempotentReplay: true);

            default:
                throw new ConflictException(
                    "idempotency_conflict",
                    "Unable to replay idempotent operation.");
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

    private PaymentDto ToDto(Payment payment, bool isSimulated)
    {
        IReadOnlyDictionary<string, string>? metadata = null;
        if (!string.IsNullOrWhiteSpace(payment.MetadataJson))
        {
            metadata = JsonSerializer.Deserialize<Dictionary<string, string>>(payment.MetadataJson, JsonOptions);
        }

        var attempts = payment.Attempts
            .OrderBy(a => a.AttemptNumber)
            .Select(a => new PaymentAttemptDto(
                a.PublicId,
                a.AttemptNumber,
                a.Operation.ToString(),
                a.Status.ToString(),
                a.Provider,
                a.ProviderReference,
                a.FailureCode,
                a.FailureMessage,
                a.StartedAtUtc,
                a.CompletedAtUtc))
            .ToArray();

        var checkout = _checkoutSessionBuilder.BuildCheckoutSession(
            payment.Provider,
            payment.ProviderOrderId,
            payment.Amount.MinorUnits,
            payment.Amount.Currency.Code,
            payment.Status.ToString());

        return new PaymentDto(
            payment.PublicId,
            payment.MerchantReference,
            payment.Amount.MinorUnits,
            payment.Amount.Currency.Code,
            payment.CapturedMinorUnits,
            payment.RefundedMinorUnits,
            payment.Status.ToString(),
            payment.Provider,
            payment.ProviderReference,
            payment.ProviderStatus,
            payment.Description,
            payment.ReturnUrl,
            payment.NextActionUrl,
            metadata,
            payment.FailureCode,
            payment.FailureReason,
            payment.CreatedAtUtc,
            payment.AuthorizedAtUtc,
            payment.CapturedAtUtc,
            payment.CancelledAtUtc,
            payment.FailedAtUtc,
            attempts,
            isSimulated,
            payment.ProviderOrderId,
            checkout);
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
