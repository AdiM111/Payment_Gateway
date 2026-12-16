using System.Security.Cryptography;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.Infrastructure.Security;

/// <summary>
/// Generates cryptographically random merchant API keys with a non-secret lookup prefix.
/// Format: pg_{live|test}_{12-char-prefix}.{43-char-secret}
/// </summary>
public sealed class ApiKeyGenerator : IApiKeyGenerator
{
    private const string PrefixAlphabet = "0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const int PrefixRandomLength = 12;

    public GeneratedApiKey Generate(bool isLive = false)
    {
        var envSegment = isLive ? "live" : "test";
        var prefixRandom = GenerateAlphanumeric(PrefixRandomLength);
        var keyPrefix = $"pg_{envSegment}_{prefixRandom}";

        var secretBytes = RandomNumberGenerator.GetBytes(32);
        var secretPart = ToBase64Url(secretBytes);
        var plaintextKey = $"{keyPrefix}.{secretPart}";

        return new GeneratedApiKey(plaintextKey, keyPrefix, secretPart);
    }

    public bool TryParse(string? rawApiKey, out string keyPrefix, out string secretPart)
    {
        keyPrefix = string.Empty;
        secretPart = string.Empty;

        if (string.IsNullOrWhiteSpace(rawApiKey))
        {
            return false;
        }

        var trimmed = rawApiKey.Trim();
        var dotIndex = trimmed.IndexOf('.');
        if (dotIndex <= 0 || dotIndex != trimmed.LastIndexOf('.'))
        {
            return false;
        }

        var candidatePrefix = trimmed[..dotIndex];
        var candidateSecret = trimmed[(dotIndex + 1)..];

        if ((!candidatePrefix.StartsWith("pg_live_", StringComparison.Ordinal) &&
             !candidatePrefix.StartsWith("pg_test_", StringComparison.Ordinal)) ||
            candidatePrefix.Length != 20)
        {
            return false;
        }

        if (candidateSecret.Length < 24 || candidateSecret.Length > 128)
        {
            return false;
        }

        keyPrefix = candidatePrefix;
        secretPart = candidateSecret;
        return true;
    }

    private static string GenerateAlphanumeric(int length)
    {
        Span<byte> randomBytes = stackalloc byte[length];
        RandomNumberGenerator.Fill(randomBytes);

        var chars = new char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = PrefixAlphabet[randomBytes[i] % PrefixAlphabet.Length];
        }

        return new string(chars);
    }

    private static string ToBase64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
}
