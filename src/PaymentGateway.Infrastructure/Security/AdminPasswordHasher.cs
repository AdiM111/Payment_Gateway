using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.Infrastructure.Security;

/// <summary>
/// Versioned salted PBKDF2-HMAC-SHA512 password hasher with cryptographically random unique per-user salts,
/// constant-time verification, and automatic rehash flagging when iteration targets increase.
/// Format: v1$pbkdf2-sha512${iterations}${base64_hash} + separate Base64 Salt column.
/// </summary>
public sealed class AdminPasswordHasher : IPasswordHasher
{
    private const string CurrentVersion = "v1";
    private const string AlgorithmId = "pbkdf2-sha512";
    private const int MinimumIterations = 100_000;
    private const int SaltSizeBytes = 32;
    private const int KeySizeBytes = 32;

    private static readonly byte[] DummySalt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
    private static readonly byte[] DummyHash = new byte[KeySizeBytes];

    private readonly IOptionsMonitor<PasswordHashingOptions> _options;

    public AdminPasswordHasher(IOptionsMonitor<PasswordHashingOptions> options)
    {
        _options = options;
    }

    public (string Hash, string Salt) HashPassword(string plaintextPassword)
    {
        if (string.IsNullOrEmpty(plaintextPassword))
        {
            throw new ArgumentException("Password cannot be empty.", nameof(plaintextPassword));
        }

        var targetIterations = Math.Max(MinimumIterations, _options.CurrentValue.Iterations);
        var saltBytes = RandomNumberGenerator.GetBytes(SaltSizeBytes);
        var hashBytes = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(plaintextPassword),
            saltBytes,
            targetIterations,
            HashAlgorithmName.SHA512,
            KeySizeBytes);

        var formattedHash = $"{CurrentVersion}${AlgorithmId}${targetIterations}${Convert.ToBase64String(hashBytes)}";
        return (formattedHash, Convert.ToBase64String(saltBytes));
    }

    public (bool Verified, bool RehashNeeded) VerifyPassword(
        string plaintextPassword,
        string storedHash,
        string storedSalt)
    {
        if (string.IsNullOrEmpty(plaintextPassword) ||
            string.IsNullOrWhiteSpace(storedHash) ||
            string.IsNullOrWhiteSpace(storedSalt))
        {
            return (false, false);
        }

        var parts = storedHash.Split('$');
        if (parts.Length != 4)
        {
            return (false, false);
        }

        if (!string.Equals(parts[0], CurrentVersion, StringComparison.Ordinal) ||
            !string.Equals(parts[1], AlgorithmId, StringComparison.Ordinal))
        {
            return (false, false);
        }

        if (!int.TryParse(parts[2], out var iterations) || iterations < MinimumIterations)
        {
            return (false, false);
        }

        byte[] saltBytes;
        byte[] expectedHashBytes;
        try
        {
            saltBytes = Convert.FromBase64String(storedSalt);
            expectedHashBytes = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return (false, false);
        }

        var actualHashBytes = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(plaintextPassword),
            saltBytes,
            iterations,
            HashAlgorithmName.SHA512,
            expectedHashBytes.Length);

        var matched = CryptographicOperations.FixedTimeEquals(actualHashBytes, expectedHashBytes);
        var targetIterations = Math.Max(MinimumIterations, _options.CurrentValue.Iterations);
        var rehashNeeded = matched && iterations < targetIterations;

        return (matched, rehashNeeded);
    }

    public void VerifyDummy(string plaintextPassword)
    {
        var iterations = Math.Max(MinimumIterations, _options.CurrentValue.Iterations);
        var computed = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(string.IsNullOrEmpty(plaintextPassword) ? "dummy" : plaintextPassword),
            DummySalt,
            iterations,
            HashAlgorithmName.SHA512,
            KeySizeBytes);
        CryptographicOperations.FixedTimeEquals(computed, DummyHash);
    }
}
