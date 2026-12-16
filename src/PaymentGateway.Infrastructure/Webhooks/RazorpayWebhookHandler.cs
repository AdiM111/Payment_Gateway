using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Infrastructure.Providers;

namespace PaymentGateway.Infrastructure.Webhooks;

/// <summary>
/// Verifies Razorpay X-Razorpay-Signature headers against exact raw UTF-8 request body bytes
/// using HMAC-SHA256 + constant-time comparison and normalizes official Razorpay webhook events.
/// </summary>
public sealed class RazorpayWebhookHandler : IProviderWebhookHandler
{
    public const string SignatureHeaderName = "X-Razorpay-Signature";
    public const string EventIdHeaderName = "X-Razorpay-Event-Id";

    private readonly IOptionsMonitor<RazorpayOptions> _options;

    public RazorpayWebhookHandler(IOptionsMonitor<RazorpayOptions> options)
    {
        _options = options;
    }

    public string ProviderName => "razorpay";

    public WebhookVerificationResult VerifyAndParse(
        ReadOnlyMemory<byte> rawBody,
        IReadOnlyDictionary<string, string> headers,
        DateTimeOffset utcNow)
    {
        var opts = _options.CurrentValue;
        if (!opts.Enabled)
        {
            return WebhookVerificationResult.Fail("Razorpay webhook handler is disabled.");
        }

        if (string.IsNullOrWhiteSpace(opts.WebhookSecret))
        {
            return WebhookVerificationResult.Fail("Razorpay webhook secret is not configured.");
        }

        if (!TryGetHeader(headers, SignatureHeaderName, out var signatureHex) ||
            string.IsNullOrWhiteSpace(signatureHex))
        {
            return WebhookVerificationResult.Fail("Missing X-Razorpay-Signature header.");
        }

        byte[] providedSigBytes;
        try
        {
            providedSigBytes = Convert.FromHexString(signatureHex.Trim());
        }
        catch (FormatException)
        {
            return WebhookVerificationResult.Fail("Invalid Razorpay webhook signature format.");
        }

        var expectedSigBytes = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(opts.WebhookSecret),
            rawBody.Span);

        if (expectedSigBytes.Length != providedSigBytes.Length ||
            !CryptographicOperations.FixedTimeEquals(expectedSigBytes, providedSigBytes))
        {
            return WebhookVerificationResult.Fail("Invalid Razorpay webhook signature.");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(rawBody);
        }
        catch (JsonException)
        {
            return WebhookVerificationResult.Fail("Malformed JSON webhook payload.");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return WebhookVerificationResult.Fail("Webhook payload must be a JSON object.");
            }

            var rawEventType = GetString(root, "event");
            if (string.IsNullOrWhiteSpace(rawEventType))
            {
                return WebhookVerificationResult.Fail("Razorpay webhook 'event' property is required.");
            }

            var eventId = TryGetHeader(headers, EventIdHeaderName, out var headerEventId) &&
                          !string.IsNullOrWhiteSpace(headerEventId)
                ? headerEventId.Trim()
                : $"evt_rzp_{Convert.ToHexString(SHA256.HashData(rawBody.Span))[..24].ToLowerInvariant()}";

            var occurredAt = TryGetInt64(root, "created_at", out var unixTs)
                ? DateTimeOffset.FromUnixTimeSeconds(unixTs)
                : utcNow;

            var normalizedType = MapEventType(rawEventType);
            string? providerRef = null;
            string? paymentProviderRef = null;
            string? orderId = null;
            long? capturedAmount = null;
            string? failureCode = null;
            string? failureReason = null;

            if (root.TryGetProperty("payload", out var payloadObj) && payloadObj.ValueKind == JsonValueKind.Object)
            {
                if (TryGetEntity(payloadObj, "payment", out var paymentEntity))
                {
                    paymentProviderRef = GetString(paymentEntity, "id");
                    orderId = GetString(paymentEntity, "order_id");
                    failureCode = GetString(paymentEntity, "error_code");
                    failureReason = GetString(paymentEntity, "error_description");
                    if (TryGetInt64(paymentEntity, "amount", out var amt))
                    {
                        capturedAmount = amt;
                    }
                }

                if (string.IsNullOrWhiteSpace(orderId) && TryGetEntity(payloadObj, "order", out var orderEntity))
                {
                    orderId = GetString(orderEntity, "id");
                }

                if (TryGetEntity(payloadObj, "refund", out var refundEntity))
                {
                    providerRef = GetString(refundEntity, "id");
                    paymentProviderRef ??= GetString(refundEntity, "payment_id");
                }
                else
                {
                    providerRef = paymentProviderRef ?? orderId;
                }
            }

            return WebhookVerificationResult.Success(new NormalizedProviderEvent(
                Provider: ProviderName,
                ProviderEventId: eventId,
                RawEventType: rawEventType.Trim(),
                NormalizedType: normalizedType,
                ProviderReference: providerRef,
                PaymentProviderReference: paymentProviderRef,
                CapturedMinorUnits: capturedAmount,
                FailureCode: failureCode,
                FailureReason: failureReason,
                OccurredAtUtc: occurredAt,
                IsSimulated: false,
                ProviderOrderId: orderId));
        }
    }

    public static string ComputeSignatureHex(string webhookSecret, ReadOnlySpan<byte> rawBody)
    {
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(webhookSecret), rawBody);
        return Convert.ToHexString(mac).ToLowerInvariant();
    }

    private static NormalizedWebhookEventType MapEventType(string rawEventType) =>
        rawEventType.Trim().ToLowerInvariant() switch
        {
            "payment.authorized" => NormalizedWebhookEventType.PaymentAuthorized,
            "payment.captured" or "order.paid" => NormalizedWebhookEventType.PaymentCaptured,
            "payment.failed" => NormalizedWebhookEventType.PaymentFailed,
            "refund.created" => NormalizedWebhookEventType.RefundProcessing,
            "refund.processed" => NormalizedWebhookEventType.RefundSucceeded,
            "refund.failed" => NormalizedWebhookEventType.RefundFailed,
            _ => NormalizedWebhookEventType.Unknown
        };

    private static bool TryGetEntity(JsonElement payloadObj, string name, out JsonElement entityObj)
    {
        entityObj = default;
        return payloadObj.TryGetProperty(name, out var wrapper) &&
               wrapper.ValueKind == JsonValueKind.Object &&
               wrapper.TryGetProperty("entity", out entityObj) &&
               entityObj.ValueKind == JsonValueKind.Object;
    }

    private static bool TryGetHeader(IReadOnlyDictionary<string, string> headers, string name, out string value)
    {
        if (headers.TryGetValue(name, out var direct))
        {
            value = direct;
            return true;
        }

        foreach (var kv in headers)
        {
            if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = kv.Value;
                return true;
            }
        }

        value = string.Empty;
        return false;
    }

    private static string? GetString(JsonElement element, string prop) =>
        element.TryGetProperty(prop, out var val) && val.ValueKind == JsonValueKind.String
            ? val.GetString()
            : null;

    private static bool TryGetInt64(JsonElement element, string prop, out long value)
    {
        value = 0;
        return element.TryGetProperty(prop, out var val) &&
               val.ValueKind == JsonValueKind.Number &&
               val.TryGetInt64(out value);
    }
}
