using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace PaymentGateway.Infrastructure.Webhooks;

public sealed class ManagedWebhookSecretConfiguration : IEntityTypeConfiguration<ManagedWebhookSecret>
{
    public void Configure(EntityTypeBuilder<ManagedWebhookSecret> builder)
    {
        builder.ToTable("ManagedWebhookSecrets");

        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();

        builder.Property(s => s.SecretReference)
            .HasMaxLength(256)
            .IsRequired();
        builder.HasIndex(s => s.SecretReference)
            .IsUnique()
            .HasDatabaseName("UX_ManagedWebhookSecrets_SecretReference");

        builder.Property(s => s.MerchantId).IsRequired();
        builder.Property(s => s.EncryptedCurrentSecret)
            .HasMaxLength(2048)
            .IsRequired();
        builder.Property(s => s.EncryptedPreviousSecret)
            .HasMaxLength(2048);

        builder.Property(s => s.PreviousSecretExpiresAtUtc);
        builder.Property(s => s.CreatedAtUtc).IsRequired();
        builder.Property(s => s.RotatedAtUtc);

        builder.Ignore(s => s.DomainEvents);
    }
}
