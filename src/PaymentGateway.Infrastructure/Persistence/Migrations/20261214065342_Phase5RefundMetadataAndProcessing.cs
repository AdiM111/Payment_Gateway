using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaymentGateway.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase5RefundMetadataAndProcessing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FailureReason",
                table: "Refunds",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MerchantReference",
                table: "Refunds",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MetadataJson",
                table: "Refunds",
                type: "nvarchar(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Provider",
                table: "Refunds",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "mock");

            migrationBuilder.AddColumn<string>(
                name: "ProviderIdempotencyKey",
                table: "Refunds",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ProviderStatus",
                table: "Refunds",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FailureReason",
                table: "Refunds");

            migrationBuilder.DropColumn(
                name: "MerchantReference",
                table: "Refunds");

            migrationBuilder.DropColumn(
                name: "MetadataJson",
                table: "Refunds");

            migrationBuilder.DropColumn(
                name: "Provider",
                table: "Refunds");

            migrationBuilder.DropColumn(
                name: "ProviderIdempotencyKey",
                table: "Refunds");

            migrationBuilder.DropColumn(
                name: "ProviderStatus",
                table: "Refunds");
        }
    }
}
