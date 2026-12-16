using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaymentGateway.Domain.Entities;

namespace PaymentGateway.Infrastructure.Persistence.Configurations;

public sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        builder.ToTable("AuditEntries");

        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();

        builder.Property(a => a.MerchantId);
        builder.HasOne<Merchant>()
            .WithMany()
            .HasForeignKey(a => a.MerchantId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Property(a => a.Actor)
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(a => a.Action)
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(a => a.ResourceType)
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(a => a.ResourceId)
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(a => a.Outcome)
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(a => a.CorrelationId).HasMaxLength(64);
        builder.Property(a => a.Details).HasMaxLength(2000);
        builder.Property(a => a.TimestampUtc).IsRequired();

        builder.HasIndex(a => new { a.MerchantId, a.TimestampUtc })
            .HasDatabaseName("IX_AuditEntries_MerchantId_TimestampUtc");

        builder.HasIndex(a => new { a.ResourceType, a.ResourceId })
            .HasDatabaseName("IX_AuditEntries_ResourceType_ResourceId");

        builder.HasIndex(a => a.TimestampUtc)
            .HasDatabaseName("IX_AuditEntries_TimestampUtc");

        builder.Ignore(a => a.DomainEvents);
    }
}
