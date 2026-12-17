using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaymentGateway.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase720DashboardAggregationIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_Refunds_CreatedAtUtc_Status",
                table: "Refunds",
                columns: new[] { "CreatedAtUtc", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_Payments_CreatedAtUtc_Status",
                table: "Payments",
                columns: new[] { "CreatedAtUtc", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentAttempts_StartedAtUtc_Status",
                table: "PaymentAttempts",
                columns: new[] { "StartedAtUtc", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Refunds_CreatedAtUtc_Status",
                table: "Refunds");

            migrationBuilder.DropIndex(
                name: "IX_Payments_CreatedAtUtc_Status",
                table: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_PaymentAttempts_StartedAtUtc_Status",
                table: "PaymentAttempts");
        }
    }
}
