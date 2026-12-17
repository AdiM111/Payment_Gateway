using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaymentGateway.Domain.Entities;

namespace PaymentGateway.Infrastructure.Persistence.Configurations;

public sealed class PaymentAttemptConfiguration : IEntityTypeConfiguration<PaymentAttempt>
{
    public void Configure(EntityTypeBuilder<PaymentAttempt> builder)
    {
        builder.ToTable("PaymentAttempts", table =>
        {
            table.HasCheckConstraint(
                "CK_PaymentAttempts_AttemptNumber_Positive",
                "[AttemptNumber] >= 1");
        });

        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();

        builder.Property(a => a.PublicId)
            .HasMaxLength(40)
            .IsRequired();
        builder.HasIndex(a => a.PublicId)
            .IsUnique()
            .HasDatabaseName("UX_PaymentAttempts_PublicId");

        builder.Property(a => a.PaymentId).IsRequired();
        builder.Property(a => a.AttemptNumber).IsRequired();

        builder.HasIndex(a => new { a.PaymentId, a.AttemptNumber })
            .IsUnique()
            .HasDatabaseName("UX_PaymentAttempts_PaymentId_AttemptNumber");

        builder.HasIndex(a => new { a.PaymentId, a.Status })
            .HasDatabaseName("IX_PaymentAttempts_PaymentId_Status");

        builder.Property(a => a.Operation)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(a => a.Status)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(a => a.Provider)
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(a => a.ProviderReference).HasMaxLength(128);
        builder.Property(a => a.ProviderIdempotencyKey)
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(a => a.FailureCode).HasMaxLength(64);
        builder.Property(a => a.FailureMessage).HasMaxLength(500);
        builder.Property(a => a.StartedAtUtc).IsRequired();
        builder.Property(a => a.CompletedAtUtc);

        builder.HasIndex(a => new { a.Provider, a.ProviderReference })
            .HasDatabaseName("IX_PaymentAttempts_Provider_ProviderReference");

        builder.HasIndex(a => new { a.StartedAtUtc, a.Status })
            .HasDatabaseName("IX_PaymentAttempts_StartedAtUtc_Status");

        builder.Ignore(a => a.DomainEvents);
    }
}
