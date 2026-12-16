using System.Security.Cryptography;
using System.Text;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.Infrastructure.Security;

/// <summary>
/// Generates high-entropy CSPRNG opaque tokens and deterministic SHA-256 hex hashes for at-rest storage.
/// Raw refresh and password-reset tokens are never stored in SQL Server.
/// </summary>
public sealed class OpaqueTokenService : IOpaqueTokenService
{
    public string GenerateToken(int byteLength = 32)
    {
        var bytes = RandomNumberGenerator.GetBytes(Math.Clamp(byteLength, 32, 64));
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public string HashToken(string rawToken)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            throw new ArgumentException("Token cannot be empty.", nameof(rawToken));
        }

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken.Trim()));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
