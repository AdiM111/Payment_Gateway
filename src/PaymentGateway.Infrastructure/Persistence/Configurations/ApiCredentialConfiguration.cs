using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaymentGateway.Domain.Entities;

namespace PaymentGateway.Infrastructure.Persistence.Configurations;

public sealed class ApiCredentialConfiguration : IEntityTypeConfiguration<ApiCredential>
{
    public void Configure(EntityTypeBuilder<ApiCredential> builder)
    {
        builder.ToTable("ApiCredentials");

        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();

        builder.Property(c => c.PublicId)
            .HasMaxLength(40)
            .IsRequired();
        builder.HasIndex(c => c.PublicId)
            .IsUnique()
            .HasDatabaseName("UX_ApiCredentials_PublicId");

        builder.Property(c => c.MerchantId).IsRequired();

        builder.Property(c => c.Name)
            .HasMaxLength(150)
            .IsRequired();

        builder.Property(c => c.KeyPrefix)
            .HasMaxLength(32)
            .IsRequired();
        builder.HasIndex(c => c.KeyPrefix)
            .IsUnique()
            .HasDatabaseName("UX_ApiCredentials_KeyPrefix");

        builder.Property(c => c.KeyHash)
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(c => c.Scopes)
            .HasMaxLength(500)
            .IsRequired();

        builder.Property(c => c.CreatedAtUtc).IsRequired();
        builder.Property(c => c.ExpiresAtUtc);
        builder.Property(c => c.RevokedAtUtc);
        builder.Property(c => c.LastUsedAtUtc);

        builder.HasIndex(c => new { c.MerchantId, c.RevokedAtUtc })
            .HasDatabaseName("IX_ApiCredentials_MerchantId_RevokedAtUtc");

        builder.HasIndex(c => new { c.MerchantId, c.CreatedAtUtc })
            .HasDatabaseName("IX_ApiCredentials_MerchantId_CreatedAtUtc");

        builder.Ignore(c => c.DomainEvents);
    }
}
