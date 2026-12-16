using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaymentGateway.Domain.Entities;

namespace PaymentGateway.Infrastructure.Persistence.Configurations;

public sealed class AdminRecoveryCodeConfiguration : IEntityTypeConfiguration<AdminRecoveryCode>
{
    public void Configure(EntityTypeBuilder<AdminRecoveryCode> builder)
    {
        builder.ToTable("AdminRecoveryCodes");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();

        builder.Property(c => c.UserId).IsRequired();
        builder.Property(c => c.CodeHash).HasMaxLength(128).IsRequired();
        builder.Property(c => c.CreatedAtUtc).IsRequired();
        builder.Property(c => c.UsedAtUtc);

        builder.HasIndex(c => new { c.UserId, c.CodeHash })
            .IsUnique()
            .HasDatabaseName("UX_AdminRecoveryCodes_UserId_CodeHash");

        builder.HasIndex(c => new { c.UserId, c.UsedAtUtc })
            .HasDatabaseName("IX_AdminRecoveryCodes_UserId_UsedAtUtc");

        builder.HasOne<AdminUser>()
            .WithMany()
            .HasForeignKey(c => c.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Ignore(c => c.DomainEvents);
        builder.Ignore(c => c.IsActive);
    }
}

public sealed class MfaChallengeConfiguration : IEntityTypeConfiguration<MfaChallenge>
{
    public void Configure(EntityTypeBuilder<MfaChallenge> builder)
    {
        builder.ToTable("MfaChallenges");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();

        builder.Property(c => c.UserId).IsRequired();
        builder.Property(c => c.TokenHash).HasMaxLength(128).IsRequired();
        builder.Property(c => c.CreatedAtUtc).IsRequired();
        builder.Property(c => c.ExpiresAtUtc).IsRequired();
        builder.Property(c => c.ConsumedAtUtc);
        builder.Property(c => c.FailedAttemptCount).IsRequired();
        builder.Property(c => c.ClientIp).HasMaxLength(64);

        builder.HasIndex(c => c.TokenHash)
            .IsUnique()
            .HasDatabaseName("UX_MfaChallenges_TokenHash");

        builder.HasIndex(c => new { c.UserId, c.ConsumedAtUtc, c.ExpiresAtUtc })
            .HasDatabaseName("IX_MfaChallenges_UserId_Active");

        builder.HasOne<AdminUser>()
            .WithMany()
            .HasForeignKey(c => c.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Ignore(c => c.DomainEvents);
    }
}

public sealed class EmailDeliveryRecordConfiguration : IEntityTypeConfiguration<EmailDeliveryRecord>
{
    public void Configure(EntityTypeBuilder<EmailDeliveryRecord> builder)
    {
        builder.ToTable("EmailDeliveryRecords");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();

        builder.Property(e => e.RecipientEmail).HasMaxLength(256).IsRequired();
        builder.Property(e => e.TemplateName).HasMaxLength(64).IsRequired();
        builder.Property(e => e.Subject).HasMaxLength(256).IsRequired();
        builder.Property(e => e.Provider).HasMaxLength(64).IsRequired();
        builder.Property(e => e.Status).HasMaxLength(32).IsRequired();
        builder.Property(e => e.AttemptCount).IsRequired();
        builder.Property(e => e.ProviderMessageId).HasMaxLength(128);
        builder.Property(e => e.SanitizedError).HasMaxLength(300);
        builder.Property(e => e.CreatedAtUtc).IsRequired();
        builder.Property(e => e.SentAtUtc);

        builder.HasIndex(e => new { e.Status, e.CreatedAtUtc })
            .HasDatabaseName("IX_EmailDeliveryRecords_Status_CreatedAtUtc");

        builder.Ignore(e => e.DomainEvents);
    }
}
