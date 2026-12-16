using System.Security.Cryptography;
using System.Text;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.Infrastructure.Webhooks;

/// <summary>
/// Signs exact outbound webhook payload bytes using HMAC-SHA256 with event ID and timestamp binding.
/// Header format: X-Webhook-Signature: t={unixSeconds},v1={hexSig}[,v1={previousHexSig}]
/// </summary>
public sealed class WebhookSigner : IWebhookSigner
{
    public const string IdHeader = "X-Webhook-Id";
    public const string TimestampHeader = "X-Webhook-Timestamp";
    public const string SignatureHeader = "X-Webhook-Signature";

    public WebhookSignatureHeaders Sign(
        string eventId,
        long timestampUnix,
        ReadOnlySpan<byte> bodyBytes,
        IReadOnlyCollection<string> activeSecrets)
    {
        if (string.IsNullOrWhiteSpace(eventId))
        {
            throw new ArgumentException("EventId is required.", nameof(eventId));
        }

        if (activeSecrets is null || activeSecrets.Count == 0)
        {
            throw new InvalidOperationException("At least one active signing secret is required.");
        }

        var prefix = Encoding.UTF8.GetBytes($"{eventId}.{timestampUnix}.");
        var message = new byte[prefix.Length + bodyBytes.Length];
        prefix.CopyTo(message, 0);
        bodyBytes.CopyTo(message.AsSpan(prefix.Length));

        var signatures = new List<string>(activeSecrets.Count);
        foreach (var secret in activeSecrets)
        {
            var keyBytes = Encoding.UTF8.GetBytes(secret);
            var digest = HMACSHA256.HashData(keyBytes, message);
            signatures.Add($"v1={Convert.ToHexStringLower(digest)}");
        }

        var headerValue = $"t={timestampUnix},{string.Join(',', signatures)}";
        return new WebhookSignatureHeaders(eventId, timestampUnix, headerValue);
    }

    public static bool VerifySignature(
        string eventId,
        long timestampUnix,
        ReadOnlySpan<byte> bodyBytes,
        string signatureHeader,
        string secret)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader) || string.IsNullOrWhiteSpace(secret))
        {
            return false;
        }

        var prefix = Encoding.UTF8.GetBytes($"{eventId}.{timestampUnix}.");
        var message = new byte[prefix.Length + bodyBytes.Length];
        prefix.CopyTo(message, 0);
        bodyBytes.CopyTo(message.AsSpan(prefix.Length));

        var expectedDigest = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), message);

        var parts = signatureHeader.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            if (!part.StartsWith("v1=", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                var candidateBytes = Convert.FromHexString(part[3..].Trim());
                if (candidateBytes.Length == expectedDigest.Length &&
                    CryptographicOperations.FixedTimeEquals(candidateBytes, expectedDigest))
                {
                    return true;
                }
            }
            catch (FormatException)
            {
                // Ignore malformed v1 segment and check remaining segments.
            }
        }

        return false;
    }
}
