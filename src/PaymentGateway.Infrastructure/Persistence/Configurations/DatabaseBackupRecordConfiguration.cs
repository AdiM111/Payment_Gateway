using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaymentGateway.Domain.Entities;

namespace PaymentGateway.Infrastructure.Persistence.Configurations;

public sealed class DatabaseBackupRecordConfiguration : IEntityTypeConfiguration<DatabaseBackupRecord>
{
    public void Configure(EntityTypeBuilder<DatabaseBackupRecord> builder)
    {
        builder.ToTable("DatabaseBackupRecords");

        builder.HasKey(b => b.Id);
        builder.Property(b => b.Id).ValueGeneratedNever();

        builder.Property(b => b.DatabaseName)
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(b => b.BackupType)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(b => b.RecoveryModel)
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(b => b.Status)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(b => b.FilePath)
            .HasMaxLength(1024)
            .IsRequired();

        builder.Property(b => b.FileSizeBytes);
        builder.Property(b => b.IsCompressed).IsRequired();
        builder.Property(b => b.IsChecksumVerified).IsRequired();

        builder.Property(b => b.FirstLsn).HasMaxLength(64);
        builder.Property(b => b.LastLsn).HasMaxLength(64);
        builder.Property(b => b.CheckpointLsn).HasMaxLength(64);
        builder.Property(b => b.DatabaseBackupLsn).HasMaxLength(64);

        builder.Property(b => b.StartedAtUtc).IsRequired();
        builder.Property(b => b.CompletedAtUtc);
        builder.Property(b => b.DurationMs);

        builder.Property(b => b.TriggeredBy)
            .HasMaxLength(150)
            .IsRequired();

        builder.Property(b => b.FailureSummary)
            .HasMaxLength(1000);

        builder.HasIndex(b => b.StartedAtUtc)
            .HasDatabaseName("IX_DatabaseBackupRecords_StartedAtUtc");

        builder.HasIndex(b => new { b.BackupType, b.Status, b.StartedAtUtc })
            .HasDatabaseName("IX_DatabaseBackupRecords_Type_Status_StartedAtUtc");
    }
}
