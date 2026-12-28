using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Adminbot.Migrations
{
    /// <summary>Adds order and item evidence for new owned confirmations without reinterpreting existing panel or wallet receipts.</summary>
    /// <remarks>Global order keys retain their bot prefix. The owner index supports per-buyer investigation. Positions reference
    /// the parent by a restrictive foreign key, and creation operations remain logical links for slots never attempted.
    /// Retain these rows as financial evidence; no backfill, external call or startup settlement is authorized.</remarks>
    [DbContext(typeof(UserDbContext))]
    [Migration("20261227235005_AddOwnedPurchaseOrders")]
    public sealed class AddOwnedPurchaseOrders : Migration
    {
        /// <summary>Creates two empty users.db tables and a buyer-history index.</summary>
        /// <param name="migrationBuilder">EF builder for the users database only.</param>
        /// <remarks>Existing orders, creation keys and wallet records are not modified.</remarks>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OwnedPurchaseOrders",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    BotId = table.Column<string>(type: "TEXT", nullable: false),
                    BuyerId = table.Column<long>(type: "INTEGER", nullable: false),
                    ChatId = table.Column<long>(type: "INTEGER", nullable: false),
                    PanelKey = table.Column<string>(type: "TEXT", nullable: false),
                    SiteWallet = table.Column<bool>(type: "INTEGER", nullable: false),
                    ServiceKey = table.Column<string>(type: "TEXT", nullable: false),
                    ServiceName = table.Column<string>(type: "TEXT", nullable: false),
                    PlanKey = table.Column<string>(type: "TEXT", nullable: false),
                    IsUnlimited = table.Column<bool>(type: "INTEGER", nullable: false),
                    TrafficGb = table.Column<int>(type: "INTEGER", nullable: false),
                    TrafficBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    DurationDays = table.Column<int>(type: "INTEGER", nullable: false),
                    Quantity = table.Column<int>(type: "INTEGER", nullable: false),
                    UnitToman = table.Column<long>(type: "INTEGER", nullable: false),
                    AcceptedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    SealedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    FundedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    SettledAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    StoppedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OwnedPurchaseOrders", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OwnedPurchaseItems",
                columns: table => new
                {
                    OrderId = table.Column<string>(type: "TEXT", nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false),
                    Result = table.Column<int>(type: "INTEGER", nullable: false),
                    SendStartedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    MessageId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OwnedPurchaseItems", x => new { x.OrderId, x.Position });
                    table.ForeignKey(
                        name: "FK_OwnedPurchaseItems_OwnedPurchaseOrders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "OwnedPurchaseOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OwnedPurchaseOrders_BotId_BuyerId_AcceptedAtUtc",
                table: "OwnedPurchaseOrders",
                columns: new[] { "BotId", "BuyerId", "AcceptedAtUtc" });
        }

        /// <summary>Removes the additive tables in reverse relationship order for an unused installation.</summary>
        /// <param name="migrationBuilder">EF builder for an isolated users database with no admitted orders.</param>
        /// <remarks>Do not downgrade a database containing sales: this would discard settlement and delivery evidence.</remarks>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OwnedPurchaseItems");

            migrationBuilder.DropTable(
                name: "OwnedPurchaseOrders");
        }
    }
}
