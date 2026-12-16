using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaymentGateway.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase3MerchantUniquenessAndIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "UX_Merchants_Name",
                table: "Merchants",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ApiCredentials_MerchantId_CreatedAtUtc",
                table: "ApiCredentials",
                columns: new[] { "MerchantId", "CreatedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_Merchants_Name",
                table: "Merchants");

            migrationBuilder.DropIndex(
                name: "IX_ApiCredentials_MerchantId_CreatedAtUtc",
                table: "ApiCredentials");
        }
    }
}
