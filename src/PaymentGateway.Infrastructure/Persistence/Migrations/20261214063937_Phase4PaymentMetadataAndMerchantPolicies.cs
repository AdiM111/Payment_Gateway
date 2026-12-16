using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaymentGateway.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase4PaymentMetadataAndMerchantPolicies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "MetadataJson",
                table: "Payments",
                type: "nvarchar(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NextActionUrl",
                table: "Payments",
                type: "nvarchar(2048)",
                maxLength: 2048,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AllowedReturnDomains",
                table: "Merchants",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "MaxPaymentAmountMinorUnits",
                table: "Merchants",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Merchants_MaxPaymentAmountMinorUnits_Positive",
                table: "Merchants",
                sql: "[MaxPaymentAmountMinorUnits] IS NULL OR [MaxPaymentAmountMinorUnits] > 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Merchants_MaxPaymentAmountMinorUnits_Positive",
                table: "Merchants");

            migrationBuilder.DropColumn(
                name: "MetadataJson",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "NextActionUrl",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "AllowedReturnDomains",
                table: "Merchants");

            migrationBuilder.DropColumn(
                name: "MaxPaymentAmountMinorUnits",
                table: "Merchants");
        }
    }
}
