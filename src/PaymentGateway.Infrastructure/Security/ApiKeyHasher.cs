using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.Infrastructure.Security;

public sealed class MerchantCredentialSecurityOptions
{
    public const string SectionName = "Security";

    public string? MerchantCredentialPepper { get; init; }
}

/// <summary>
/// Versioned PBKDF2-HMAC-SHA512 secret hasher with constant-time verification and optional server pepper.
/// Stored format: v1$pbkdf2-sha512$100000${base64_salt}${base64_hash}
/// </summary>
public sealed class ApiKeyHasher : IApiKeyHasher
{
    private const string CurrentVersion = "v1";
    private const string AlgorithmId = "pbkdf2-sha512";
    private const int DefaultIterations = 100_000;
    private const int SaltSizeBytes = 16;
    private const int KeySizeBytes = 32;

    private readonly byte[]? _pepperBytes;

    public ApiKeyHasher(IOptions<MerchantCredentialSecurityOptions> options)
    {
        var pepper = options.Value.MerchantCredentialPepper;
        _pepperBytes = string.IsNullOrWhiteSpace(pepper) ? null : Encoding.UTF8.GetBytes(pepper);
    }

    public string HashSecret(string secret)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            throw new ArgumentException("Secret cannot be empty.", nameof(secret));
        }

        var salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
        var inputBytes = PrepareInputBytes(secret);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            inputBytes,
            salt,
            DefaultIterations,
            HashAlgorithmName.SHA512,
            KeySizeBytes);

        return $"{CurrentVersion}${AlgorithmId}${DefaultIterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public bool VerifySecret(string secret, string storedHash)
    {
        if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(storedHash))
        {
            return false;
        }

        var parts = storedHash.Split('$');
        if (parts.Length != 5)
        {
            return false;
        }

        if (!string.Equals(parts[0], CurrentVersion, StringComparison.Ordinal) ||
            !string.Equals(parts[1], AlgorithmId, StringComparison.Ordinal))
        {
            return false;
        }

        if (!int.TryParse(parts[2], out var iterations) || iterations < 10_000)
        {
            return false;
        }

        byte[] salt;
        byte[] expectedHash;
        try
        {
            salt = Convert.FromBase64String(parts[3]);
            expectedHash = Convert.FromBase64String(parts[4]);
        }
        catch (FormatException)
        {
            return false;
        }

        var inputBytes = PrepareInputBytes(secret);
        var actualHash = Rfc2898DeriveBytes.Pbkdf2(
            inputBytes,
            salt,
            iterations,
            HashAlgorithmName.SHA512,
            expectedHash.Length);

        return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
    }

    private byte[] PrepareInputBytes(string secret)
    {
        var secretBytes = Encoding.UTF8.GetBytes(secret);
        if (_pepperBytes is null || _pepperBytes.Length == 0)
        {
            return secretBytes;
        }

        return HMACSHA256.HashData(_pepperBytes, secretBytes);
    }
}
