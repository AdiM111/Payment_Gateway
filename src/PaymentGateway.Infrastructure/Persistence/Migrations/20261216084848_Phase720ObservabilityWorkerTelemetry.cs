using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaymentGateway.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase720ObservabilityWorkerTelemetry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "LastCycleDurationMs",
                table: "WorkerHeartbeats",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SuccessfulCycleCount",
                table: "WorkerHeartbeats",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "TotalDurationMs",
                table: "WorkerHeartbeats",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastCycleDurationMs",
                table: "WorkerHeartbeats");

            migrationBuilder.DropColumn(
                name: "SuccessfulCycleCount",
                table: "WorkerHeartbeats");

            migrationBuilder.DropColumn(
                name: "TotalDurationMs",
                table: "WorkerHeartbeats");
        }
    }
}
