using Adminbot.Application.Renewals;
using Adminbot.Domain;
using Adminbot.Domain.Logging;
using Adminbot.Utils;
using Telegram.Bot;
using System.Net;

namespace Adminbot.Services.Renewals;

/// <summary>Completes an applied owned renewal outside the menu. Has no panel writer or purchase-session dependency.</summary>
/// <param name="settlement">Shared receipt-backed use case used by the direct response and recovery paths.</param>
/// <param name="operations">Journal claiming at most one success report for the precise operation.</param>
/// <param name="credentials">Read-only lookup of the original payer profile, not the account owner.</param>
/// <param name="logger">Payment-channel logger; raw provider responses are forbidden.</param>
public sealed class OwnedRenewalRecovery(SettleOwnedRenewal settlement, XuiV3RenewalOperationStore operations,
    CredentialsStore credentials, ILogger<OwnedRenewalRecovery> logger)
{
    /// <summary>Finishes a single original debit and sends the best-effort owned recovery notice.</summary>
    /// <param name="client">Active Telegram client of the originating owned bot restored by the router.</param>
    /// <param name="operation">Applied non-tenant renewal with immutable payer, price and funding source.</param>
    /// <param name="token">Application stopping token for the journal and notification.</param>
    /// <returns>True only when settlement is durable; false on an active claim or required review.</returns>
    /// <remarks>The durable success marker precedes Telegram. Neither delivery failure nor restart authorizes
    /// a new debit, activation, reset or panel update. The payer's bot-scoped session is not read or cleared.</remarks>
    /// <example><code>await recovery.ExecuteAsync(botClient, operation, stoppingToken);</code></example>
    public async Task<bool> ExecuteAsync(ITelegramBotClient client, XuiV3RenewalOperation operation, CancellationToken token)
    {
        using var timing = XuiOperationTiming.Start();
        var payer = await credentials.GetUserStatusWithId(operation.TelegramUserId);
        if (payer == null)
            return false;
        var result = await settlement.ExecuteAsync(operation.OperationKey, BotContextAccessor.CurrentBotId,
            operation.TelegramUserId, token);
        if (result.InProgress || result.ManualReview)
            return false;
        if (result.Receipt is not { } receipt || !await operations.MarkSuccessLogSentAsync(operation, token))
            return true;

        var source = receipt.Site ? "کیف پول سایت گذرگاه" : "کیف پول ربات";
        var days = operation.AddedDurationDays <= 0 ? "نامحدود" : $"{operation.AddedDurationDays} روز";
        logger.LogPayment(string.Join("\n",
            "تمدید اکانت نسخه ۳ (بازیابی خودکار)",
            TelegramUserLinkFormatter.HtmlSummary(payer),
            $"BotId: <code>{WebUtility.HtmlEncode(operation.BotId)}</code>",
            $"مبلغ <code>{operation.PriceToman.FormatCurrency()}</code>",
            $"موجودی قبل از خرید <code>{receipt.BeforeBalance.FormatCurrency()}</code>",
            $"موجودی پس از خرید <code>{receipt.AfterBalance.FormatCurrency()}</code>",
            $"کیف پول پرداخت <code>{source}</code>",
            $"نام اکانت <code>{WebUtility.HtmlEncode(operation.TargetEmail)}</code>",
            $"حجم اضافه <code>{operation.AddedTrafficGb} GB</code>",
            $"زمان اضافه <code>{days}</code>",
            XuiOperationTiming.BuildHtmlLines(timing.Snapshot())));
        try
        {
            await client.SendMessage(operation.TelegramUserId,
                "✅ نتیجه تمدید بررسی شد؛ تمدید در پنل اعمال شده بود و تسویه آن با موفقیت تکمیل شد.",
                cancellationToken: token);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            logger.LogWarning("Recovered renewal notification failed. renewalOperationId={OperationId}, errorType={ErrorType}",
                operation.OperationId, ex.GetType().Name);
        }
        return true;
    }
}
