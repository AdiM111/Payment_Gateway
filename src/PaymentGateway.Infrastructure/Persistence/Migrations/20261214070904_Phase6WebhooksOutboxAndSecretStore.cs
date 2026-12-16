using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaymentGateway.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase6WebhooksOutboxAndSecretStore : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WebhookDeliveries_OutboxMessageId_EndpointId",
                table: "WebhookDeliveries");

            migrationBuilder.DropIndex(
                name: "IX_OutboxMessages_Status_CreatedAtUtc",
                table: "OutboxMessages");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LockedUntilUtc",
                table: "WebhookDeliveries",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LockedUntilUtc",
                table: "OutboxMessages",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NextAttemptAtUtc",
                table: "OutboxMessages",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ManagedWebhookSecrets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SecretReference = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    MerchantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EncryptedCurrentSecret = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false),
                    EncryptedPreviousSecret = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true),
                    PreviousSecretExpiresAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RotatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ManagedWebhookSecrets", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "UX_WebhookDeliveries_OutboxMessageId_EndpointId",
                table: "WebhookDeliveries",
                columns: new[] { "OutboxMessageId", "MerchantWebhookEndpointId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessages_Status_NextAttempt_CreatedAtUtc",
                table: "OutboxMessages",
                columns: new[] { "Status", "NextAttemptAtUtc", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "UX_ManagedWebhookSecrets_SecretReference",
                table: "ManagedWebhookSecrets",
                column: "SecretReference",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ManagedWebhookSecrets");

            migrationBuilder.DropIndex(
                name: "UX_WebhookDeliveries_OutboxMessageId_EndpointId",
                table: "WebhookDeliveries");

            migrationBuilder.DropIndex(
                name: "IX_OutboxMessages_Status_NextAttempt_CreatedAtUtc",
                table: "OutboxMessages");

            migrationBuilder.DropColumn(
                name: "LockedUntilUtc",
                table: "WebhookDeliveries");

            migrationBuilder.DropColumn(
                name: "LockedUntilUtc",
                table: "OutboxMessages");

            migrationBuilder.DropColumn(
                name: "NextAttemptAtUtc",
                table: "OutboxMessages");

            migrationBuilder.CreateIndex(
                name: "IX_WebhookDeliveries_OutboxMessageId_EndpointId",
                table: "WebhookDeliveries",
                columns: new[] { "OutboxMessageId", "MerchantWebhookEndpointId" });

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessages_Status_CreatedAtUtc",
                table: "OutboxMessages",
                columns: new[] { "Status", "CreatedAtUtc" });
        }
    }
}
