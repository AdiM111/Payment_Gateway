using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaymentGateway.Domain.Entities;

namespace PaymentGateway.Infrastructure.Persistence.Configurations;

public sealed class WebhookDeliveryConfiguration : IEntityTypeConfiguration<WebhookDelivery>
{
    public void Configure(EntityTypeBuilder<WebhookDelivery> builder)
    {
        builder.ToTable("WebhookDeliveries", table =>
        {
            table.HasCheckConstraint(
                "CK_WebhookDeliveries_Attempts_Valid",
                "[AttemptCount] >= 0 AND [MaxAttempts] >= 1");
        });

        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();

        builder.Property(d => d.OutboxMessageId).IsRequired();
        builder.Property(d => d.MerchantWebhookEndpointId).IsRequired();

        builder.HasOne<OutboxMessage>()
            .WithMany()
            .HasForeignKey(d => d.OutboxMessageId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Property(d => d.EventType)
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(d => d.Status)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(d => d.AttemptCount).IsRequired();
        builder.Property(d => d.MaxAttempts).IsRequired();
        builder.Property(d => d.NextAttemptAtUtc);
        builder.Property(d => d.LockedUntilUtc);
        builder.Property(d => d.LastAttemptAtUtc);
        builder.Property(d => d.LastResponseStatusCode);
        builder.Property(d => d.ResponseClass).HasMaxLength(32);
        builder.Property(d => d.LastError).HasMaxLength(1000);
        builder.Property(d => d.CreatedAtUtc).IsRequired();
        builder.Property(d => d.DeliveredAtUtc);

        builder.HasIndex(d => new { d.Status, d.NextAttemptAtUtc })
            .HasDatabaseName("IX_WebhookDeliveries_Status_NextAttemptAtUtc");

        builder.HasIndex(d => new { d.OutboxMessageId, d.MerchantWebhookEndpointId })
            .IsUnique()
            .HasDatabaseName("UX_WebhookDeliveries_OutboxMessageId_EndpointId");

        builder.Ignore(d => d.DomainEvents);
    }
}
