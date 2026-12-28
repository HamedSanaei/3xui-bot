using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Adminbot.Migrations
{
    /// <summary>Adds delivery barriers to users.db and quarantines only legacy global attempts lacking a send boundary.</summary>
    /// <remarks>A broadcast is unique by management Telegram bot, chat and original confirmation message.
    /// Pages have an actual cascading FK to their run; customer and bot ids are routing snapshots, not ledger links.
    /// Daily keys isolate Tehran date, bot, owner and client. Only completed jobs and past-day receipts can age out.</remarks>
    public partial class AddBackgroundDelivery : Migration
    {
        /// <summary>Creates indexed pending cursors, private recipient pages and daily time-reminder keys.</summary>
        /// <param name="migrationBuilder">EF operation builder for the users database; no credential database changes.</param>
        /// <remarks>All new tables start empty. Previous global processing and failure states could follow
        /// either rendering or an ambiguous Telegram send. Keep the evidence and require review instead of replay.
        /// Never change acknowledged rows, pending reports, tenant schedules, provider records or wallets.</remarks>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Previous global dispatch had no durable transition between rendering and sending. Preserve
            // every original diagnostic and deadline, but do not let a lease expiry trigger another photo.
            migrationBuilder.Sql("""
                UPDATE "UsageReportDispatches"
                SET "Status" = 'delivery_uncertain'
                WHERE "ReportKey" GLOB 'weekly:*' AND "Status" IN ('processing', 'failed')
                """);

            migrationBuilder.CreateTable(
                name: "BroadcastJobs",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    OriginMessageId = table.Column<int>(type: "INTEGER", nullable: false),
                    StatusIdentity = table.Column<long>(type: "INTEGER", nullable: false),
                    SenderIdentity = table.Column<long>(type: "INTEGER", nullable: false),
                    Text = table.Column<string>(type: "TEXT", nullable: true),
                    SourceChat = table.Column<string>(type: "TEXT", nullable: true),
                    SourceMessageId = table.Column<int>(type: "INTEGER", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    SendStartedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    NotBeforeUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    PositionRetries = table.Column<int>(type: "INTEGER", nullable: false),
                    Uncertain = table.Column<int>(type: "INTEGER", nullable: false),
                    SummaryUncertain = table.Column<bool>(type: "INTEGER", nullable: false),
                    AdminChatId = table.Column<long>(type: "INTEGER", nullable: false),
                    StatusMessageId = table.Column<int>(type: "INTEGER", nullable: false),
                    RequestedByTelegramUserId = table.Column<long>(type: "INTEGER", nullable: false),
                    Total = table.Column<int>(type: "INTEGER", nullable: false),
                    Processed = table.Column<int>(type: "INTEGER", nullable: false),
                    Sent = table.Column<int>(type: "INTEGER", nullable: false),
                    Blocked = table.Column<int>(type: "INTEGER", nullable: false),
                    Failed = table.Column<int>(type: "INTEGER", nullable: false),
                    RetryAttempts = table.Column<int>(type: "INTEGER", nullable: false),
                    MarkdownFallbackSent = table.Column<int>(type: "INTEGER", nullable: false),
                    IsForward = table.Column<bool>(type: "INTEGER", nullable: false),
                    StatusBotId = table.Column<string>(type: "TEXT", nullable: false),
                    SenderBotId = table.Column<string>(type: "TEXT", nullable: false),
                    LastErrorCode = table.Column<int>(type: "INTEGER", nullable: false),
                    LastError = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CompletedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BroadcastJobs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DailyReminderReceipts",
                columns: table => new
                {
                    IranDay = table.Column<int>(type: "INTEGER", nullable: false),
                    BotId = table.Column<string>(type: "TEXT", nullable: false),
                    UserId = table.Column<long>(type: "INTEGER", nullable: false),
                    ClientId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DailyReminderReceipts", x => new { x.IranDay, x.BotId, x.UserId, x.ClientId });
                });

            migrationBuilder.CreateTable(
                name: "BroadcastPages",
                columns: table => new
                {
                    JobId = table.Column<string>(type: "TEXT", nullable: false),
                    Page = table.Column<int>(type: "INTEGER", nullable: false),
                    Addresses = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BroadcastPages", x => new { x.JobId, x.Page });
                    table.ForeignKey(
                        name: "FK_BroadcastPages_BroadcastJobs_JobId",
                        column: x => x.JobId,
                        principalTable: "BroadcastJobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BroadcastJobs_CompletedAtUtc_NotBeforeUtc",
                table: "BroadcastJobs",
                columns: new[] { "CompletedAtUtc", "NotBeforeUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_BroadcastJobs_SenderIdentity_CompletedAtUtc_CreatedAtUtc",
                table: "BroadcastJobs",
                columns: new[] { "SenderIdentity", "CompletedAtUtc", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_BroadcastJobs_StatusIdentity_AdminChatId_OriginMessageId",
                table: "BroadcastJobs",
                columns: new[] { "StatusIdentity", "AdminChatId", "OriginMessageId" },
                unique: true);
        }

        /// <summary>Drops only background delivery metadata, deleting child pages first.</summary>
        /// <param name="migrationBuilder">Explicit rollback builder; never invoke during an automated application rollback.</param>
        /// <remarks>Drain outstanding sends and archive evidence first. Downgrading the schema destroys duplicate suppression.</remarks>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BroadcastPages");

            migrationBuilder.DropTable(
                name: "DailyReminderReceipts");

            migrationBuilder.DropTable(
                name: "BroadcastJobs");
        }
    }
}
