using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.ValueObjects;

namespace PaymentGateway.Infrastructure.Persistence.Configurations;

public sealed class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> builder)
    {
        builder.ToTable("Payments", table =>
        {
            table.HasCheckConstraint(
                "CK_Payments_AmountMinorUnits_Positive",
                "[AmountMinorUnits] > 0");

            table.HasCheckConstraint(
                "CK_Payments_CapturedMinorUnits_Range",
                "[CapturedMinorUnits] >= 0 AND [CapturedMinorUnits] <= [AmountMinorUnits]");

            table.HasCheckConstraint(
                "CK_Payments_RefundedMinorUnits_Range",
                "[RefundedMinorUnits] >= 0 AND [RefundedMinorUnits] <= [CapturedMinorUnits]");

            table.HasCheckConstraint(
                "CK_Payments_CurrencyCode_Length",
                "LEN([CurrencyCode]) = 3");
        });

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();

        builder.Property(p => p.PublicId)
            .HasMaxLength(40)
            .IsRequired();
        builder.HasIndex(p => p.PublicId)
            .IsUnique()
            .HasDatabaseName("UX_Payments_PublicId");

        builder.Property(p => p.MerchantId).IsRequired();

        builder.Property(p => p.MerchantReference)
            .HasMaxLength(128);

        builder.HasIndex(p => new { p.MerchantId, p.MerchantReference })
            .IsUnique()
            .HasFilter("[MerchantReference] IS NOT NULL")
            .HasDatabaseName("UX_Payments_MerchantId_MerchantReference");

        builder.OwnsOne(p => p.Amount, money =>
        {
            money.Property(m => m.MinorUnits)
                .HasColumnName("AmountMinorUnits")
                .IsRequired();

            money.Property(m => m.Currency)
                .HasColumnName("CurrencyCode")
                .HasColumnType("char(3)")
                .HasMaxLength(3)
                .IsRequired()
                .HasConversion(
                    currency => currency.Code,
                    code => Currency.FromCode(code));
        });
        builder.Navigation(p => p.Amount).IsRequired();

        builder.Property(p => p.CapturedMinorUnits).IsRequired();
        builder.Property(p => p.RefundedMinorUnits).IsRequired();

        builder.Property(p => p.Status)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(p => p.Provider)
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(p => p.ProviderReference).HasMaxLength(128);
        builder.Property(p => p.ProviderOrderId).HasMaxLength(128);
        builder.Property(p => p.ProviderStatus).HasMaxLength(64);
        builder.Property(p => p.FailureCode).HasMaxLength(64);
        builder.Property(p => p.FailureReason).HasMaxLength(500);
        builder.Property(p => p.Description).HasMaxLength(500);
        builder.Property(p => p.ReturnUrl).HasMaxLength(2048);
        builder.Property(p => p.NextActionUrl).HasMaxLength(2048);
        builder.Property(p => p.MetadataJson).HasMaxLength(4000);

        builder.Property(p => p.CreatedAtUtc).IsRequired();
        builder.Property(p => p.UpdatedAtUtc);
        builder.Property(p => p.AuthorizedAtUtc);
        builder.Property(p => p.CapturedAtUtc);
        builder.Property(p => p.CancelledAtUtc);
        builder.Property(p => p.FailedAtUtc);
        builder.Property(p => p.RowVersion).IsRowVersion();

        builder.HasIndex(p => new { p.MerchantId, p.Status, p.CreatedAtUtc })
            .HasDatabaseName("IX_Payments_MerchantId_Status_CreatedAtUtc");

        builder.HasIndex(p => new { p.MerchantId, p.CreatedAtUtc })
            .HasDatabaseName("IX_Payments_MerchantId_CreatedAtUtc");

        builder.HasIndex(p => new { p.Status, p.CreatedAtUtc })
            .HasDatabaseName("IX_Payments_Status_CreatedAtUtc");

        builder.HasIndex(p => new { p.CreatedAtUtc, p.Status })
            .HasDatabaseName("IX_Payments_CreatedAtUtc_Status");

        builder.HasIndex(p => new { p.Provider, p.ProviderReference })
            .HasDatabaseName("IX_Payments_Provider_ProviderReference");

        builder.HasIndex(p => new { p.Provider, p.ProviderOrderId })
            .HasFilter("[ProviderOrderId] IS NOT NULL")
            .HasDatabaseName("IX_Payments_Provider_ProviderOrderId");

        builder.HasMany(p => p.Attempts)
            .WithOne()
            .HasForeignKey(a => a.PaymentId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(p => p.Attempts).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasMany(p => p.Refunds)
            .WithOne()
            .HasForeignKey(r => r.PaymentId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(p => p.Refunds).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Ignore(p => p.DomainEvents);
        builder.Ignore(p => p.RemainingRefundableMinorUnits);
    }
}
