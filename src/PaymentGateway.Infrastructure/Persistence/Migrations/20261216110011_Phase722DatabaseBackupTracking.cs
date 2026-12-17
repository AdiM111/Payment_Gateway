using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaymentGateway.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase722DatabaseBackupTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DatabaseBackupRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DatabaseName = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    BackupType = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    RecoveryModel = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    FilePath = table.Column<string>(type: "nvarchar(1024)", maxLength: 1024, nullable: false),
                    FileSizeBytes = table.Column<long>(type: "bigint", nullable: true),
                    IsCompressed = table.Column<bool>(type: "bit", nullable: false),
                    IsChecksumVerified = table.Column<bool>(type: "bit", nullable: false),
                    FirstLsn = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    LastLsn = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    CheckpointLsn = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    DatabaseBackupLsn = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    StartedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CompletedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    DurationMs = table.Column<long>(type: "bigint", nullable: true),
                    TriggeredBy = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    FailureSummary = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DatabaseBackupRecords", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DatabaseBackupRecords_StartedAtUtc",
                table: "DatabaseBackupRecords",
                column: "StartedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_DatabaseBackupRecords_Type_Status_StartedAtUtc",
                table: "DatabaseBackupRecords",
                columns: new[] { "BackupType", "Status", "StartedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DatabaseBackupRecords");
        }
    }
}
