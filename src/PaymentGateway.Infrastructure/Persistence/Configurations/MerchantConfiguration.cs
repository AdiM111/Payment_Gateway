using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaymentGateway.Domain.Entities;

namespace PaymentGateway.Infrastructure.Persistence.Configurations;

public sealed class MerchantConfiguration : IEntityTypeConfiguration<Merchant>
{
    public void Configure(EntityTypeBuilder<Merchant> builder)
    {
        builder.ToTable("Merchants", table =>
        {
            table.HasCheckConstraint(
                "CK_Merchants_MaxPaymentAmountMinorUnits_Positive",
                "[MaxPaymentAmountMinorUnits] IS NULL OR [MaxPaymentAmountMinorUnits] > 0");
        });

        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();

        builder.Property(m => m.PublicId)
            .HasMaxLength(40)
            .IsRequired();
        builder.HasIndex(m => m.PublicId)
            .IsUnique()
            .HasDatabaseName("UX_Merchants_PublicId");

        builder.Property(m => m.Name)
            .HasMaxLength(200)
            .IsRequired();
        builder.HasIndex(m => m.Name)
            .IsUnique()
            .HasDatabaseName("UX_Merchants_Name");

        builder.Property(m => m.Status)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(m => m.DefaultProvider)
            .HasMaxLength(64);

        builder.Property(m => m.MaxPaymentAmountMinorUnits);

        builder.Property(m => m.ContactPerson)
            .HasMaxLength(150);

        builder.Property(m => m.Email)
            .HasMaxLength(254);
        builder.HasIndex(m => m.Email)
            .HasDatabaseName("IX_Merchants_Email");

        builder.Property(m => m.Phone)
            .HasMaxLength(32);
        builder.HasIndex(m => m.Phone)
            .HasDatabaseName("IX_Merchants_Phone");

        builder.Property(m => m.BusinessAddress)
            .HasMaxLength(500);

        builder.Property(m => m.BusinessType)
            .HasMaxLength(100);

        builder.HasIndex(m => m.CreatedAtUtc)
            .HasDatabaseName("IX_Merchants_CreatedAtUtc");

        builder.HasIndex(m => new { m.Status, m.CreatedAtUtc })
            .HasDatabaseName("IX_Merchants_Status_CreatedAtUtc");

        var returnDomainsComparer = new ValueComparer<IReadOnlyCollection<string>>(
            (left, right) =>
                (left == null && right == null) ||
                (left != null && right != null && left.SequenceEqual(right, StringComparer.OrdinalIgnoreCase)),
            collection => collection.Aggregate(0, (hash, item) => HashCode.Combine(hash, StringComparer.OrdinalIgnoreCase.GetHashCode(item))),
            collection => collection.ToList().AsReadOnly());

        builder.Property(m => m.AllowedReturnDomains)
            .HasField("_allowedReturnDomains")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("AllowedReturnDomains")
            .HasMaxLength(1000)
            .IsRequired()
            .HasConversion(
                domains => string.Join(',', domains),
                raw => string.IsNullOrWhiteSpace(raw)
                    ? new List<string>()
                    : raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList())
            .Metadata.SetValueComparer(returnDomainsComparer);

        var currencyComparer = new ValueComparer<IReadOnlyCollection<string>>(
            (left, right) =>
                (left == null && right == null) ||
                (left != null && right != null && left.SequenceEqual(right, StringComparer.Ordinal)),
            collection => collection.Aggregate(0, (hash, item) => HashCode.Combine(hash, StringComparer.Ordinal.GetHashCode(item))),
            collection => collection.ToList().AsReadOnly());

        builder.Property(m => m.AllowedCurrencies)
            .HasField("_allowedCurrencies")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("AllowedCurrencies")
            .HasMaxLength(500)
            .IsRequired()
            .HasConversion(
                currencies => string.Join(',', currencies),
                raw => string.IsNullOrWhiteSpace(raw)
                    ? new List<string>()
                    : raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList())
            .Metadata.SetValueComparer(currencyComparer);

        builder.Property(m => m.CreatedAtUtc).IsRequired();
        builder.Property(m => m.UpdatedAtUtc);
        builder.Property(m => m.RowVersion).IsRowVersion();

        builder.HasMany(m => m.ApiCredentials)
            .WithOne()
            .HasForeignKey(c => c.MerchantId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(m => m.ApiCredentials).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasMany(m => m.Payments)
            .WithOne()
            .HasForeignKey(p => p.MerchantId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(m => m.Payments).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasMany(m => m.IdempotencyRecords)
            .WithOne()
            .HasForeignKey(r => r.MerchantId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(m => m.IdempotencyRecords).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasMany(m => m.WebhookEndpoints)
            .WithOne()
            .HasForeignKey(e => e.MerchantId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(m => m.WebhookEndpoints).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Ignore(m => m.DomainEvents);
    }
}
