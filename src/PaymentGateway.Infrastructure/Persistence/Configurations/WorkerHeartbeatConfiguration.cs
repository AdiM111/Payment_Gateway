using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaymentGateway.Domain.Entities;

namespace PaymentGateway.Infrastructure.Persistence.Configurations;

public sealed class WorkerHeartbeatConfiguration : IEntityTypeConfiguration<WorkerHeartbeat>
{
    public void Configure(EntityTypeBuilder<WorkerHeartbeat> builder)
    {
        builder.ToTable("WorkerHeartbeats");

        builder.HasKey(w => w.WorkerName);
        builder.Property(w => w.WorkerName)
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(w => w.Status)
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(w => w.PollIntervalSeconds).IsRequired();
        builder.Property(w => w.LastExecutionAtUtc);
        builder.Property(w => w.LastSucceededAtUtc);
        builder.Property(w => w.LastFailedAtUtc);
        builder.Property(w => w.LastErrorSummary).HasMaxLength(500);
        builder.Property(w => w.LastBatchProcessedCount).IsRequired();
        builder.Property(w => w.TotalProcessedCount).IsRequired();
        builder.Property(w => w.TotalFailureCount).IsRequired();
        builder.Property(w => w.SuccessfulCycleCount).IsRequired().HasDefaultValue(0L);
        builder.Property(w => w.ConsecutiveFailures).IsRequired();
        builder.Property(w => w.LastCycleDurationMs);
        builder.Property(w => w.TotalDurationMs).IsRequired().HasDefaultValue(0L);
        builder.Property(w => w.UpdatedAtUtc).IsRequired();
    }
}
