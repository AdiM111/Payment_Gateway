using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.Exceptions;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.ValueObjects;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Webhooks;

public sealed class WebhookSecretEncryptionOptions
{
    public const string SectionName = "Security";

    public string? WebhookSecretEncryptionKey { get; set; }

    public int RotationGraceHours { get; set; } = 24;
}

/// <summary>
/// AES-256-GCM encrypted store for outbound merchant webhook signing secrets.
/// </summary>
public sealed class ManagedWebhookSecretStore : IWebhookSecretStore
{
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IClock _clock;
    private readonly IHostEnvironment _environment;
    private readonly IOptionsMonitor<WebhookSecretEncryptionOptions> _options;

    public ManagedWebhookSecretStore(
        PaymentGatewayDbContext dbContext,
        IClock clock,
        IHostEnvironment environment,
        IOptionsMonitor<WebhookSecretEncryptionOptions> options)
    {
        _dbContext = dbContext;
        _clock = clock;
        _environment = environment;
        _options = options;
    }

    public async Task<(string SecretReference, string PlaintextSecret)> CreateSecretAsync(
        Guid merchantId,
        CancellationToken cancellationToken = default)
    {
        var secretReference = OpaqueId.Generate("whsec_ref", 18);
        var plaintextSecret = GenerateSigningSecret();
        var encrypted = Encrypt(plaintextSecret);

        var entity = ManagedWebhookSecret.Create(
            merchantId,
            secretReference,
            encrypted,
            _clock.UtcNow);

        _dbContext.ManagedWebhookSecrets.Add(entity);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return (secretReference, plaintextSecret);
    }

    public async Task<IReadOnlyCollection<string>> GetActiveSigningSecretsAsync(
        string secretReference,
        CancellationToken cancellationToken = default)
    {
        var entity = await _dbContext.ManagedWebhookSecrets
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.SecretReference == secretReference, cancellationToken)
            ?? throw new NotFoundException("webhook_secret_not_found", $"Webhook secret '{secretReference}' was not found.");

        var secrets = new List<string> { Decrypt(entity.EncryptedCurrentSecret) };
        var now = _clock.UtcNow;

        if (!string.IsNullOrWhiteSpace(entity.EncryptedPreviousSecret) &&
            entity.PreviousSecretExpiresAtUtc.HasValue &&
            entity.PreviousSecretExpiresAtUtc.Value > now)
        {
            secrets.Add(Decrypt(entity.EncryptedPreviousSecret));
        }

        return secrets;
    }

    public async Task<string> RotateSecretAsync(
        string secretReference,
        CancellationToken cancellationToken = default)
    {
        var entity = await _dbContext.ManagedWebhookSecrets
            .FirstOrDefaultAsync(s => s.SecretReference == secretReference, cancellationToken)
            ?? throw new NotFoundException("webhook_secret_not_found", $"Webhook secret '{secretReference}' was not found.");

        var newPlaintextSecret = GenerateSigningSecret();
        var newEncrypted = Encrypt(newPlaintextSecret);
        var now = _clock.UtcNow;
        var graceHours = Math.Clamp(_options.CurrentValue.RotationGraceHours, 1, 168);

        entity.Rotate(newEncrypted, now.AddHours(graceHours), now);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return newPlaintextSecret;
    }

    private static string GenerateSigningSecret()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        var encoded = Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        return $"whsec_{encoded}";
    }

    private string Encrypt(string plaintext)
    {
        var key = ResolveMasterKey();
        var plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var cipherBytes = new byte[plaintextBytes.Length];
        var tag = new byte[TagSize];

        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plaintextBytes, cipherBytes, tag);

        var combined = new byte[NonceSize + TagSize + cipherBytes.Length];
        nonce.CopyTo(combined, 0);
        tag.CopyTo(combined, NonceSize);
        cipherBytes.CopyTo(combined, NonceSize + TagSize);

        return $"v1:{Convert.ToBase64String(combined)}";
    }

    private string Decrypt(string payload)
    {
        if (!payload.StartsWith("v1:", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Unsupported webhook secret encryption version.");
        }

        var key = ResolveMasterKey();
        var combined = Convert.FromBase64String(payload[3..]);
        if (combined.Length < NonceSize + TagSize)
        {
            throw new InvalidOperationException("Corrupted encrypted webhook secret payload.");
        }

        var nonce = combined.AsSpan(0, NonceSize);
        var tag = combined.AsSpan(NonceSize, TagSize);
        var cipherBytes = combined.AsSpan(NonceSize + TagSize);
        var plaintextBytes = new byte[cipherBytes.Length];

        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(nonce, cipherBytes, tag, plaintextBytes);

        return Encoding.UTF8.GetString(plaintextBytes);
    }

    private byte[] ResolveMasterKey()
    {
        var configured = _options.CurrentValue.WebhookSecretEncryptionKey;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return SHA256.HashData(Encoding.UTF8.GetBytes(configured.Trim()));
        }

        if (_environment.IsDevelopment() || _environment.IsEnvironment("Testing"))
        {
            // Non-production fallback derived from application identity so local API + Worker share decryption without committed secrets.
            return SHA256.HashData(Encoding.UTF8.GetBytes($"dev-local-only:{_environment.ApplicationName}"));
        }

        throw new InvalidOperationException(
            "Security:WebhookSecretEncryptionKey must be configured in production to encrypt/decrypt webhook secrets.");
    }
}
