using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.ValueObjects;

namespace PaymentGateway.Infrastructure.Persistence.Configurations;

public sealed class RefundConfiguration : IEntityTypeConfiguration<Refund>
{
    public void Configure(EntityTypeBuilder<Refund> builder)
    {
        builder.ToTable("Refunds", table =>
        {
            table.HasCheckConstraint(
                "CK_Refunds_AmountMinorUnits_Positive",
                "[AmountMinorUnits] > 0");

            table.HasCheckConstraint(
                "CK_Refunds_CurrencyCode_Length",
                "LEN([CurrencyCode]) = 3");
        });

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();

        builder.Property(r => r.PublicId)
            .HasMaxLength(40)
            .IsRequired();
        builder.HasIndex(r => r.PublicId)
            .IsUnique()
            .HasDatabaseName("UX_Refunds_PublicId");

        builder.Property(r => r.PaymentId).IsRequired();
        builder.Property(r => r.MerchantId).IsRequired();

        builder.HasOne<Merchant>()
            .WithMany()
            .HasForeignKey(r => r.MerchantId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.OwnsOne(r => r.Amount, money =>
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
        builder.Navigation(r => r.Amount).IsRequired();

        builder.Property(r => r.Status)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(r => r.Provider)
            .HasMaxLength(64)
            .IsRequired()
            .HasDefaultValue("mock");

        builder.Property(r => r.IdempotencyKey)
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(r => r.ProviderIdempotencyKey)
            .HasMaxLength(128)
            .IsRequired()
            .HasDefaultValue(string.Empty);

        builder.HasIndex(r => new { r.PaymentId, r.IdempotencyKey })
            .IsUnique()
            .HasDatabaseName("UX_Refunds_PaymentId_IdempotencyKey");

        builder.Property(r => r.ProviderReference).HasMaxLength(128);
        builder.Property(r => r.ProviderStatus).HasMaxLength(64);
        builder.Property(r => r.MerchantReference).HasMaxLength(128);
        builder.Property(r => r.Reason).HasMaxLength(500);
        builder.Property(r => r.MetadataJson).HasMaxLength(4000);
        builder.Property(r => r.FailureCode).HasMaxLength(64);
        builder.Property(r => r.FailureReason).HasMaxLength(500);
        builder.Property(r => r.CreatedAtUtc).IsRequired();
        builder.Property(r => r.UpdatedAtUtc);
        builder.Property(r => r.CompletedAtUtc);
        builder.Property(r => r.RowVersion).IsRowVersion();

        builder.HasIndex(r => new { r.PaymentId, r.Status })
            .HasDatabaseName("IX_Refunds_PaymentId_Status");

        builder.HasIndex(r => new { r.MerchantId, r.CreatedAtUtc })
            .HasDatabaseName("IX_Refunds_MerchantId_CreatedAtUtc");

        builder.HasIndex(r => new { r.CreatedAtUtc, r.Status })
            .HasDatabaseName("IX_Refunds_CreatedAtUtc_Status");

        builder.Ignore(r => r.DomainEvents);
    }
}
