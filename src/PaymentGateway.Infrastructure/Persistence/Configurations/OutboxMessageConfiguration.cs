using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaymentGateway.Domain.Entities;

namespace PaymentGateway.Infrastructure.Persistence.Configurations;

public sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("OutboxMessages", table =>
        {
            table.HasCheckConstraint(
                "CK_OutboxMessages_RetryCount_NonNegative",
                "[RetryCount] >= 0");
        });

        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();

        builder.Property(m => m.AggregateType)
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(m => m.AggregateId).IsRequired();

        builder.Property(m => m.EventType)
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(m => m.Payload).IsRequired();
        builder.Property(m => m.CorrelationId).HasMaxLength(64);

        builder.Property(m => m.Status)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(m => m.RetryCount).IsRequired();
        builder.Property(m => m.Error).HasMaxLength(1000);
        builder.Property(m => m.CreatedAtUtc).IsRequired();
        builder.Property(m => m.NextAttemptAtUtc);
        builder.Property(m => m.LockedUntilUtc);
        builder.Property(m => m.ProcessedAtUtc);

        builder.HasIndex(m => new { m.Status, m.NextAttemptAtUtc, m.CreatedAtUtc })
            .HasDatabaseName("IX_OutboxMessages_Status_NextAttempt_CreatedAtUtc");

        builder.HasIndex(m => new { m.AggregateType, m.AggregateId })
            .HasDatabaseName("IX_OutboxMessages_AggregateType_AggregateId");

        builder.Ignore(m => m.DomainEvents);
    }
}
