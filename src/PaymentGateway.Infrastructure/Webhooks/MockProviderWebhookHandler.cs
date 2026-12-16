using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.Infrastructure.Webhooks;

public sealed class MockWebhookOptions
{
    public const string SectionName = "Providers:Mock";

    public string? WebhookSecret { get; set; }

    public int WebhookTimestampToleranceSeconds { get; set; } = 300;
}

/// <summary>
/// Isolated development/testing webhook verifier and mapper for the Mock Payment Provider.
/// Does NOT represent a live PSP's webhook verification algorithm.
/// Header format: X-Mock-Signature: t={unix_seconds},v1={hmac_sha256_hex}
/// </summary>
public sealed class MockProviderWebhookHandler : IProviderWebhookHandler
{
    public const string SignatureHeaderName = "X-Mock-Signature";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IOptionsMonitor<MockWebhookOptions> _options;

    public MockProviderWebhookHandler(IOptionsMonitor<MockWebhookOptions> options)
    {
        _options = options;
    }

    public string ProviderName => "mock";

    public WebhookVerificationResult VerifyAndParse(
        ReadOnlyMemory<byte> rawBody,
        IReadOnlyDictionary<string, string> headers,
        DateTimeOffset utcNow)
    {
        var configuredSecret = _options.CurrentValue.WebhookSecret;
        if (string.IsNullOrWhiteSpace(configuredSecret))
        {
            return WebhookVerificationResult.Fail("Mock webhook secret is not configured.");
        }

        if (!TryGetHeader(headers, SignatureHeaderName, out var rawSignatureHeader) ||
            !TryParseSignatureHeader(rawSignatureHeader, out var timestampUnix, out var providedHex))
        {
            return WebhookVerificationResult.Fail("Missing or malformed webhook signature header.");
        }

        var toleranceSeconds = Math.Clamp(_options.CurrentValue.WebhookTimestampToleranceSeconds, 30, 3600);
        var nowUnix = utcNow.ToUnixTimeSeconds();
        if (Math.Abs(nowUnix - timestampUnix) > toleranceSeconds)
        {
            return WebhookVerificationResult.Fail("Webhook timestamp is outside the allowed replay tolerance window.");
        }

        var expectedHex = ComputeSignatureHex(configuredSecret, timestampUnix, rawBody.Span);
        byte[] expectedBytes;
        byte[] providedBytes;
        try
        {
            expectedBytes = Convert.FromHexString(expectedHex);
            providedBytes = Convert.FromHexString(providedHex);
        }
        catch (FormatException)
        {
            return WebhookVerificationResult.Fail("Invalid webhook signature encoding.");
        }

        if (expectedBytes.Length != providedBytes.Length ||
            !CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes))
        {
            return WebhookVerificationResult.Fail("Webhook signature verification failed.");
        }

        MockWebhookPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<MockWebhookPayload>(rawBody.Span, JsonOptions);
        }
        catch (JsonException)
        {
            return WebhookVerificationResult.Fail("Invalid JSON webhook payload.");
        }

        if (payload is null ||
            string.IsNullOrWhiteSpace(payload.EventId) ||
            string.IsNullOrWhiteSpace(payload.EventType))
        {
            return WebhookVerificationResult.Fail("Webhook payload is missing required eventId or eventType.");
        }

        var normalizedType = MapEventType(payload.EventType);
        return WebhookVerificationResult.Success(new NormalizedProviderEvent(
            ProviderName,
            payload.EventId.Trim(),
            payload.EventType.Trim(),
            normalizedType,
            string.IsNullOrWhiteSpace(payload.ProviderReference) ? null : payload.ProviderReference.Trim(),
            string.IsNullOrWhiteSpace(payload.PaymentProviderReference) ? null : payload.PaymentProviderReference.Trim(),
            payload.CapturedMinorUnits,
            string.IsNullOrWhiteSpace(payload.FailureCode) ? null : payload.FailureCode.Trim(),
            string.IsNullOrWhiteSpace(payload.FailureReason) ? null : payload.FailureReason.Trim(),
            payload.OccurredAtUtc ?? utcNow,
            IsSimulated: true));
    }

    public static string ComputeSignatureHex(string secret, long timestampUnix, ReadOnlySpan<byte> rawBody)
    {
        var prefix = Encoding.UTF8.GetBytes($"{timestampUnix}.");
        var signedData = new byte[prefix.Length + rawBody.Length];
        prefix.CopyTo(signedData, 0);
        rawBody.CopyTo(signedData.AsSpan(prefix.Length));

        var keyBytes = Encoding.UTF8.GetBytes(secret);
        var digest = HMACSHA256.HashData(keyBytes, signedData);
        return Convert.ToHexStringLower(digest);
    }

    private static bool TryGetHeader(
        IReadOnlyDictionary<string, string> headers,
        string name,
        out string value)
    {
        foreach (var kvp in headers)
        {
            if (string.Equals(kvp.Key, name, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(kvp.Value))
            {
                value = kvp.Value;
                return true;
            }
        }

        value = string.Empty;
        return false;
    }

    private static bool TryParseSignatureHeader(string header, out long timestampUnix, out string signatureHex)
    {
        timestampUnix = 0;
        signatureHex = string.Empty;

        var parts = header.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            if (part.StartsWith("t=", StringComparison.OrdinalIgnoreCase))
            {
                if (!long.TryParse(part[2..], out timestampUnix))
                {
                    return false;
                }
            }
            else if (part.StartsWith("v1=", StringComparison.OrdinalIgnoreCase))
            {
                signatureHex = part[3..].Trim();
            }
        }

        return timestampUnix > 0 && !string.IsNullOrWhiteSpace(signatureHex);
    }

    private static NormalizedWebhookEventType MapEventType(string rawEventType) =>
        rawEventType.Trim().ToLowerInvariant() switch
        {
            "payment.authorized" or "payment_authorized" => NormalizedWebhookEventType.PaymentAuthorized,
            "payment.captured" or "payment_captured" => NormalizedWebhookEventType.PaymentCaptured,
            "payment.failed" or "payment_failed" => NormalizedWebhookEventType.PaymentFailed,
            "payment.cancelled" or "payment.canceled" or "payment_cancelled" => NormalizedWebhookEventType.PaymentCancelled,
            "refund.succeeded" or "refund_succeeded" => NormalizedWebhookEventType.RefundSucceeded,
            "refund.failed" or "refund_failed" => NormalizedWebhookEventType.RefundFailed,
            _ => NormalizedWebhookEventType.Unknown
        };

    private sealed record MockWebhookPayload(
        string? EventId,
        string? EventType,
        string? ProviderReference,
        string? PaymentProviderReference,
        long? CapturedMinorUnits,
        string? FailureCode,
        string? FailureReason,
        DateTimeOffset? OccurredAtUtc);
}
