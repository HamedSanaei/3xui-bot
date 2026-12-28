using Adminbot.Domain.Pricing;

namespace Adminbot.Domain.Orders;

/// <summary>Immutable accepted terms and durable milestones for one owned-bot account sale, including single-account sales.</summary>
/// <remarks>The order belongs to the authenticated bot and buyer, not to a provider payment or a tenant owner.
/// Whole-toman unit prices already include the accepted role and discounts. The actual debit is the sealed subtotal.
/// Only a new explicit confirmation may reserve an order. Retain it with its receipts, including failed or uncertain items.</remarks>
public sealed class OwnedPurchaseOrder
{
    /// <summary>Existing global purchase:bot:session business key; retained in panel, ledger and site references.</summary>
    public required string Id { get; init; }
    /// <summary>Internal owned-bot identifier, not Telegram's numeric bot ID.</summary>
    public required string BotId { get; init; }
    /// <summary>Positive Telegram identity of both the payer and owner of all created accounts.</summary>
    public long BuyerId { get; init; }
    /// <summary>Original private delivery chat; a different chat cannot recover credentials.</summary>
    public long ChatId { get; init; }
    /// <summary>Opaque panel identity used by the existing creation journal, never a credential.</summary>
    public required string PanelKey { get; init; }
    /// <summary>True for the site wallet. An uncertain site debit never enables a bot wallet debit.</summary>
    public bool SiteWallet { get; init; }
    /// <summary>Service category key from the accepted owned catalog.</summary>
    public required string ServiceKey { get; init; }
    /// <summary>Display name at admission, used for consistent receipts after catalog changes.</summary>
    public required string ServiceName { get; init; }
    /// <summary>Accepted duration or unlimited-plan key, including custom day selections.</summary>
    public required string PlanKey { get; init; }
    /// <summary>True for first-connection fair-usage plans.</summary>
    public bool IsUnlimited { get; init; }
    /// <summary>Accepted quota in whole GB for display.</summary>
    public int TrafficGb { get; init; }
    /// <summary>Exact XUI byte limit per account.</summary>
    public long TrafficBytes { get; init; }
    /// <summary>Plan duration in days, or zero for unbounded time.</summary>
    public int DurationDays { get; init; }
    /// <summary>Number of accounts requested, between one and the inclusive bulk limit.</summary>
    public int Quantity { get; init; }
    /// <summary>Accepted price per item in whole toman; no re-pricing on recovery.</summary>
    public long UnitToman { get; init; }
    /// <summary>UTC time the unique confirmation and funding source were committed, before any mutation.</summary>
    public DateTime AcceptedAtUtc { get; init; }
    /// <summary>UTC freeze of creation evidence. Later read-backs cannot enlarge an existing wallet debit.</summary>
    public DateTime? SealedAtUtc { get; set; }
    /// <summary>UTC time a matching source receipt was observed; separate from ledger projection.</summary>
    public DateTime? FundedAtUtc { get; set; }
    /// <summary>UTC completion of the ledger projection, or of proven site funding without a local debit.</summary>
    public DateTime? SettledAtUtc { get; set; }
    /// <summary>UTC stop before a definitive, pre-debit site failure is compensated. Never automatically replay compensation.</summary>
    public DateTime? StoppedAtUtc { get; set; }
    /// <summary>One row per requested item, including the unattempted tail. No client payloads are duplicated.</summary>
    public List<OwnedPurchaseItem> Items { get; init; } = [];

    /// <summary>Checks the live bot, buyer, destination chat, panel and funding source before reusing an order.</summary>
    /// <param name="botId">Internal identifier of the current authenticated owned bot.</param>
    /// <param name="buyerId">Telegram sender ID from the authorized update.</param>
    /// <param name="chatId">Numeric destination of the current confirmation.</param>
    /// <param name="panelKey">Required panel identity derived from the configured server.</param>
    /// <param name="siteWallet">Whether the customer selected site funding in this interaction.</param>
    /// <returns>True only for an exact match to all original identities and an order that was not stopped.</returns>
    /// <remarks>Dispatch with the stored terms only after this check. Matching a buyer across bots or panels cannot transfer a claim.</remarks>
    /// <example><code>if (!order.CanResume(bot, buyer, chat, panelKey, useSite)) return;</code></example>
    public bool CanResume(string botId, long buyerId, long chatId, string panelKey, bool siteWallet) =>
        StoppedAtUtc is null && BotId == botId && BuyerId == buyerId && ChatId == chatId &&
        PanelKey == panelKey && SiteWallet == siteWallet;

    /// <summary>Gets the existing debit identity without changing the historical repeated purchase prefix.</summary>
    public string DebitKey => SiteWallet ? $"site:{BuyerId}:xui-v3-bulk:{Id}" : $"purchase:{Id}:debit";

    /// <summary>Validates an order for a debit or receipt projection, independently of current wallet funds.</summary>
    /// <returns>Nonnegative whole toman for at least one applied position, including zero-priced promotions.</returns>
    /// <exception cref="InvalidOperationException">Nothing was applied, evidence conflicts or funding stopped.</exception>
    /// <exception cref="OverflowException">The accepted subtotal exceeds a signed 64-bit balance.</exception>
    /// <remarks>Only the projection-only recovery path may act with a prior receipt. A refused site sale stays stopped.</remarks>
    /// <example><code>var expected = order.PayableSubtotal();</code></example>
    public long PayableSubtotal()
    {
        var amount = ProvenSubtotal();
        if (StoppedAtUtc.HasValue || (SettledAtUtc.HasValue && !FundedAtUtc.HasValue) ||
            !Items.Any(x => x.Result == PurchaseItemResult.Applied))
            throw new InvalidOperationException("Purchase has no payable evidence.");
        return amount;
    }

    /// <summary>Calculates the immutable signed-receipt magnitude from the ordered, proven prefix.</summary>
    /// <returns>Nonnegative whole toman. Zero means no charge, never a credit.</returns>
    /// <exception cref="InvalidOperationException">The evidence is incomplete, noncontiguous, contradictory or not sealed.</exception>
    /// <exception cref="OverflowException">The accepted price cannot be represented for the proven quantity.</exception>
    /// <remarks>Uncertain, refused and never-attempted items cannot be charged automatically, even if the panel changes later.</remarks>
    /// <example><code>long debit = order.ProvenSubtotal();</code></example>
    public long ProvenSubtotal()
    {
        if (SealedAtUtc is null || Quantity is < 1 or > PurchaseBatch.MaximumQuantity ||
            Items.Count != Quantity || UnitToman < 0)
            throw new InvalidOperationException("Incomplete order evidence.");

        var completed = 0;
        var index = 0;
        foreach (var item in Items.OrderBy(x => x.Position))
        {
            if (item.OrderId != Id || item.Position != ++index ||
                (index > completed + 1 && item.Result != PurchaseItemResult.NotStarted) ||
                !Enum.IsDefined(item.Result))
                throw new InvalidOperationException("Contradictory purchase item evidence.");
            if (item.Result == PurchaseItemResult.Applied)
                completed++;
        }
        return PricePolicy.ForAccounts(UnitToman, completed);
    }
}
