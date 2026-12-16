using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using PaymentGateway.Infrastructure.Webhooks;

namespace PaymentGateway.Infrastructure.Security;

/// <summary>
/// Encrypts and decrypts Admin TOTP secrets at rest using AES-256-GCM.
/// Never stores or logs plaintext TOTP secrets.
/// </summary>
public sealed class MfaSecretProtector
{
    private const int NonceSize = 12;
    private const int TagSize = 16;

    // Non-production fallback key used strictly in Development/Testing when no external encryption key is injected.
    private static readonly byte[] DevFallbackKey = SHA256.HashData(
        Encoding.UTF8.GetBytes("PaymentGateway-DevOnly-MfaSecret-Aes256-Key"));

    private readonly IConfiguration _configuration;
    private readonly IHostEnvironment _environment;
    private readonly IOptionsMonitor<MfaOptions> _mfaOptions;
    private readonly IOptionsMonitor<WebhookSecretEncryptionOptions> _webhookEncryptionOptions;

    public MfaSecretProtector(
        IConfiguration configuration,
        IHostEnvironment environment,
        IOptionsMonitor<MfaOptions> mfaOptions,
        IOptionsMonitor<WebhookSecretEncryptionOptions> webhookEncryptionOptions)
    {
        _configuration = configuration;
        _environment = environment;
        _mfaOptions = mfaOptions;
        _webhookEncryptionOptions = webhookEncryptionOptions;
    }

    public string Protect(string plaintextSecret)
    {
        var key = ResolveEncryptionKey();
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var plaintextBytes = Encoding.UTF8.GetBytes(plaintextSecret);
        var ciphertext = new byte[plaintextBytes.Length];
        var tag = new byte[TagSize];

        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plaintextBytes, ciphertext, tag);

        var combined = new byte[NonceSize + ciphertext.Length + TagSize];
        Buffer.BlockCopy(nonce, 0, combined, 0, NonceSize);
        Buffer.BlockCopy(ciphertext, 0, combined, NonceSize, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, combined, NonceSize + ciphertext.Length, TagSize);

        return $"v1:{Convert.ToBase64String(combined)}";
    }

    public string Unprotect(string encryptedPayload)
    {
        if (string.IsNullOrWhiteSpace(encryptedPayload) || !encryptedPayload.StartsWith("v1:", StringComparison.Ordinal))
        {
            throw new CryptographicException("Unsupported MFA secret ciphertext format.");
        }

        var combined = Convert.FromBase64String(encryptedPayload[3..]);
        if (combined.Length <= NonceSize + TagSize)
        {
            throw new CryptographicException("Truncated MFA secret ciphertext.");
        }

        var key = ResolveEncryptionKey();
        var nonce = combined.AsSpan(0, NonceSize);
        var cipherLen = combined.Length - NonceSize - TagSize;
        var ciphertext = combined.AsSpan(NonceSize, cipherLen);
        var tag = combined.AsSpan(NonceSize + cipherLen, TagSize);
        var plaintext = new byte[cipherLen];

        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(nonce, ciphertext, tag, plaintext);

        return Encoding.UTF8.GetString(plaintext);
    }

    private byte[] ResolveEncryptionKey()
    {
        var raw = _configuration["Security:MfaEncryptionKey"]
            ?? _mfaOptions.CurrentValue.MfaEncryptionKey
            ?? _webhookEncryptionOptions.CurrentValue.WebhookSecretEncryptionKey;

        if (string.IsNullOrWhiteSpace(raw))
        {
            if (_environment.IsDevelopment() || _environment.IsEnvironment("Testing"))
            {
                return DevFallbackKey;
            }

            throw new InvalidOperationException(
                "Security:MfaEncryptionKey (or Security:WebhookSecretEncryptionKey) is required outside Development/Testing.");
        }

        var bytes = Convert.FromBase64String(raw.Trim());
        if (bytes.Length != 32)
        {
            throw new InvalidOperationException("MFA encryption key must decode to exactly 32 bytes (256-bit AES).");
        }

        return bytes;
    }
}
