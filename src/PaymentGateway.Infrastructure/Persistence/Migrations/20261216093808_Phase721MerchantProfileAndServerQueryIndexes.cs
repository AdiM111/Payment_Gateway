using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaymentGateway.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase721MerchantProfileAndServerQueryIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BusinessAddress",
                table: "Merchants",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BusinessType",
                table: "Merchants",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ContactPerson",
                table: "Merchants",
                type: "nvarchar(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Email",
                table: "Merchants",
                type: "nvarchar(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Phone",
                table: "Merchants",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Merchants_CreatedAtUtc",
                table: "Merchants",
                column: "CreatedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_Merchants_Email",
                table: "Merchants",
                column: "Email");

            migrationBuilder.CreateIndex(
                name: "IX_Merchants_Phone",
                table: "Merchants",
                column: "Phone");

            migrationBuilder.CreateIndex(
                name: "IX_Merchants_Status_CreatedAtUtc",
                table: "Merchants",
                columns: new[] { "Status", "CreatedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Merchants_CreatedAtUtc",
                table: "Merchants");

            migrationBuilder.DropIndex(
                name: "IX_Merchants_Email",
                table: "Merchants");

            migrationBuilder.DropIndex(
                name: "IX_Merchants_Phone",
                table: "Merchants");

            migrationBuilder.DropIndex(
                name: "IX_Merchants_Status_CreatedAtUtc",
                table: "Merchants");

            migrationBuilder.DropColumn(
                name: "BusinessAddress",
                table: "Merchants");

            migrationBuilder.DropColumn(
                name: "BusinessType",
                table: "Merchants");

            migrationBuilder.DropColumn(
                name: "ContactPerson",
                table: "Merchants");

            migrationBuilder.DropColumn(
                name: "Email",
                table: "Merchants");

            migrationBuilder.DropColumn(
                name: "Phone",
                table: "Merchants");
        }
    }
}
