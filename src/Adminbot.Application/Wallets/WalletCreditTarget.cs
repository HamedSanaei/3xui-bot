using System.Globalization;
using Adminbot.Domain;
using Adminbot.Domain.Payments;
using Adminbot.Domain.Wallets;

namespace Adminbot.Application.Wallets;

/// <summary>Immutable owner and quote information from a single provider payment at the recovery boundary.</summary>
/// <param name="Provider">Canonical lower-case provider used in the original credit key, including historical zibal.</param>
/// <param name="PaymentId">Positive internal users database row ID, not the provider's external invoice reference.</param>
/// <param name="TelegramUserId">Global Telegram wallet beneficiary saved on the payment.</param>
/// <param name="BotId">Internal runtime origin bot, never inferred from a worker's ambient identity.</param>
/// <param name="PrincipalToman">Accepted whole-toman credit before fees or independent gifts.</param>
/// <param name="Purpose">Original payment purpose; only supported pre-tenant rows allow an empty purpose.</param>
/// <param name="TenantOrderId">Optional direct-sale order reference, disqualifying the row from wallet credit.</param>
/// <remarks>This is a projection of a payment, not a second authority to credit it. Receipts are never recreated here.</remarks>
public sealed record WalletCreditTarget(string Provider, int PaymentId, long TelegramUserId, string? BotId,
    long PrincipalToman, string? Purpose, int? TenantOrderId)
{
    /// <summary>Parses only canonical principal keys, excluding gifts, referrals and malformed payment receipts.</summary>
    /// <param name="key">Global receipt key from the wallet journal, never an external user-supplied value.</param>
    /// <returns>Canonical provider and positive local row ID. Not evidence of settlement by itself.</returns>
    /// <exception cref="InvalidOperationException">The key is unsupported or not a principal credit.</exception>
    /// <remarks>Rejects alternate spellings such as zero-padded IDs that could create a second projection for a single invoice.</remarks>
    /// <example><code>var (provider, id) = WalletCreditTarget.Parse("payment:atlaspay:7:credit");</code></example>
    public static (string Provider, int PaymentId) Parse(string key)
    {
        var parts = key.Split(':');
        if (parts is not ["payment", "atlaspay" or "hooshpay" or "tetraminator" or "uniquepay" or "nowpayments" or "zibal", _, "credit"] ||
            !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
            id <= 0 || parts[2][0] == '0')
            throw new InvalidOperationException("Unsupported payment receipt key; manual review required.");
        return (parts[1], id);
    }

    /// <summary>Rejects unrelated or inconsistent financial evidence before writing any projection.</summary>
    /// <param name="receipt">Original signed receipt, required and detached from the credentials transaction.</param>
    /// <remarks>Partial crypto payments use their actual credit, not the original full quote. A provisional credit
    /// still needs an administrator. Neither type can grant an unconfirmed gift or referral reward.</remarks>
    /// <exception cref="InvalidOperationException">The receipt and payment do not prove the same wallet credit.</exception>
    /// <example><code>target.RequireMatch(receipt);</code></example>
    public void RequireMatch(WalletOperation receipt)
    {
        RequireAuthority(receipt.ApprovalKind, receipt.AmountToman, receipt.ApprovedByTelegramUserId);
        if (receipt.TelegramUserId != TelegramUserId || receipt.BotId != BotId ||
            Parse(receipt.OperationKey) != (Provider, PaymentId) ||
            (decimal)receipt.BeforeBalance + receipt.AmountToman != receipt.AfterBalance)
            throw new InvalidOperationException("Committed receipt does not match its wallet credit; manual review required.");
    }

    /// <summary>Builds the single allowed positive global-wallet posting from a verified local payment, excluding fees.</summary>
    /// <param name="inboxSequence">Optional durable Telegram inbox sequence; null for a webhook or scanner without an update.</param>
    /// <param name="administrator">Positive authorized Telegram administrator ID for provisional credit only.</param>
    /// <param name="partialToman">Optional verified crypto underpayment converted to positive whole toman, at most the original principal.</param>
    /// <returns>A side-effect-free origin-bound command, sharing one stable receipt key across authoritative and provisional attempts.</returns>
    /// <remarks>Caller verifies the provider or administrator first. A direct tenant order cannot become an owned or tenant wallet top-up.
    /// Posting this command never includes a referral reward, merchant fee or campaign bonus.</remarks>
    /// <exception cref="InvalidOperationException">The local payment cannot authorize this approval type, amount or wallet.</exception>
    /// <example><code>var posting = target.CreatePosting(inboxSequence);</code></example>
    public WalletPosting CreatePosting(long? inboxSequence, long? administrator = null, long? partialToman = null)
    {
        var amount = partialToman ?? PrincipalToman;
        var approval = partialToman.HasValue ? "partial" : administrator.HasValue ? "provisional" : "official";
        RequireAuthority(approval, amount, administrator);
        var key = FormattableString.Invariant($"payment:{Provider}:{PaymentId}:credit");
        if (Parse(key) != (Provider, PaymentId))
            throw new InvalidOperationException("Invalid payment journal key.");
        return new WalletPosting(TelegramUserId, amount, key, BotId, RequireFunds: false, BindOrigin: true,
            approval, administrator, inboxSequence);
    }

    /// <summary>Applies the same financial evidence checks before the first credit and after a cross-store interruption.</summary>
    /// <param name="approval">Exact persisted approval label, or null for incomplete evidence.</param>
    /// <param name="amount">Proposed or committed credit in whole toman, excluding any provider fee.</param>
    /// <param name="administrator">Positive Telegram approver for provisional credits; otherwise absent.</param>
    /// <exception cref="InvalidOperationException">The target is not an eligible wallet principal.</exception>
    /// <remarks>Only providers predating explicit purpose support historical blank purposes. No ledger or balance is written.</remarks>
    private void RequireAuthority(string? approval, long amount, long? administrator)
    {
        var legacyPurpose = Provider is "hooshpay" or "tetraminator" or "uniquepay" or "zibal";
        var approvalMatches = approval switch
        {
            "official" => !administrator.HasValue && amount == PrincipalToman,
            "partial" => Provider == "nowpayments" && !administrator.HasValue && amount <= PrincipalToman,
            "provisional" => Provider is "hooshpay" or "tetraminator" or "uniquepay" or "atlaspay"
                && administrator > 0 && amount == PrincipalToman,
            _ => false
        };
        if (!approvalMatches || PrincipalToman <= 0 || amount <= 0 || TelegramUserId <= 0 ||
            string.IsNullOrWhiteSpace(BotId) || TenantOrderId.HasValue ||
            !PaymentPurposePolicy.CanSettleAsWalletCharge(Purpose, legacyPurpose))
            throw new InvalidOperationException("Payment cannot authorize this wallet credit.");
    }
}
