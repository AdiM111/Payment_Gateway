using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.Infrastructure.Providers;

/// <summary>
/// Razorpay API v1 payment provider adapter (Sandbox-ready).
/// Implements Orders API, Checkout HMAC-SHA256 verification + authoritative GET payment lookup,
/// Capture, Safe Cancel, Status Synchronization, Refunds, bounded GET retries, and sanitized error mapping.
/// </summary>
public sealed class RazorpayPaymentProvider : IPaymentProvider
{
    public const string HttpClientName = "RazorpayApiClient";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IOptionsMonitor<RazorpayOptions> _options;
    private readonly ILogger<RazorpayPaymentProvider> _logger;

    public RazorpayPaymentProvider(
        IHttpClientFactory httpClientFactory,
        IOptionsMonitor<RazorpayOptions> options,
        ILogger<RazorpayPaymentProvider> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options;
        _logger = logger;
    }

    public string ProviderName => "razorpay";

    // Razorpay captures exact authorized amounts via POST /v1/payments/{id}/capture.
    public bool SupportsPartialCapture => false;

    public bool SupportsMultiplePartialRefunds => true;

    public async Task<ProviderOperationResult> CreatePaymentAsync(
        ProviderCreatePaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        var opts = _options.CurrentValue;
        if (!TryValidateOperationalConfig(opts, out var configFailure))
        {
            return ConfigFailureResult(configFailure);
        }

        // Do NOT blind-retry mutating order creation POSTs; use receipt + internal idempotency instead.
        var receipt = string.IsNullOrWhiteSpace(request.MerchantReference)
            ? request.PaymentPublicId
            : request.MerchantReference.Trim();

        if (receipt.Length > 40)
        {
            receipt = receipt[..40];
        }

        var notes = BuildNotes(request.Metadata, ("gateway_payment_id", request.PaymentPublicId), ("description", request.Description));
        var payload = new
        {
            amount = request.AmountMinorUnits,
            currency = request.CurrencyCode.ToUpperInvariant(),
            receipt,
            payment_capture = request.CaptureImmediately ? 1 : 0,
            notes
        };

        var response = await SendAsync(HttpMethod.Post, "orders", payload, opts, allowRetry: false, cancellationToken);
        if (!response.TransportSucceeded)
        {
            return new ProviderOperationResult(
                ProviderName,
                response.IsTimeout ? ProviderOutcomeKind.Timeout : ProviderOutcomeKind.Unknown,
                null,
                response.StatusText,
                null,
                null,
                response.ErrorCode,
                response.ErrorDescription,
                IsSimulated: false);
        }

        if (!response.HttpSuccess)
        {
            return MapHttpError(response, existingReference: null, defaultFailureCode: "order_creation_failed");
        }

        var order = JsonSerializer.Deserialize<RazorpayOrderResponse>(response.Body, JsonOptions);
        if (order is null || string.IsNullOrWhiteSpace(order.Id))
        {
            return new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Unknown,
                null,
                "invalid_provider_response",
                null,
                null,
                "invalid_provider_response",
                "Razorpay returned an order response without an order identifier.",
                IsSimulated: false);
        }

        return new ProviderOperationResult(
            ProviderName,
            ProviderOutcomeKind.RequiresAction,
            order.Id,
            order.Status ?? "created",
            null,
            null,
            null,
            null,
            IsSimulated: false,
            ProviderOrderId: order.Id);
    }

    public async Task<ProviderOperationResult> AuthorizePaymentAsync(
        ProviderAuthorizePaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        return await GetPaymentStatusAsync(
            new ProviderStatusRequest(request.PaymentPublicId, request.ExistingProviderReference, request.ProviderIdempotencyKey),
            cancellationToken);
    }

    public async Task<ProviderOperationResult> VerifyPaymentAsync(
        ProviderVerifyPaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        var opts = _options.CurrentValue;
        if (!TryValidateOperationalConfig(opts, out var configFailure))
        {
            return ConfigFailureResult(configFailure);
        }

        if (!string.IsNullOrWhiteSpace(request.ExpectedOrderId) &&
            !string.Equals(request.ExpectedOrderId.Trim(), request.ProvidedOrderId.Trim(), StringComparison.Ordinal))
        {
            return new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Failed,
                request.ExpectedOrderId,
                "order_mismatch",
                null,
                null,
                "order_mismatch",
                "Checkout order identifier does not match the payment's registered Razorpay order.",
                IsSimulated: false,
                ProviderOrderId: request.ExpectedOrderId);
        }

        if (!VerifyCheckoutSignature(
                request.ProvidedOrderId.Trim(),
                request.ProvidedPaymentId.Trim(),
                request.ProvidedSignature.Trim(),
                opts.KeySecret))
        {
            _logger.LogWarning(
                "Rejected invalid Razorpay checkout signature for payment {PaymentPublicId}.",
                request.PaymentPublicId);

            return new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Failed,
                request.ExpectedOrderId,
                "signature_verification_failed",
                null,
                null,
                "signature_verification_failed",
                "Razorpay payment signature verification failed.",
                IsSimulated: false,
                ProviderOrderId: request.ProvidedOrderId.Trim());
        }

        // Signature is valid; query Razorpay authoritatively before moving financial state.
        var fetchResponse = await SendAsync(
            HttpMethod.Get,
            $"payments/{Uri.EscapeDataString(request.ProvidedPaymentId.Trim())}",
            body: null,
            opts,
            allowRetry: true,
            cancellationToken);

        if (!fetchResponse.TransportSucceeded)
        {
            return new ProviderOperationResult(
                ProviderName,
                fetchResponse.IsTimeout ? ProviderOutcomeKind.Timeout : ProviderOutcomeKind.Unknown,
                request.ProvidedPaymentId.Trim(),
                fetchResponse.StatusText,
                null,
                null,
                fetchResponse.ErrorCode,
                fetchResponse.ErrorDescription,
                IsSimulated: false,
                ProviderOrderId: request.ProvidedOrderId.Trim());
        }

        if (!fetchResponse.HttpSuccess)
        {
            if (fetchResponse.StatusCode == HttpStatusCode.TooManyRequests || (int?)fetchResponse.StatusCode >= 500)
            {
                return new ProviderOperationResult(
                    ProviderName,
                    ProviderOutcomeKind.Unknown,
                    request.ProvidedPaymentId.Trim(),
                    "rate_limited_or_unavailable",
                    null,
                    null,
                    fetchResponse.ErrorCode ?? "provider_unavailable",
                    fetchResponse.ErrorDescription ?? "Authoritative payment fetch deferred for reconciliation.",
                    IsSimulated: false,
                    ProviderOrderId: request.ProvidedOrderId.Trim());
            }

            return MapHttpError(fetchResponse, request.ProvidedPaymentId.Trim(), "payment_verification_failed");
        }

        var paymentEntity = JsonSerializer.Deserialize<RazorpayPaymentResponse>(fetchResponse.Body, JsonOptions);
        if (paymentEntity is null || string.IsNullOrWhiteSpace(paymentEntity.Id))
        {
            return new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Unknown,
                request.ProvidedPaymentId.Trim(),
                "invalid_provider_response",
                null,
                null,
                "invalid_provider_response",
                "Razorpay returned an unreadable payment entity.",
                IsSimulated: false,
                ProviderOrderId: request.ProvidedOrderId.Trim());
        }

        if (!string.Equals(paymentEntity.OrderId, request.ProvidedOrderId.Trim(), StringComparison.Ordinal) ||
            paymentEntity.Amount != request.ExpectedAmountMinorUnits ||
            !string.Equals(paymentEntity.Currency, request.ExpectedCurrencyCode, StringComparison.OrdinalIgnoreCase))
        {
            return new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Failed,
                paymentEntity.Id,
                "payment_attribute_mismatch",
                null,
                null,
                "payment_attribute_mismatch",
                "Provider payment order, amount, or currency does not match the gateway payment.",
                IsSimulated: false,
                ProviderOrderId: paymentEntity.OrderId);
        }

        return MapRazorpayPaymentEntity(paymentEntity);
    }

    public async Task<ProviderOperationResult> CapturePaymentAsync(
        ProviderCapturePaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        var opts = _options.CurrentValue;
        if (!TryValidateOperationalConfig(opts, out var configFailure))
        {
            return ConfigFailureResult(configFailure);
        }

        if (string.IsNullOrWhiteSpace(request.ProviderReference) ||
            !request.ProviderReference.StartsWith("pay_", StringComparison.Ordinal))
        {
            return new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Failed,
                request.ProviderReference,
                "missing_provider_payment_id",
                null,
                null,
                "missing_provider_payment_id",
                "A verified Razorpay payment ID ('pay_...') is required before capture.",
                IsSimulated: false);
        }

        var payload = new
        {
            amount = request.CaptureMinorUnits,
            currency = request.CurrencyCode.ToUpperInvariant()
        };

        // Do not blind-retry capture POST requests.
        var response = await SendAsync(
            HttpMethod.Post,
            $"payments/{Uri.EscapeDataString(request.ProviderReference)}/capture",
            payload,
            opts,
            allowRetry: false,
            cancellationToken);

        if (!response.TransportSucceeded)
        {
            return new ProviderOperationResult(
                ProviderName,
                response.IsTimeout ? ProviderOutcomeKind.Timeout : ProviderOutcomeKind.Unknown,
                request.ProviderReference,
                response.StatusText,
                null,
                null,
                response.ErrorCode,
                response.ErrorDescription,
                IsSimulated: false);
        }

        if (!response.HttpSuccess)
        {
            return MapHttpError(response, request.ProviderReference, "capture_failed");
        }

        var paymentEntity = JsonSerializer.Deserialize<RazorpayPaymentResponse>(response.Body, JsonOptions);
        if (paymentEntity is null)
        {
            return new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Unknown,
                request.ProviderReference,
                "invalid_provider_response",
                null,
                null,
                "invalid_provider_response",
                "Razorpay capture returned an invalid payload.",
                IsSimulated: false);
        }

        return MapRazorpayPaymentEntity(paymentEntity);
    }

    public async Task<ProviderOperationResult> CancelPaymentAsync(
        ProviderCancelPaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        var opts = _options.CurrentValue;
        if (opts.Enabled &&
            TryValidateOperationalConfig(opts, out _) &&
            !string.IsNullOrWhiteSpace(request.ProviderReference))
        {
            // Confirm with Razorpay before cancelling locally so an already-captured/authorized payment isn't silently dropped.
            var statusCheck = await GetPaymentStatusAsync(
                new ProviderStatusRequest(request.PaymentPublicId, request.ProviderReference, request.ProviderIdempotencyKey),
                cancellationToken);

            if (statusCheck.Outcome is ProviderOutcomeKind.Authorized or ProviderOutcomeKind.Captured)
            {
                return new ProviderOperationResult(
                    ProviderName,
                    ProviderOutcomeKind.Failed,
                    statusCheck.ProviderReference,
                    statusCheck.ProviderStatus,
                    null,
                    null,
                    "payment_already_paid",
                    "Cannot cancel because Razorpay reports an authorized or captured payment for this order.",
                    IsSimulated: false,
                    ProviderOrderId: statusCheck.ProviderOrderId);
            }
        }

        return new ProviderOperationResult(
            ProviderName,
            ProviderOutcomeKind.Authorized, // Normalized via ApplyCancelOutcome to Cancelled
            request.ProviderReference,
            "cancelled",
            null,
            null,
            null,
            null,
            IsSimulated: false);
    }

    public async Task<ProviderOperationResult> GetPaymentStatusAsync(
        ProviderStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        var opts = _options.CurrentValue;
        if (!TryValidateOperationalConfig(opts, out var configFailure))
        {
            return ConfigFailureResult(configFailure);
        }

        if (string.IsNullOrWhiteSpace(request.ProviderReference))
        {
            return new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Unknown,
                null,
                "missing_provider_reference",
                null,
                null,
                "missing_provider_reference",
                "No Razorpay order or payment reference exists yet.",
                IsSimulated: false);
        }

        var reference = request.ProviderReference.Trim();

        if (reference.StartsWith("pay_", StringComparison.Ordinal))
        {
            var response = await SendAsync(
                HttpMethod.Get,
                $"payments/{Uri.EscapeDataString(reference)}",
                null,
                opts,
                allowRetry: true,
                cancellationToken);

            if (!response.TransportSucceeded)
            {
                return new ProviderOperationResult(
                    ProviderName,
                    response.IsTimeout ? ProviderOutcomeKind.Timeout : ProviderOutcomeKind.Unknown,
                    reference,
                    response.StatusText,
                    null,
                    null,
                    response.ErrorCode,
                    response.ErrorDescription,
                    IsSimulated: false);
            }

            if (!response.HttpSuccess)
            {
                return MapHttpError(response, reference, "payment_status_lookup_failed", treatTransientAsUnknown: true);
            }

            var entity = JsonSerializer.Deserialize<RazorpayPaymentResponse>(response.Body, JsonOptions);
            return entity is null
                ? new ProviderOperationResult(ProviderName, ProviderOutcomeKind.Unknown, reference, "invalid_response", null, null, "invalid_response", "Invalid payment payload.", false)
                : MapRazorpayPaymentEntity(entity);
        }

        // Order reference (`order_...`): query order payments collection cleanly.
        var orderPaymentsResp = await SendAsync(
            HttpMethod.Get,
            $"orders/{Uri.EscapeDataString(reference)}/payments",
            null,
            opts,
            allowRetry: true,
            cancellationToken);

        if (!orderPaymentsResp.TransportSucceeded)
        {
            return new ProviderOperationResult(
                ProviderName,
                orderPaymentsResp.IsTimeout ? ProviderOutcomeKind.Timeout : ProviderOutcomeKind.Unknown,
                reference,
                orderPaymentsResp.StatusText,
                null,
                null,
                orderPaymentsResp.ErrorCode,
                orderPaymentsResp.ErrorDescription,
                IsSimulated: false,
                ProviderOrderId: reference);
        }

        if (!orderPaymentsResp.HttpSuccess)
        {
            return MapHttpError(orderPaymentsResp, reference, "order_payments_lookup_failed", treatTransientAsUnknown: true);
        }

        var collection = JsonSerializer.Deserialize<RazorpayOrderPaymentsCollection>(orderPaymentsResp.Body, JsonOptions);
        var items = collection?.Items ?? [];
        if (items.Count == 0)
        {
            return new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Pending,
                reference,
                "order_created_awaiting_payment",
                null,
                null,
                null,
                null,
                IsSimulated: false,
                ProviderOrderId: reference);
        }

        var authoritative = items.FirstOrDefault(p => string.Equals(p.Status, "captured", StringComparison.OrdinalIgnoreCase))
            ?? items.FirstOrDefault(p => string.Equals(p.Status, "authorized", StringComparison.OrdinalIgnoreCase))
            ?? items.FirstOrDefault(p => string.Equals(p.Status, "created", StringComparison.OrdinalIgnoreCase))
            ?? items[^1];

        return MapRazorpayPaymentEntity(authoritative);
    }

    public async Task<ProviderRefundResult> CreateRefundAsync(
        ProviderCreateRefundRequest request,
        CancellationToken cancellationToken = default)
    {
        var opts = _options.CurrentValue;
        if (!TryValidateOperationalConfig(opts, out var configFailure))
        {
            return new ProviderRefundResult(
                ProviderName,
                ProviderRefundOutcomeKind.Failed,
                null,
                "configuration_error",
                "provider_configuration_error",
                configFailure,
                IsSimulated: false);
        }

        if (string.IsNullOrWhiteSpace(request.PaymentProviderReference) ||
            !request.PaymentProviderReference.StartsWith("pay_", StringComparison.Ordinal))
        {
            return new ProviderRefundResult(
                ProviderName,
                ProviderRefundOutcomeKind.Failed,
                null,
                "missing_provider_payment_id",
                "missing_provider_payment_id",
                "A captured Razorpay payment ID ('pay_...') is required to issue a refund.",
                IsSimulated: false);
        }

        var notes = BuildNotes(
            request.Metadata,
            ("gateway_refund_id", request.RefundPublicId),
            ("reason", request.Reason));

        var payload = new
        {
            amount = request.AmountMinorUnits,
            speed = "normal",
            receipt = request.RefundPublicId,
            notes
        };

        // Do not blind-retry refund POST mutations; uncertain outcomes require reconciliation.
        var response = await SendAsync(
            HttpMethod.Post,
            $"payments/{Uri.EscapeDataString(request.PaymentProviderReference)}/refund",
            payload,
            opts,
            allowRetry: false,
            cancellationToken);

        if (!response.TransportSucceeded)
        {
            return new ProviderRefundResult(
                ProviderName,
                response.IsTimeout ? ProviderRefundOutcomeKind.Timeout : ProviderRefundOutcomeKind.Unknown,
                null,
                response.StatusText,
                response.ErrorCode,
                response.ErrorDescription,
                IsSimulated: false);
        }

        if (!response.HttpSuccess)
        {
            return new ProviderRefundResult(
                ProviderName,
                response.StatusCode == HttpStatusCode.TooManyRequests || (int?)response.StatusCode >= 500
                    ? ProviderRefundOutcomeKind.Unknown
                    : ProviderRefundOutcomeKind.Failed,
                null,
                response.StatusText,
                response.ErrorCode ?? "refund_failed",
                response.ErrorDescription ?? "Razorpay rejected the refund request.",
                IsSimulated: false);
        }

        var refundEntity = JsonSerializer.Deserialize<RazorpayRefundResponse>(response.Body, JsonOptions);
        if (refundEntity is null || string.IsNullOrWhiteSpace(refundEntity.Id))
        {
            return new ProviderRefundResult(
                ProviderName,
                ProviderRefundOutcomeKind.Unknown,
                null,
                "invalid_provider_response",
                "invalid_provider_response",
                "Razorpay refund response did not contain a refund identifier.",
                IsSimulated: false);
        }

        return MapRazorpayRefundEntity(refundEntity);
    }

    public async Task<ProviderRefundResult> GetRefundStatusAsync(
        ProviderRefundStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        var opts = _options.CurrentValue;
        if (!TryValidateOperationalConfig(opts, out var configFailure))
        {
            return new ProviderRefundResult(
                ProviderName,
                ProviderRefundOutcomeKind.Unknown,
                request.ProviderReference,
                "configuration_error",
                "provider_configuration_error",
                configFailure,
                IsSimulated: false);
        }

        if (string.IsNullOrWhiteSpace(request.ProviderReference))
        {
            return new ProviderRefundResult(
                ProviderName,
                ProviderRefundOutcomeKind.Unknown,
                null,
                "missing_provider_reference",
                "missing_provider_reference",
                "No Razorpay refund identifier is available for reconciliation.",
                IsSimulated: false);
        }

        var response = await SendAsync(
            HttpMethod.Get,
            $"refunds/{Uri.EscapeDataString(request.ProviderReference.Trim())}",
            null,
            opts,
            allowRetry: true,
            cancellationToken);

        if (!response.TransportSucceeded)
        {
            return new ProviderRefundResult(
                ProviderName,
                response.IsTimeout ? ProviderRefundOutcomeKind.Timeout : ProviderRefundOutcomeKind.Unknown,
                request.ProviderReference,
                response.StatusText,
                response.ErrorCode,
                response.ErrorDescription,
                IsSimulated: false);
        }

        if (!response.HttpSuccess)
        {
            return new ProviderRefundResult(
                ProviderName,
                response.StatusCode == HttpStatusCode.TooManyRequests || (int?)response.StatusCode >= 500
                    ? ProviderRefundOutcomeKind.Unknown
                    : ProviderRefundOutcomeKind.Failed,
                request.ProviderReference,
                response.StatusText,
                response.ErrorCode ?? "refund_lookup_failed",
                response.ErrorDescription ?? "Razorpay refund lookup failed.",
                IsSimulated: false);
        }

        var refundEntity = JsonSerializer.Deserialize<RazorpayRefundResponse>(response.Body, JsonOptions);
        return refundEntity is null
            ? new ProviderRefundResult(ProviderName, ProviderRefundOutcomeKind.Unknown, request.ProviderReference, "invalid_response", "invalid_response", "Invalid refund response.", false)
            : MapRazorpayRefundEntity(refundEntity);
    }

    public static bool VerifyCheckoutSignature(
        string orderId,
        string paymentId,
        string signatureHex,
        string keySecret)
    {
        if (string.IsNullOrWhiteSpace(orderId) ||
            string.IsNullOrWhiteSpace(paymentId) ||
            string.IsNullOrWhiteSpace(signatureHex) ||
            string.IsNullOrWhiteSpace(keySecret))
        {
            return false;
        }

        byte[] providedBytes;
        try
        {
            providedBytes = Convert.FromHexString(signatureHex.Trim());
        }
        catch (FormatException)
        {
            return false;
        }

        var payload = Encoding.UTF8.GetBytes($"{orderId}|{paymentId}");
        var secretBytes = Encoding.UTF8.GetBytes(keySecret);
        var expectedBytes = HMACSHA256.HashData(secretBytes, payload);

        return expectedBytes.Length == providedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    private ProviderOperationResult MapRazorpayPaymentEntity(RazorpayPaymentResponse entity)
    {
        var normalizedStatus = entity.Status?.Trim().ToLowerInvariant();
        return normalizedStatus switch
        {
            "captured" => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Captured,
                entity.Id,
                entity.Status,
                null,
                entity.Amount,
                null,
                null,
                IsSimulated: false,
                ProviderOrderId: entity.OrderId),

            "authorized" => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Authorized,
                entity.Id,
                entity.Status,
                null,
                null,
                null,
                null,
                IsSimulated: false,
                ProviderOrderId: entity.OrderId),

            "created" => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Pending,
                entity.Id,
                entity.Status,
                null,
                null,
                null,
                null,
                IsSimulated: false,
                ProviderOrderId: entity.OrderId),

            "failed" => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Failed,
                entity.Id,
                entity.Status,
                null,
                null,
                entity.ErrorCode ?? "payment_failed",
                entity.ErrorDescription ?? "Razorpay marked this payment as failed.",
                IsSimulated: false,
                ProviderOrderId: entity.OrderId),

            _ => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Unknown,
                entity.Id,
                entity.Status ?? "unknown",
                null,
                null,
                "unknown_provider_status",
                $"Unrecognized Razorpay payment status '{entity.Status}'.",
                IsSimulated: false,
                ProviderOrderId: entity.OrderId)
        };
    }

    private ProviderRefundResult MapRazorpayRefundEntity(RazorpayRefundResponse entity)
    {
        var normalized = entity.Status?.Trim().ToLowerInvariant();
        return normalized switch
        {
            // Only mark Succeeded when Razorpay reports processed; pending/created wait for webhook or reconciliation.
            "processed" => new ProviderRefundResult(
                ProviderName,
                ProviderRefundOutcomeKind.Succeeded,
                entity.Id,
                entity.Status,
                null,
                null,
                IsSimulated: false),

            "pending" or "created" => new ProviderRefundResult(
                ProviderName,
                ProviderRefundOutcomeKind.Pending,
                entity.Id,
                entity.Status,
                null,
                null,
                IsSimulated: false),

            "failed" => new ProviderRefundResult(
                ProviderName,
                ProviderRefundOutcomeKind.Failed,
                entity.Id,
                entity.Status,
                "refund_failed",
                "Razorpay marked the refund as failed.",
                IsSimulated: false),

            _ => new ProviderRefundResult(
                ProviderName,
                ProviderRefundOutcomeKind.Unknown,
                entity.Id,
                entity.Status ?? "unknown",
                "unknown_refund_status",
                $"Unrecognized Razorpay refund status '{entity.Status}'.",
                IsSimulated: false)
        };
    }

    private ProviderOperationResult MapHttpError(
        HttpCallResult response,
        string? existingReference,
        string defaultFailureCode,
        bool treatTransientAsUnknown = false)
    {
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Failed,
                existingReference,
                "auth_error",
                null,
                null,
                "provider_auth_error",
                "Provider authentication failed. Verify Razorpay configuration.",
                IsSimulated: false);
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return new ProviderOperationResult(
                ProviderName,
                treatTransientAsUnknown ? ProviderOutcomeKind.Unknown : ProviderOutcomeKind.Failed,
                existingReference,
                "rate_limited",
                null,
                null,
                "provider_rate_limited",
                "Razorpay rate limit exceeded; retry safely.",
                IsSimulated: false);
        }

        if ((int?)response.StatusCode >= 500)
        {
            return new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Unknown,
                existingReference,
                "provider_5xx",
                null,
                null,
                "provider_unavailable",
                response.ErrorDescription ?? "Razorpay temporary server error.",
                IsSimulated: false);
        }

        return new ProviderOperationResult(
            ProviderName,
            ProviderOutcomeKind.Failed,
            existingReference,
            response.StatusText,
            null,
            null,
            response.ErrorCode ?? defaultFailureCode,
            response.ErrorDescription ?? "Razorpay rejected the request.",
            IsSimulated: false);
    }

    private async Task<HttpCallResult> SendAsync(
        HttpMethod method,
        string relativePath,
        object? body,
        RazorpayOptions opts,
        bool allowRetry,
        CancellationToken cancellationToken)
    {
        var maxAttempts = allowRetry ? Math.Clamp(opts.MaxSafeGetRetries, 0, 3) + 1 : 1;
        var baseUri = new Uri(opts.BaseUrl.TrimEnd('/') + "/", UriKind.Absolute);
        var authHeaderValue = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{opts.KeyId}:{opts.KeySecret}"));
        var timeout = TimeSpan.FromSeconds(Math.Clamp(opts.TimeoutSeconds, 1, 120));

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            using var request = new HttpRequestMessage(method, new Uri(baseUri, relativePath));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", authHeaderValue);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            if (body is not null)
            {
                request.Content = new StringContent(
                    JsonSerializer.Serialize(body, JsonOptions),
                    Encoding.UTF8,
                    "application/json");
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);

            try
            {
                var client = _httpClientFactory.CreateClient(HttpClientName);
                using var response = await client.SendAsync(request, timeoutCts.Token);
                var rawBody = await response.Content.ReadAsStringAsync(cancellationToken);

                if (response.IsSuccessStatusCode)
                {
                    return new HttpCallResult(true, true, false, response.StatusCode, "ok", rawBody, null, null);
                }

                var isTransient = response.StatusCode == HttpStatusCode.TooManyRequests ||
                                  (int)response.StatusCode >= 500;

                if (allowRetry && isTransient && attempt < maxAttempts)
                {
                    var delay = ComputeBackoffWithJitter(attempt, response.Headers.RetryAfter?.Delta);
                    await Task.Delay(delay, cancellationToken);
                    continue;
                }

                var (errorCode, errorDesc) = ExtractRazorpayError(rawBody, response.StatusCode);
                return new HttpCallResult(
                    true,
                    false,
                    false,
                    response.StatusCode,
                    $"http_{(int)response.StatusCode}",
                    rawBody,
                    errorCode,
                    errorDesc);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                if (allowRetry && attempt < maxAttempts)
                {
                    await Task.Delay(ComputeBackoffWithJitter(attempt, null), cancellationToken);
                    continue;
                }

                return new HttpCallResult(
                    false,
                    false,
                    true,
                    null,
                    "timeout",
                    string.Empty,
                    "provider_timeout",
                    "Razorpay request timed out.");
            }
            catch (HttpRequestException ex)
            {
                if (allowRetry && attempt < maxAttempts)
                {
                    await Task.Delay(ComputeBackoffWithJitter(attempt, null), cancellationToken);
                    continue;
                }

                _logger.LogWarning(
                    ex,
                    "Razorpay network error on {Method} {Path}.",
                    method.Method,
                    relativePath);

                return new HttpCallResult(
                    false,
                    false,
                    false,
                    null,
                    "network_error",
                    string.Empty,
                    "provider_network_error",
                    "Network error while communicating with Razorpay.");
            }
        }

        return new HttpCallResult(false, false, false, null, "exhausted", string.Empty, "provider_unavailable", "Razorpay retries exhausted.");
    }

    private static TimeSpan ComputeBackoffWithJitter(int attempt, TimeSpan? retryAfter)
    {
        if (retryAfter.HasValue && retryAfter.Value > TimeSpan.Zero && retryAfter.Value <= TimeSpan.FromSeconds(5))
        {
            return retryAfter.Value;
        }

        var baseMs = 150 * Math.Pow(2, attempt - 1);
        var jitterMs = RandomNumberGenerator.GetInt32(0, 75);
        return TimeSpan.FromMilliseconds(Math.Min(2000, baseMs + jitterMs));
    }

    private static (string ErrorCode, string ErrorDescription) ExtractRazorpayError(string rawBody, HttpStatusCode statusCode)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawBody);
            if (doc.RootElement.TryGetProperty("error", out var errorElem) &&
                errorElem.ValueKind == JsonValueKind.Object)
            {
                var code = errorElem.TryGetProperty("code", out var c) ? c.GetString() : null;
                var desc = errorElem.TryGetProperty("description", out var d) ? d.GetString() : null;
                return (
                    string.IsNullOrWhiteSpace(code) ? $"razorpay_http_{(int)statusCode}" : code!,
                    string.IsNullOrWhiteSpace(desc) ? $"Razorpay HTTP {(int)statusCode}." : desc!);
            }
        }
        catch (JsonException)
        {
        }

        return ($"razorpay_http_{(int)statusCode}", $"Razorpay returned HTTP {(int)statusCode}.");
    }

    private static Dictionary<string, string> BuildNotes(
        IReadOnlyDictionary<string, string>? metadata,
        params (string Key, string? Value)[] extras)
    {
        var notes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (metadata is not null)
        {
            foreach (var kv in metadata)
            {
                if (notes.Count >= 15) break;
                if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value is not null)
                {
                    notes[kv.Key] = kv.Value.Length > 256 ? kv.Value[..256] : kv.Value;
                }
            }
        }

        foreach (var (k, v) in extras)
        {
            if (notes.Count >= 15) break;
            if (!string.IsNullOrWhiteSpace(v))
            {
                notes[k] = v.Length > 256 ? v[..256] : v;
            }
        }

        return notes;
    }

    private static bool TryValidateOperationalConfig(RazorpayOptions opts, out string error)
    {
        if (!opts.Enabled)
        {
            error = "Razorpay provider is disabled in configuration.";
            return false;
        }

        var errors = RazorpayConfigValidator.Validate(opts, isDevOrTesting: true);
        if (errors.Count > 0)
        {
            error = errors[0];
            return false;
        }

        error = string.Empty;
        return true;
    }

    private ProviderOperationResult ConfigFailureResult(string failureReason) =>
        new(
            ProviderName,
            ProviderOutcomeKind.Failed,
            null,
            "configuration_error",
            null,
            null,
            "provider_configuration_error",
            failureReason,
            IsSimulated: false);

    private sealed record HttpCallResult(
        bool TransportSucceeded,
        bool HttpSuccess,
        bool IsTimeout,
        HttpStatusCode? StatusCode,
        string StatusText,
        string Body,
        string? ErrorCode,
        string? ErrorDescription);

    private sealed record RazorpayOrderResponse(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("amount")] long Amount,
        [property: JsonPropertyName("currency")] string? Currency);

    private sealed record RazorpayPaymentResponse(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("order_id")] string? OrderId,
        [property: JsonPropertyName("amount")] long Amount,
        [property: JsonPropertyName("currency")] string? Currency,
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("captured")] bool Captured,
        [property: JsonPropertyName("error_code")] string? ErrorCode,
        [property: JsonPropertyName("error_description")] string? ErrorDescription);

    private sealed record RazorpayOrderPaymentsCollection(
        [property: JsonPropertyName("items")] List<RazorpayPaymentResponse>? Items);

    private sealed record RazorpayRefundResponse(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("payment_id")] string? PaymentId,
        [property: JsonPropertyName("amount")] long Amount,
        [property: JsonPropertyName("status")] string? Status);
}
