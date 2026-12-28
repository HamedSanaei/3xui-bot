namespace Adminbot.Domain.Wallets;

/// <summary>One authorized, idempotent change to a global Telegram wallet, independent of its entry point.</summary>
/// <param name="TelegramUserId">Positive Telegram ID of the beneficiary or payer, never the bot ID.</param>
/// <param name="AmountToman">Signed whole toman: credit positive, debit negative. Zero and Int64.MinValue are invalid.</param>
/// <param name="OperationKey">Stable non-secret business key, globally unique and at most 240 characters.</param>
/// <param name="BotId">Explicit origin bot ID or a captured legacy origin; does not partition the global balance.</param>
/// <param name="RequireFunds">True only for a debit conditional on a sufficient persisted balance.</param>
/// <param name="BindOrigin">True when the caller explicitly supplied the required bot identity rather than an ambient default.</param>
/// <param name="Approval">Original credit authority: official, partial or provisional.</param>
/// <param name="AdministratorId">Positive authorizing Telegram user ID for provisional credits, otherwise absent.</param>
/// <param name="InboxSequence">Optional internal inbox sequence, for correlation only and never for deduplication.</param>
/// <remarks>A receipt is the durable outcome. Neither a new update ID nor a later provider confirmation replaces its authority.</remarks>
public sealed record WalletPosting(long TelegramUserId, long AmountToman, string OperationKey, string? BotId,
    bool RequireFunds, bool BindOrigin, string Approval, long? AdministratorId, long? InboxSequence)
{
    /// <summary>Rejects malformed journal requests before a writer transaction is opened.</summary>
    /// <exception cref="ArgumentException">Identity, business key, sign, scope or approval evidence is invalid.</exception>
    /// <remarks>Admission rules for a purchase, campaign, refund or admin adjustment belong to the caller.</remarks>
    /// <example><code>posting.Validate();</code></example>
    public void Validate()
    {
        if (TelegramUserId <= 0 || AmountToman is 0 or long.MinValue ||
            string.IsNullOrWhiteSpace(OperationKey) || OperationKey.Length > 240)
            throw new ArgumentException("A positive Telegram user id, nonzero amount, and stable operation key are required.");
        if (RequireFunds && (AmountToman >= 0 || !BindOrigin || string.IsNullOrWhiteSpace(BotId)))
            throw new ArgumentException("A conditional debit requires a negative amount and an identified origin.");
        if (Approval is not ("official" or "provisional" or "partial") ||
            (Approval == "provisional" && AdministratorId is not > 0) ||
            (Approval != "official" && AmountToman < 0))
            throw new ArgumentException("Wallet approval evidence is invalid.");
    }

    /// <summary>Returns the original outcome of a replay or computes a receipt under the database writer lock.</summary>
    /// <param name="existing">Detached receipt read by operation key inside the transaction, or null on first use.</param>
    /// <param name="balanceToman">Current signed whole-toman balance; null for a missing profile or a replay.</param>
    /// <param name="nowUtc">UTC time captured for this attempt, ignored for an existing receipt.</param>
    /// <returns>The original receipt, a new uncommitted receipt, or null when the payer or required funds are missing.</returns>
    /// <remarks>Call after validation. The adapter commits a new receipt and the resulting balance together.
    /// Legacy debt-enabled effects may cross zero. A replay never rechecks today's balance or changes the approval.</remarks>
    /// <exception cref="InvalidOperationException">A key was reused with different evidence or its receipt is inconsistent.</exception>
    /// <exception cref="OverflowException">The signed result is outside the wallet range; no balance may be written.</exception>
    /// <example><code>var outcome = posting.Decide(storedReceipt, balance, utcNow);</code></example>
    public WalletOperation? Decide(WalletOperation? existing, long? balanceToman, DateTime nowUtc)
    {
        if (existing != null)
        {
            if (existing.OperationKey != OperationKey || existing.TelegramUserId != TelegramUserId ||
                existing.AmountToman != AmountToman || (BindOrigin && existing.BotId != BotId) ||
                (decimal)existing.BeforeBalance + AmountToman != existing.AfterBalance)
                throw new InvalidOperationException("Wallet operation key conflicts with its committed financial parameters.");
            return existing;
        }

        if (balanceToman is not long before || (RequireFunds && before < -AmountToman))
            return null;

        return new WalletOperation
        {
            OperationKey = OperationKey, TelegramUserId = TelegramUserId, AmountToman = AmountToman,
            BeforeBalance = before, AfterBalance = checked(before + AmountToman), BotId = BotId,
            ApprovalKind = Approval, ApprovedByTelegramUserId = AdministratorId,
            CreatedAtUtc = nowUtc, InboxSequence = InboxSequence
        };
    }
}
