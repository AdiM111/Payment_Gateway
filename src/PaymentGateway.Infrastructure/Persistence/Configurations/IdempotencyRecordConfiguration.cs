using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaymentGateway.Domain.Entities;

namespace PaymentGateway.Infrastructure.Persistence.Configurations;

public sealed class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public void Configure(EntityTypeBuilder<IdempotencyRecord> builder)
    {
        builder.ToTable("IdempotencyRecords");

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();

        builder.Property(r => r.MerchantId).IsRequired();

        builder.Property(r => r.Operation)
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(r => r.KeyHash)
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(r => r.RequestHash)
            .HasMaxLength(128)
            .IsRequired();

        builder.HasIndex(r => new { r.MerchantId, r.KeyHash })
            .IsUnique()
            .HasDatabaseName("UX_IdempotencyRecords_MerchantId_KeyHash");

        builder.Property(r => r.Status)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(r => r.ResponseStatusCode);
        builder.Property(r => r.ResponseResourceId).HasMaxLength(64);
        builder.Property(r => r.ResponseBody);

        builder.Property(r => r.CreatedAtUtc).IsRequired();
        builder.Property(r => r.ExpiresAtUtc).IsRequired();
        builder.Property(r => r.CompletedAtUtc);

        builder.HasIndex(r => r.ExpiresAtUtc)
            .HasDatabaseName("IX_IdempotencyRecords_ExpiresAtUtc");

        builder.Ignore(r => r.DomainEvents);
    }
}
