using PaymentGateway.Domain.Entities;

namespace PaymentGateway.Infrastructure.Webhooks;

/// <summary>
/// Encrypted persistence record for merchant webhook endpoint signing secrets.
/// Plaintext secrets are never stored in the database.
/// </summary>
public sealed class ManagedWebhookSecret : BaseEntity<Guid>
{
    public string SecretReference { get; private set; } = string.Empty;

    public Guid MerchantId { get; private set; }

    public string EncryptedCurrentSecret { get; private set; } = string.Empty;

    public string? EncryptedPreviousSecret { get; private set; }

    public DateTimeOffset? PreviousSecretExpiresAtUtc { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? RotatedAtUtc { get; private set; }

    private ManagedWebhookSecret()
    {
    }

    public static ManagedWebhookSecret Create(
        Guid merchantId,
        string secretReference,
        string encryptedCurrentSecret,
        DateTimeOffset utcNow) =>
        new()
        {
            Id = Guid.NewGuid(),
            MerchantId = merchantId,
            SecretReference = secretReference,
            EncryptedCurrentSecret = encryptedCurrentSecret,
            CreatedAtUtc = utcNow
        };

    public void Rotate(
        string newEncryptedSecret,
        DateTimeOffset previousGraceExpiresAtUtc,
        DateTimeOffset utcNow)
    {
        EncryptedPreviousSecret = EncryptedCurrentSecret;
        PreviousSecretExpiresAtUtc = previousGraceExpiresAtUtc;
        EncryptedCurrentSecret = newEncryptedSecret;
        RotatedAtUtc = utcNow;
    }
}
