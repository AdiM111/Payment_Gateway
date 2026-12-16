using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaymentGateway.Domain.Entities;

namespace PaymentGateway.Infrastructure.Persistence.Configurations;

public sealed class MerchantWebhookEndpointConfiguration : IEntityTypeConfiguration<MerchantWebhookEndpoint>
{
    public void Configure(EntityTypeBuilder<MerchantWebhookEndpoint> builder)
    {
        builder.ToTable("MerchantWebhookEndpoints", table =>
        {
            table.HasCheckConstraint(
                "CK_MerchantWebhookEndpoints_ConsecutiveFailures_NonNegative",
                "[ConsecutiveFailures] >= 0");
        });

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();

        builder.Property(e => e.PublicId)
            .HasMaxLength(40)
            .IsRequired();
        builder.HasIndex(e => e.PublicId)
            .IsUnique()
            .HasDatabaseName("UX_MerchantWebhookEndpoints_PublicId");

        builder.Property(e => e.MerchantId).IsRequired();

        builder.Property(e => e.Url)
            .HasMaxLength(2048)
            .IsRequired();

        builder.Property(e => e.Status)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(e => e.SecretReference)
            .HasMaxLength(256)
            .IsRequired();

        var eventsComparer = new ValueComparer<IReadOnlyCollection<string>>(
            (left, right) =>
                (left == null && right == null) ||
                (left != null && right != null && left.SequenceEqual(right, StringComparer.OrdinalIgnoreCase)),
            collection => collection.Aggregate(0, (hash, item) => HashCode.Combine(hash, StringComparer.OrdinalIgnoreCase.GetHashCode(item))),
            collection => collection.ToList().AsReadOnly());

        builder.Property(e => e.SubscribedEvents)
            .HasField("_subscribedEvents")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("SubscribedEvents")
            .HasMaxLength(1000)
            .IsRequired()
            .HasConversion(
                events => string.Join(',', events),
                raw => string.IsNullOrWhiteSpace(raw)
                    ? new List<string>()
                    : raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList())
            .Metadata.SetValueComparer(eventsComparer);

        builder.Property(e => e.ConsecutiveFailures).IsRequired();
        builder.Property(e => e.PausedAtUtc);
        builder.Property(e => e.CreatedAtUtc).IsRequired();
        builder.Property(e => e.UpdatedAtUtc);
        builder.Property(e => e.RowVersion).IsRowVersion();

        builder.HasIndex(e => new { e.MerchantId, e.Status })
            .HasDatabaseName("IX_MerchantWebhookEndpoints_MerchantId_Status");

        builder.HasMany(e => e.Deliveries)
            .WithOne()
            .HasForeignKey(d => d.MerchantWebhookEndpointId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(e => e.Deliveries).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Ignore(e => e.DomainEvents);
    }
}
