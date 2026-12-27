using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Adminbot.Migrations;

/// <summary>Adds an independent, retained receipt per bot, Telegram user and product version without historical sends.</summary>
/// <remarks>The composite primary key also supports downgrade checks. No FK, financial write or backfill is needed.
/// Binary rollback keeps this additive table intact. Removing it loses notice history.</remarks>
[DbContext(typeof(UserDbContext))]
[Migration("20261227000000_AddReleaseNoticeReceipts")]
public sealed class AddReleaseNoticeReceipts : Migration
{
    /// <summary>Creates only the empty delivery journal, never a list of recipients.</summary>
    /// <param name="migrationBuilder">Required EF schema builder for users.db, not the credentials database.</param>
    /// <remarks>BotId identifies an internal storefront; TelegramUserId identifies a sender within that storefront.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.CreateTable(
            name: "ReleaseNoticeReceipts",
            columns: table => new
            {
                BotId = table.Column<string>(type: "TEXT", nullable: false),
                TelegramUserId = table.Column<long>(type: "INTEGER", nullable: false),
                VersionKey = table.Column<string>(type: "TEXT", nullable: false),
                Status = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_ReleaseNoticeReceipts",
                x => new { x.BotId, x.TelegramUserId, x.VersionKey }));

    /// <summary>Removes receipts only during an explicit schema downgrade.</summary>
    /// <param name="migrationBuilder">Required EF migration builder for users.db.</param>
    /// <remarks>Never execute as part of binary rollback; automatic announcements could repeat.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("ReleaseNoticeReceipts");
}
