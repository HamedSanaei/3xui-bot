namespace Adminbot.Domain;

/// <summary>Prices one owned-bot charge offer and binds it to the original receipt independently of the host.</summary>
/// <remarks>Evaluating a promise never grants funds. The worker uses a separate key only after matching the signed principal.</remarks>
public static class ChargeBonusPolicy
{
    /// <summary>Reads a campaign offer without freezing an invoice or giving credit.</summary>
    /// <param name="settings">Global users.db settings; a missing row is equivalent to a paused campaign.</param>
    /// <param name="principal">Positive proposed wallet principal in whole toman; gateway fees are excluded.</param>
    /// <returns>Frozen-name/rate/amount values when valid, otherwise a zero-bonus preview.</returns>
    /// <remarks>Decimal arithmetic avoids long overflow during multiplication and floors fractions to whole toman.</remarks>
    /// <example><code>var preview = ChargeBonusPolicy.Quote(settings, 100_000);</code></example>
    public static WalletChargeBonus Quote(WalletChargeCampaign? settings, long principal)
    {
        var result = new WalletChargeBonus { PrincipalToman = principal, Name = string.Empty };
        if (settings is not { Enabled: true, Percent: >= 1 and <= 100 } ||
            string.IsNullOrWhiteSpace(settings.Name) || principal <= 0)
            return result;
        var bonus = ReferralPolicy.CalculatePercentageReward(principal, settings.Percent);
        if (bonus <= 0 || principal > long.MaxValue - bonus)
            return result;
        result.Name = settings.Name;
        result.Percent = settings.Percent;
        result.BonusToman = bonus;
        return result;
    }

    /// <summary>Validates a principal receipt against every immutable wallet identity and its approval kind.</summary>
    /// <param name="bonus">Required persisted positive promise.</param>
    /// <param name="receipt">Committed principal receipt, possibly absent.</param>
    /// <param name="botId">Expected exact internal owned origin.</param>
    /// <param name="confirmedProvisional">Whether this exact provisional payment received recorded official confirmation.</param>
    /// <returns>True only for the original exact charge with official or explicitly confirmed provisional authority.</returns>
    /// <remarks>Receipt approval cannot be inferred from a notification, an invoice total or a current wallet balance.</remarks>
    /// <example><code>if (ChargeBonusPolicy.MatchesPrincipal(promise, receipt, botId, false)) Schedule(promise);</code></example>
    public static bool MatchesPrincipal(WalletChargeBonus bonus, WalletOperation? receipt, string botId, bool confirmedProvisional) =>
        receipt != null && bonus.BotId == botId && receipt.BotId == botId &&
        receipt.OperationKey == $"payment:{bonus.Provider}:{bonus.PaymentId}:credit" &&
        receipt.TelegramUserId == bonus.TelegramUserId && receipt.AmountToman == bonus.PrincipalToman &&
        receipt.ApprovalKind == (confirmedProvisional ? "provisional" : "official");
}
