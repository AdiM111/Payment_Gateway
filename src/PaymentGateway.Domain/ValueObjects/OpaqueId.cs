using System.Security.Cryptography;

namespace PaymentGateway.Domain.ValueObjects;

/// <summary>
/// Generates opaque, non-sequential public identifiers with entity-type prefixes.
/// </summary>
public static class OpaqueId
{
    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    public static string Generate(string prefix, int randomLength = 22)
    {
        if (string.IsNullOrWhiteSpace(prefix))
        {
            throw new ArgumentException("Prefix cannot be null or whitespace.", nameof(prefix));
        }

        if (randomLength < 12 || randomLength > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(randomLength), "Random length must be between 12 and 64.");
        }

        var normalizedPrefix = prefix.Trim().ToLowerInvariant();
        var buffer = new char[randomLength];
        Span<byte> randomBytes = stackalloc byte[randomLength];
        RandomNumberGenerator.Fill(randomBytes);

        for (var i = 0; i < randomLength; i++)
        {
            buffer[i] = Alphabet[randomBytes[i] % Alphabet.Length];
        }

        return $"{normalizedPrefix}_{new string(buffer)}";
    }
}
