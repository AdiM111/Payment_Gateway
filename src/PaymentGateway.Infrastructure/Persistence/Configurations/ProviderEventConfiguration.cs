using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaymentGateway.Domain.Entities;

namespace PaymentGateway.Infrastructure.Persistence.Configurations;

public sealed class ProviderEventConfiguration : IEntityTypeConfiguration<ProviderEvent>
{
    public void Configure(EntityTypeBuilder<ProviderEvent> builder)
    {
        builder.ToTable("ProviderEvents");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();

        builder.Property(e => e.Provider)
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(e => e.ProviderEventId)
            .HasMaxLength(128)
            .IsRequired();

        builder.HasIndex(e => new { e.Provider, e.ProviderEventId })
            .IsUnique()
            .HasDatabaseName("UX_ProviderEvents_Provider_ProviderEventId");

        builder.Property(e => e.EventType)
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(e => e.SignatureStatus)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(e => e.Outcome)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(e => e.PaymentId);
        builder.HasOne<Payment>()
            .WithMany()
            .HasForeignKey(e => e.PaymentId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Property(e => e.RawPayload).IsRequired();
        builder.Property(e => e.FailureReason).HasMaxLength(500);
        builder.Property(e => e.ReceivedAtUtc).IsRequired();
        builder.Property(e => e.ProcessedAtUtc);

        builder.HasIndex(e => new { e.Outcome, e.ReceivedAtUtc })
            .HasDatabaseName("IX_ProviderEvents_Outcome_ReceivedAtUtc");

        builder.Ignore(e => e.DomainEvents);
    }
}
