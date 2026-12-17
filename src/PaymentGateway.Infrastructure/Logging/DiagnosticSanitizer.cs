using System.Text.Json;
using System.Text.RegularExpressions;

namespace PaymentGateway.Infrastructure.Logging;

/// <summary>
/// Sanitizes audit metadata, outbox errors/payloads, and worker diagnostics before returning them to Admin APIs.
/// Never leaks credentials, signing secrets, raw tokens, connection strings, card numbers, or stack traces.
/// </summary>
public static partial class DiagnosticSanitizer
{
    private const string Redacted = "[REDACTED]";

    private static readonly HashSet<string> AllowedPayloadKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "paymentPublicId",
        "refundPublicId",
        "merchantPublicId",
        "merchantReference",
        "status",
        "amountMinorUnits",
        "capturedMinorUnits",
        "refundedMinorUnits",
        "currency",
        "provider",
        "providerReference",
        "providerStatus",
        "source",
        "isSimulated",
        "occurredAtUtc",
        "eventType",
        "eventId",
        "failureCode"
    };

    public static string? SanitizeText(string? value, int maxLength = 500)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        // Strip stack trace lines if an exception ToString leaked into an error column.
        var firstLine = value
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.Trim() ?? string.Empty;

        if (firstLine.Length == 0)
        {
            return null;
        }

        var sanitized = ApiKeySecretRegex().Replace(firstLine, "$1.[REDACTED]");
        sanitized = RazorpayKeyRegex().Replace(sanitized, "$1[REDACTED]");
        sanitized = SendGridKeyRegex().Replace(sanitized, "SG.[REDACTED]");
        sanitized = WebhookSecretRegex().Replace(sanitized, "whsec_[REDACTED]");
        sanitized = JwtTokenRegex().Replace(sanitized, "[REDACTED_JWT]");
        sanitized = OtpAuthUriRegex().Replace(sanitized, "otpauth://[REDACTED]");
        sanitized = BearerTokenRegex().Replace(sanitized, "Bearer [REDACTED]");
        sanitized = ConnectionStringPwdRegex().Replace(sanitized, "$1=[REDACTED]");
        sanitized = UriCredentialRegex().Replace(sanitized, "$1[REDACTED]@");
        sanitized = KeyValueSecretRegex().Replace(sanitized, "$1=[REDACTED]");
        sanitized = CardDigitsRegex().Replace(sanitized, "[REDACTED_PAN]");

        sanitized = sanitized.Trim();
        return sanitized.Length > maxLength ? sanitized[..maxLength] : sanitized;
    }

    public static string? SanitizeException(Exception? ex, int maxLength = 500)
    {
        if (ex is null)
        {
            return null;
        }

        var safeType = ex.GetType().Name;
        var message = SanitizeText(ex.Message, Math.Max(64, maxLength - safeType.Length - 4));
        return string.IsNullOrWhiteSpace(message) ? safeType : $"{safeType}: {message}";
    }

    public static string? SanitizeOutboxPayload(string? rawPayload)
    {
        if (string.IsNullOrWhiteSpace(rawPayload))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(rawPayload);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return "{\"summary\":\"Non-object payload redacted\"}";
            }

            var safeObject = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (SensitiveDataDestructuringPolicy.IsSensitiveKey(prop.Name))
                {
                    safeObject[prop.Name] = Redacted;
                }
                else if (AllowedPayloadKeys.Contains(prop.Name))
                {
                    safeObject[prop.Name] = prop.Value.ValueKind switch
                    {
                        JsonValueKind.String => SanitizeText(prop.Value.GetString(), 200),
                        JsonValueKind.Number => prop.Value.TryGetInt64(out var l) ? l : prop.Value.GetDecimal(),
                        JsonValueKind.True => true,
                        JsonValueKind.False => false,
                        JsonValueKind.Null => null,
                        _ => "[COMPLEX]"
                    };
                }
            }

            if (safeObject.Count == 0)
            {
                return "{\"summary\":\"No displayable non-sensitive fields\"}";
            }

            return JsonSerializer.Serialize(safeObject);
        }
        catch (JsonException)
        {
            return "{\"summary\":\"Unparseable payload redacted\"}";
        }
    }

    public static string SanitizeQueryString(string? queryString)
    {
        if (string.IsNullOrWhiteSpace(queryString))
        {
            return string.Empty;
        }

        var trimmed = queryString.TrimStart('?');
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        var parts = trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            var eq = parts[i].IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
            {
                continue;
            }

            var key = Uri.UnescapeDataString(parts[i][..eq]);
            if (SensitiveDataDestructuringPolicy.IsSensitiveKey(key) ||
                key.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
                key.Contains("token", StringComparison.OrdinalIgnoreCase) ||
                key.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                key.Contains("key", StringComparison.OrdinalIgnoreCase))
            {
                parts[i] = $"{parts[i][..eq]}=[REDACTED]";
            }
        }

        return "?" + string.Join('&', parts);
    }

    [GeneratedRegex(@"\b(pg_(?:live|test)_[A-Za-z0-9]+)\.[A-Za-z0-9_\-]{8,}", RegexOptions.CultureInvariant)]
    private static partial Regex ApiKeySecretRegex();

    [GeneratedRegex(@"\b(rzp_(?:live|test)_)[A-Za-z0-9]{6,}", RegexOptions.CultureInvariant)]
    private static partial Regex RazorpayKeyRegex();

    [GeneratedRegex(@"\bSG\.[A-Za-z0-9_\-.]{10,}", RegexOptions.CultureInvariant)]
    private static partial Regex SendGridKeyRegex();

    [GeneratedRegex(@"\bwhsec_[A-Za-z0-9_\-]{6,}", RegexOptions.CultureInvariant)]
    private static partial Regex WebhookSecretRegex();

    [GeneratedRegex(@"(?i)\b(password|pwd|secret|token|apikey|api_key|keyhash|signingsecret|authorization|connectionstring|totp|recoverycode|mfaencryptionkey)\s*[:=]\s*([^;\s,]+)", RegexOptions.CultureInvariant)]
    private static partial Regex KeyValueSecretRegex();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{6,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex JwtTokenRegex();

    [GeneratedRegex(@"(?i)otpauth://[^\s""']+", RegexOptions.CultureInvariant)]
    private static partial Regex OtpAuthUriRegex();

    [GeneratedRegex(@"(?i)\b(Password|Pwd)\s*=\s*[^;\s""']+", RegexOptions.CultureInvariant)]
    private static partial Regex ConnectionStringPwdRegex();

    [GeneratedRegex(@"(https?://)[^:@\s/]+:[^@\s/]+@", RegexOptions.CultureInvariant)]
    private static partial Regex UriCredentialRegex();

    [GeneratedRegex(@"(?i)\bBearer\s+[A-Za-z0-9._\-+/=]{8,}", RegexOptions.CultureInvariant)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"\b(?:\d[ -]*?){13,19}\b", RegexOptions.CultureInvariant)]
    private static partial Regex CardDigitsRegex();
}
