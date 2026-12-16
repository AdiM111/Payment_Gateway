using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace PaymentGateway.Infrastructure.Security;

/// <summary>
/// RFC 6238 / RFC 4226 / RFC 4648 standards-compliant TOTP verification and provisioning URI helper.
/// Uses CSPRNG secrets, HMAC-SHA1 30-second steps, and constant-time comparison.
/// </summary>
public static class Rfc6238TotpService
{
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private const int TimeStepSeconds = 30;
    private const int Digits = 6;

    public static string GenerateBase32Secret(int byteLength = 20)
    {
        var bytes = RandomNumberGenerator.GetBytes(Math.Max(20, byteLength));
        return ToBase32(bytes);
    }

    public static string BuildProvisioningUri(string issuer, string accountEmail, string base32Secret)
    {
        var cleanIssuer = string.IsNullOrWhiteSpace(issuer) ? "PaymentGateway" : issuer.Trim();
        var cleanEmail = accountEmail.Trim();
        var encodedLabel = Uri.EscapeDataString($"{cleanIssuer}:{cleanEmail}");
        var encodedIssuer = Uri.EscapeDataString(cleanIssuer);
        return $"otpauth://totp/{encodedLabel}?secret={Uri.EscapeDataString(base32Secret)}&issuer={encodedIssuer}&algorithm=SHA1&digits=6&period=30";
    }

    public static string ComputeTotpForTime(string base32Secret, DateTimeOffset utcNow)
    {
        var step = utcNow.ToUnixTimeSeconds() / TimeStepSeconds;
        var secretBytes = FromBase32(base32Secret);
        return ComputeCodeForStep(secretBytes, step);
    }

    public static bool VerifyTotp(
        string base32Secret,
        string? code,
        DateTimeOffset utcNow,
        int allowedDriftSteps,
        out long matchedTimeStep)
    {
        matchedTimeStep = 0;

        if (string.IsNullOrWhiteSpace(base32Secret) || string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        var normalizedCode = code.Trim().Replace(" ", string.Empty, StringComparison.Ordinal);
        if (normalizedCode.Length != Digits || !normalizedCode.All(char.IsDigit))
        {
            return false;
        }

        byte[] secretBytes;
        try
        {
            secretBytes = FromBase32(base32Secret);
        }
        catch (FormatException)
        {
            return false;
        }

        var currentStep = utcNow.ToUnixTimeSeconds() / TimeStepSeconds;
        var drift = Math.Clamp(allowedDriftSteps, 0, 2);
        var incomingBytes = Encoding.ASCII.GetBytes(normalizedCode);

        for (var offset = -drift; offset <= drift; offset++)
        {
            var candidateStep = currentStep + offset;
            var expectedCode = ComputeCodeForStep(secretBytes, candidateStep);
            var expectedBytes = Encoding.ASCII.GetBytes(expectedCode);

            if (CryptographicOperations.FixedTimeEquals(incomingBytes, expectedBytes))
            {
                matchedTimeStep = candidateStep;
                return true;
            }
        }

        return false;
    }

    public static string GenerateRecoveryCode()
    {
        const string charset = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // Ambiguity-free Base32-like set (no 0/O, 1/I)
        Span<char> buffer = stackalloc char[14]; // XXXX-XXXX-XXXX
        for (var i = 0; i < 14; i++)
        {
            if (i == 4 || i == 9)
            {
                buffer[i] = '-';
            }
            else
            {
                buffer[i] = charset[RandomNumberGenerator.GetInt32(charset.Length)];
            }
        }

        return new string(buffer);
    }

    public static string NormalizeRecoveryCode(string rawCode) =>
        new string(rawCode.Trim().ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static string ComputeCodeForStep(byte[] secretBytes, long timeStep)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, timeStep);

        Span<byte> hmac = stackalloc byte[20];
        HMACSHA1.HashData(secretBytes, counter, hmac);

        var offset = hmac[19] & 0x0F;
        var binary =
            ((hmac[offset] & 0x7F) << 24) |
            ((hmac[offset + 1] & 0xFF) << 16) |
            ((hmac[offset + 2] & 0xFF) << 8) |
            (hmac[offset + 3] & 0xFF);

        var otp = binary % 1_000_000;
        return otp.ToString("D6");
    }

    private static string ToBase32(ReadOnlySpan<byte> data)
    {
        var output = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0;
        int bitsLeft = 0;

        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bitsLeft += 8;
            while (bitsLeft >= 5)
            {
                var index = (buffer >> (bitsLeft - 5)) & 0x1F;
                bitsLeft -= 5;
                output.Append(Base32Alphabet[index]);
            }
        }

        if (bitsLeft > 0)
        {
            var index = (buffer << (5 - bitsLeft)) & 0x1F;
            output.Append(Base32Alphabet[index]);
        }

        return output.ToString();
    }

    private static byte[] FromBase32(string base32)
    {
        var cleaned = base32.Trim().TrimEnd('=').ToUpperInvariant().Replace(" ", string.Empty, StringComparison.Ordinal);
        if (cleaned.Length == 0)
        {
            throw new FormatException("Empty Base32 secret.");
        }

        var result = new List<byte>(cleaned.Length * 5 / 8);
        int buffer = 0;
        int bitsLeft = 0;

        foreach (var c in cleaned)
        {
            var val = Base32Alphabet.IndexOf(c);
            if (val < 0)
            {
                throw new FormatException($"Invalid Base32 character '{c}'.");
            }

            buffer = (buffer << 5) | val;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                result.Add((byte)((buffer >> (bitsLeft - 8)) & 0xFF));
                bitsLeft -= 8;
            }
        }

        return [.. result];
    }
}
