using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Adminbot.Application.Payments;
using Adminbot.Domain.Logging;
using Adminbot.Domain.Payments;
using Adminbot.Utils;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;

namespace Adminbot.Domain;

/// <summary>Credits official AtlasPay wallet charges or explicitly approved provisional owned-wallet exceptions.</summary>
/// <remarks>
/// The immutable base amount in toman uses the same receipt key for official and super-admin provisional approval;
/// credentials.db receipts and users.db markers commit independently and a duplicate never adds another wallet credit.
/// Customer delivery is an outbox intent. Expired responses alone never authorize funds, tenant-origin wallet charges
/// cannot use the expired exception, and provisional credits never earn owned referral rewards.
/// </remarks>
public sealed partial class AtlasPaySettlementService
{
    private static readonly AsyncKeyedGate SettlementGate = new();
    private readonly UserDbContextFactory _factory;
    private readonly CredentialsStore _credentials;
    private readonly WalletLedgerService _ledger;
    private readonly ReferralService _referrals;
    private readonly TenantWalletOwnerTopUpMirrorService _ownerTopUpMirror;
    private readonly AppConfig _configuration;
    private readonly ILogger<AtlasPaySettlementService> _logger;

    /// <summary>Creates a scoped settlement service without retaining an EF context.</summary>
    /// <param name="factory">Factory for provider settlement rows and outbox intents in users.db.</param>
    /// <param name="credentials">Global wallet and immutable receipt authority in credentials.db.</param>
    /// <param name="ledger">Idempotent customer ledger writer.</param>
    /// <param name="referrals">Owned-only referral policy, which rejects immutable tenant origins.</param>
    /// <param name="configuration">Runtime configuration used to re-check configured super-admin authorization.</param>
    /// <param name="logger">Central financial audit logger.</param>
    /// <param name="ownerTopUpMirror">Optional idempotent tenant owner credit for a verified customer top-up from the original store; never used for a direct order.</param>
    public AtlasPaySettlementService(UserDbContextFactory factory, CredentialsStore credentials,
        WalletLedgerService ledger, ReferralService referrals, IConfiguration configuration,
        ILogger<AtlasPaySettlementService> logger,
        TenantWalletOwnerTopUpMirrorService ownerTopUpMirror = null)
    {
        _factory = factory;
        _credentials = credentials;
        _ledger = ledger;
        _referrals = referrals;
        _ownerTopUpMirror = ownerTopUpMirror;
        _configuration = configuration.Get<AppConfig>() ?? new AppConfig();
        _logger = logger;
    }

    /// <summary>Credits one officially verified wallet charge and preserves the originating bot for audit and notification.</summary>
    /// <param name="payment">Persisted local payment identity, reloaded under its invoice gate; null yields NotFound.</param>
    /// <param name="source">Non-secret caller category for financial audit, never a provider response body.</param>
    /// <param name="cancellationToken">Cancellation of independent database commits and referral reconciliation.</param>
    /// <returns>Applied with receipt balances, AlreadyAdded for a duplicate, or a non-applied validation result.</returns>
    /// <remarks>Only a verified paid wallet_charge can settle. Receipt and balance commit atomically in credentials.db;
    /// marker and notification commit separately in users.db. Repeated calls repair the ledger without another credit.
    /// The one combined customer confirmation includes the committed wallet receipt balance and explains that credit
    /// can buy or renew an account; funding alone does not activate it or change its status.
    /// Approval revocation does not block a previously created invoice's legitimate settlement.</remarks>
    /// <remarks>Tenant wallet top-ups use the shared receipt-backed customer/owner report and durable Sales Assistant
    /// notification after mirror credit; owned audit formatting and original financial operation keys remain unchanged.
    /// A matched owned campaign promise replaces the ordinary outbox with a combined receipt after the separate gift commits.</remarks>
    /// <example><code>var result = await service.ApplyOfficialPaymentAsync(payment, "webhook-inquiry", token);</code></example>
        /// <exception cref="InvalidOperationException">The verified amount, origin or approval conflicts with the wallet evidence.</exception>
    public async Task<NowPaymentsSettlementResult> ApplyOfficialPaymentAsync(AtlasPayPaymentInfo payment, string source,
        CancellationToken cancellationToken = default)
    {
        if (payment == null) return NowPaymentsSettlementResult.NotFound();
        using var lease = await SettlementGate.EnterAsync(payment.Id.ToString(CultureInfo.InvariantCulture), cancellationToken);
        try
        {
            var context = new UserWorkflowStore(_factory);
            var tracked = await context.ReadAsync(async db => await db.AtlasPayPaymentInfos.FirstOrDefaultAsync(x => x.Id == payment.Id, cancellationToken));
            if (tracked == null) return NowPaymentsSettlementResult.NotFound();
            if (!string.Equals(tracked.PaymentPurpose, TenantBotPaymentPurposes.WalletCharge, StringComparison.OrdinalIgnoreCase) ||
                !AtlasPayStatuses.IsSuccess(tracked.ProviderStatus) || tracked.RequiresManualDelivery || !tracked.PaidAtUtc.HasValue)
                return NowPaymentsSettlementResult.ProviderNotPaid();
            var user = await _credentials.GetUserStatusWithId(tracked.TelegramUserId);
            if (user == null) return NowPaymentsSettlementResult.UserNotFound();
            if (tracked.IsAddedToBalance)
            {
                if (tracked.IsProvisionallyApproved)
                {
                    await EnsureProvisionalLedgerAsync(
                        tracked,
                        tracked.BalanceBefore ?? user.AccountBalance - tracked.BaseAmountToman,
                        tracked.BalanceAfter ?? user.AccountBalance,
                        cancellationToken);
                }
                else
                {
                    await EnsureLedgerAsync(
                        tracked,
                        tracked.BalanceBefore ?? user.AccountBalance - tracked.BaseAmountToman,
                        tracked.BalanceAfter ?? user.AccountBalance,
                        cancellationToken);
                    await ProcessReferralAsync(tracked, cancellationToken);
                }
                if (_ownerTopUpMirror != null)
                    await _ownerTopUpMirror.EnsureAsync("atlaspay", tracked.Id, tracked.BotId, tracked.BotUsername,
                        tracked.WalletOriginBotType, tracked.TenantOwnerTelegramUserId, tracked.TelegramUserId,
                        tracked.BaseAmountToman, cancellationToken);
                return NowPaymentsSettlementResult.AlreadyAdded(tracked.BalanceAfter ?? user.AccountBalance);
            }
            if (string.Equals(tracked.SettlementState, AtlasPaySettlementStates.ManualReview, StringComparison.Ordinal))
                return NowPaymentsSettlementResult.ProviderNotPaid();
            if (string.Equals(tracked.SettlementState, AtlasPaySettlementStates.Processing, StringComparison.Ordinal))
            {
                if (!tracked.SettlementStartedAtUtc.HasValue || DateTime.UtcNow - tracked.SettlementStartedAtUtc.Value >= TimeSpan.FromMinutes(30))
                {
                    tracked.SettlementState = AtlasPaySettlementStates.ManualReview;
                    tracked.ErrorCode = "settlement_claim_ambiguous"; tracked.NextInquiryAtUtc = null; tracked.UpdatedAtUtc = DateTime.UtcNow;
                    await context.SaveAsync(cancellationToken);
                }
                return NowPaymentsSettlementResult.ProviderNotPaid();
            }
            var attemptId = Guid.NewGuid().ToString("N"); var now = DateTime.UtcNow;
            var claimed = await context.WriteAsync(async db => await db.AtlasPayPaymentInfos
                .Where(x => x.Id == tracked.Id && !x.IsAddedToBalance && x.SettlementState == AtlasPaySettlementStates.Pending)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.SettlementState, AtlasPaySettlementStates.Processing)
                    .SetProperty(x => x.SettlementAttemptId, attemptId).SetProperty(x => x.SettlementStartedAtUtc, now)
                    .SetProperty(x => x.UpdatedAtUtc, now), cancellationToken));
            if (claimed != 1) return NowPaymentsSettlementResult.ProviderNotPaid();
            var receipt = await _credentials.CreditPaymentAsync(
                WalletCreditTargets.From(tracked), cancellationToken);
            if (receipt == null)
                return NowPaymentsSettlementResult.UserNotFound();
            tracked = await context.ReadAsync(async db => await db.AtlasPayPaymentInfos.FirstAsync(x => x.Id == payment.Id, cancellationToken));
            tracked.IsAddedToBalance = true; tracked.SettlementState = AtlasPaySettlementStates.Settled;
            tracked.SettlementAttemptId = null; tracked.SettlementStartedAtUtc = null;
            tracked.BalanceBefore = receipt.BeforeBalance; tracked.BalanceAfter = receipt.AfterBalance;
            tracked.SettledAtUtc ??= DateTime.UtcNow; tracked.NextInquiryAtUtc = null; tracked.ErrorCode = null; tracked.ErrorMessage = null; tracked.UpdatedAtUtc = DateTime.UtcNow;
            await WalletChargeCampaignService.StageOfficialCreditAsync(context, PaymentSettlementNotification.CreateWalletCredit("atlaspay", tracked.Id, tracked.BotId,
                tracked.TelegramUserId, tracked.ChatId, tracked.BaseAmountToman,
                $"اعتبار کیف پول شما به میزان {tracked.BaseAmountToman.FormatCurrency()} افزایش یافت.", tracked.SettledAtUtc.Value, tracked.WalletOriginBotType, receipt.AfterBalance,
                tracked.WalletOriginTelegramBotId), receipt, cancellationToken);
            await context.SaveAsync(cancellationToken);
            await EnsureLedgerAsync(tracked, receipt.BeforeBalance, receipt.AfterBalance, cancellationToken);
            await ProcessReferralAsync(tracked, cancellationToken);
            if (_ownerTopUpMirror != null)
                await _ownerTopUpMirror.EnsureAsync("atlaspay", tracked.Id, tracked.BotId, tracked.BotUsername,
                    tracked.WalletOriginBotType, tracked.TenantOwnerTelegramUserId, tracked.TelegramUserId,
                    tracked.BaseAmountToman, cancellationToken);
            if (!tracked.SuccessLoggedAtUtc.HasValue && (tracked.WalletOriginBotType != BotInstanceTypes.Tenant || _ownerTopUpMirror == null))
            {
                tracked.SuccessLoggedAtUtc = DateTime.UtcNow; tracked.UpdatedAtUtc = DateTime.UtcNow; await context.SaveAsync(cancellationToken);
                var userSummary = TelegramUserLinkFormatter.HtmlSummary(user);
                if (string.IsNullOrWhiteSpace(userSummary))
                    userSummary = $"👤 کاربر: <code>{tracked.TelegramUserId}</code>";
                var botSummary = string.IsNullOrWhiteSpace(tracked.BotUsername)
                    ? WebUtility.HtmlEncode(tracked.BotId)
                    : $"{WebUtility.HtmlEncode(tracked.BotId)} / @{WebUtility.HtmlEncode(tracked.BotUsername.TrimStart('@'))}";
                var feeToman = tracked.TotalAmountToman.HasValue
                    ? Math.Max(0, tracked.TotalAmountToman.Value - tracked.BaseAmountToman)
                    : 0;
                _logger.LogPayment("✅ پرداخت ریالی AtlasPay تایید شد\n\n" +
                    userSummary + "\n\n" +
                    $"💰 مبلغ شارژ کیف پول: <code>{tracked.BaseAmountToman.FormatCurrency()}</code>\n" +
                    $"💳 مبلغ نهایی فاکتور: <code>{tracked.TotalAmountToman?.FormatCurrency()}</code>\n" +
                    $"🧾 کارمزد/اختلاف فاکتور: <code>{feeToman.FormatCurrency()}</code> (<code>۱۲٪</code>)\n" +
                    $"💵 مبلغ دریافتی provider: <code>{tracked.ActualReceivedAmountToman?.FormatCurrency()}</code>\n" +
                    $"📌 وضعیت provider: <code>{WebUtility.HtmlEncode(tracked.ProviderStatus)}</code>\n" +
                    $"🧾 Payment ID: <code>AP:{tracked.Id}</code>\n" +
                    $"🧾 Provider Order ID: <code>{tracked.ProviderOrderId}</code>\n" +
                    $"🧾 Merchant Ref: <code>{WebUtility.HtmlEncode(tracked.MerchantOrderRef)}</code>\n" +
                    $"🔎 Tracking code: <code>{WebUtility.HtmlEncode(tracked.TrackingCode)}</code>\n" +
                    $"🎯 هدف پرداخت: <code>{WebUtility.HtmlEncode(tracked.PaymentPurpose)}</code>\n" +
                    $"🤖 ربات/منشأ: <code>{botSummary}</code> / <code>{WebUtility.HtmlEncode(tracked.WalletOriginBotType)}</code>\n\n" +
                    $"💳 موجودی قبل: <code>{receipt.BeforeBalance.FormatCurrency()}</code>\n" +
                    $"💳 موجودی بعد: <code>{receipt.AfterBalance.FormatCurrency()}</code>\n" +
                    $"📡 منبع تایید: <code>{WebUtility.HtmlEncode(FormatConfirmationSource(source))}</code>\n" +
                    $"📨 Webhook event: <code>{WebUtility.HtmlEncode(tracked.WebhookEvent ?? "-")}</code>\n" +
                    $"📥 زمان دریافت Webhook: <code>{WebUtility.HtmlEncode(tracked.WebhookReceivedAtUtc?.AddMinutes(210).ConvertToHijriShamsi() ?? "-")}</code>\n" +
                    $"🕒 زمان ثبت: <code>{WebUtility.HtmlEncode(DateTime.UtcNow.AddMinutes(210).ConvertToHijriShamsi())}</code>");
            }
            return NowPaymentsSettlementResult.Applied(receipt.BeforeBalance, receipt.AfterBalance);
        }
        finally { lease.Dispose(); }
    }

    /// <summary>Provisionally credits one owned AtlasPay wallet charge after an explicit two-stage super-admin decision.</summary>
    /// <param name="payment">Local payment freshly verified by the reconciliation gate; tenant orders are rejected.</param>
    /// <param name="approvedByTelegramUserId">Configured global super-admin Telegram user id persisted in the credit receipt.</param>
    /// <param name="notifyChatId">Optional customer Telegram chat id for the one durable settlement notification.</param>
    /// <param name="cancellationToken">Cancellation token for wallet, users.db, ledger, and outbox work.</param>
    /// <returns>Applied for the first provisional credit, AlreadyAdded for a duplicate, or a non-mutating rejection.</returns>
    /// <remarks>
    /// The immutable base amount in toman is credited exactly once through the official credentials.db operation key.
    /// A fresh expired response remains unpaid evidence: only the super-admin's separate bank/provider receipt review
    /// permits that explicit exception. Pending and expired credits retain their provider status and audited admin id.
    /// A later official confirmation records audit only, without another wallet credit, ledger row, referral or notice.
    /// The wallet receipt commits independently of the users.db marker; ambiguous claims require manual recovery.
    /// The one combined customer confirmation preserves provisional approval, includes the committed wallet receipt
    /// balance, and explains that funding alone does not activate an account or change its status before purchase or renewal.
    /// </remarks>
    /// <example><code>var result = await service.ApplyProvisionalPaymentAsync(payment, admin.Id, cancellationToken: token);</code></example>
        /// <exception cref="InvalidOperationException">The verified amount, origin or approval conflicts with the wallet evidence.</exception>
    public async Task<NowPaymentsSettlementResult> ApplyProvisionalPaymentAsync(
        AtlasPayPaymentInfo payment,
        long approvedByTelegramUserId,
        long? notifyChatId = null,
        CancellationToken cancellationToken = default)
    {
        if (payment == null)
            return NowPaymentsSettlementResult.NotFound();
        if (approvedByTelegramUserId <= 0 ||
            _configuration.AdminsUserIds?.Contains(approvedByTelegramUserId) != true)
            return NowPaymentsSettlementResult.InvalidAmount();

        using var lease = await SettlementGate.EnterAsync(payment.Id.ToString(CultureInfo.InvariantCulture), cancellationToken);
        try
        {
            var context = new UserWorkflowStore(_factory);
            var tracked = await context.ReadAsync(async db => await db.AtlasPayPaymentInfos
                .FirstOrDefaultAsync(x => x.Id == payment.Id, cancellationToken));
            if (tracked == null)
                return NowPaymentsSettlementResult.NotFound();

            var user = await _credentials.GetUserStatusWithId(tracked.TelegramUserId);
            if (user == null)
                return NowPaymentsSettlementResult.UserNotFound();

            if (tracked.IsAddedToBalance)
            {
                if (tracked.IsProvisionallyApproved)
                {
                    await EnsureProvisionalLedgerAsync(
                        tracked,
                        tracked.BalanceBefore ?? user.AccountBalance - tracked.BaseAmountToman,
                        tracked.BalanceAfter ?? user.AccountBalance,
                        cancellationToken);
                }
                return NowPaymentsSettlementResult.AlreadyAdded(tracked.BalanceAfter ?? user.AccountBalance);
            }

            if (!CanApplyProvisionalCredit(tracked))
                return NowPaymentsSettlementResult.ProviderNotPaid();

            var attemptId = Guid.NewGuid().ToString("N");
            var claimedAtUtc = DateTime.UtcNow;
            // Compare the freshly verified provider state while claiming: another process must not change identity or
            // terminal evidence between the admin decision and the single credentials.db wallet operation.
            var claimed = await context.WriteAsync(async db => await db.AtlasPayPaymentInfos
                .Where(x => x.Id == tracked.Id &&
                            !x.IsAddedToBalance &&
                            x.SettlementState == AtlasPaySettlementStates.Pending &&
                            x.ProviderStatus == tracked.ProviderStatus &&
                            x.ErrorCode == tracked.ErrorCode &&
                            x.LastInquiryAtUtc == tracked.LastInquiryAtUtc)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.SettlementState, AtlasPaySettlementStates.Processing)
                        .SetProperty(x => x.SettlementAttemptId, attemptId)
                        .SetProperty(x => x.SettlementStartedAtUtc, claimedAtUtc)
                        .SetProperty(x => x.UpdatedAtUtc, claimedAtUtc),
                    cancellationToken));
            if (claimed != 1)
                return NowPaymentsSettlementResult.ProviderNotPaid();

            var receipt = await _credentials.CreditPaymentAsync(
                WalletCreditTargets.From(tracked), cancellationToken, administrator: approvedByTelegramUserId);
            if (receipt == null)
            {
                tracked = await context.ReadAsync(async db => await db.AtlasPayPaymentInfos
                    .FirstAsync(x => x.Id == payment.Id, cancellationToken));
                tracked.SettlementState = AtlasPaySettlementStates.Pending;
                tracked.SettlementAttemptId = null;
                tracked.SettlementStartedAtUtc = null;
                tracked.UpdatedAtUtc = DateTime.UtcNow;
                await context.SaveAsync(cancellationToken);
                return NowPaymentsSettlementResult.UserNotFound();
            }
            tracked = await context.ReadAsync(async db => await db.AtlasPayPaymentInfos
                .FirstAsync(x => x.Id == payment.Id, cancellationToken));
            tracked.IsAddedToBalance = true;
            tracked.IsProvisionallyApproved = true;
            tracked.ProvisionalApprovedAtUtc = DateTime.UtcNow;
            tracked.ProvisionalApprovedByTelegramUserId = approvedByTelegramUserId;
            tracked.SettlementState = AtlasPaySettlementStates.Settled;
            tracked.SettlementAttemptId = null;
            tracked.SettlementStartedAtUtc = null;
            tracked.BalanceBefore = receipt.BeforeBalance;
            tracked.BalanceAfter = receipt.AfterBalance;
            tracked.SettledAtUtc ??= DateTime.UtcNow;
            tracked.NextInquiryAtUtc = AtlasPayStatuses.IsTerminal(tracked.ProviderStatus)
                ? null : AtlasPayPollingPolicy.GetInitialNextInquiryUtc(_configuration, DateTime.UtcNow);
            tracked.UpdatedAtUtc = DateTime.UtcNow;

            context.Add(PaymentSettlementNotification.CreateWalletCredit(
                "atlaspay",
                tracked.Id,
                tracked.BotId,
                tracked.TelegramUserId,
                notifyChatId ?? tracked.ChatId,
                tracked.BaseAmountToman,
                $"اعتبار کیف پول شما به میزان {tracked.BaseAmountToman.FormatCurrency()} به صورت موقت توسط مدیر تایید و افزایش یافت.",
                tracked.SettledAtUtc.Value,
                tracked.WalletOriginBotType,
                receipt.AfterBalance,
                tracked.WalletOriginTelegramBotId));
            await context.SaveAsync(cancellationToken);

            await EnsureProvisionalLedgerAsync(tracked, receipt.BeforeBalance, receipt.AfterBalance, cancellationToken);
            LogProvisionalSettlement(tracked, user, receipt.BeforeBalance, receipt.AfterBalance);
            return NowPaymentsSettlementResult.Applied(receipt.BeforeBalance, receipt.AfterBalance);
        }
        finally
        {
            lease.Dispose();
        }
    }

    /// <summary>Ensures a provisionally approved AtlasPay wallet credit has one append-only audit ledger row.</summary>
    /// <param name="payment">Provisionally credited wallet-charge row.</param>
    /// <param name="before">Wallet balance before the provisional credit, in toman.</param>
    /// <param name="after">Wallet balance after the provisional credit, in toman.</param>
    /// <param name="token">Cancellation token for the idempotent users.db ledger write.</param>
    /// <returns>The existing or newly inserted ledger entry; no balance is changed.</returns>
    /// <remarks>Pass the original before and after balances, not a newly sampled balance. The provider row ID gives provisional and final credit the same ledger key.</remarks>
    /// <example><code>await EnsureProvisionalLedgerAsync(payment, before, after, token);</code></example>
    private Task<WalletLedgerEntry> EnsureProvisionalLedgerAsync(
        AtlasPayPaymentInfo payment,
        long before,
        long after,
        CancellationToken token)
        => _ledger.RecordAsync(
            payment.TelegramUserId,
            WalletLedgerDirections.Credit,
            payment.BaseAmountToman,
            before,
            after,
            WalletLedgerReasons.WalletCharge,
            provider: "atlaspay_provisional_admin",
            referenceType: nameof(AtlasPayPaymentInfo),
            referenceId: payment.Id.ToString(CultureInfo.InvariantCulture),
            orderId: payment.MerchantOrderRef,
            description: $"AtlasPay provisional wallet charge approved by {payment.ProvisionalApprovedByTelegramUserId}",
            botId: payment.BotId,
            botUsername: payment.BotUsername,
            botType: payment.WalletOriginBotType,
            idempotencyKey: $"payment:atlaspay:{payment.Id}:credit",
            cancellationToken: token);

    /// <summary>Writes the central Telegram audit for an AtlasPay provisional wallet credit.</summary>
    /// <param name="payment">Provisionally credited payment with immutable provider and admin audit identifiers.</param>
    /// <param name="user">Wallet owner shown in the protected logger-channel message.</param>
    /// <param name="before">Wallet balance before credit in toman.</param>
    /// <param name="after">Wallet balance after credit in toman.</param>
    /// <remarks>This operator notice follows the durable receipt. A delivery failure cannot justify another credit or a new payment row.</remarks>
    /// <example><code>LogProvisionalSettlement(payment, user, before, after);</code></example>
    private void LogProvisionalSettlement(AtlasPayPaymentInfo payment, CredUser user, long before, long after)
    {
        var userSummary = TelegramUserLinkFormatter.HtmlSummary(user);
        if (string.IsNullOrWhiteSpace(userSummary))
            userSummary = $"👤 کاربر: <code>{payment.TelegramUserId}</code>";

        _logger.LogPayment(
            "⚠️ شارژ موقت کیف پول با AtlasPay توسط سوپرادمین\n\n" +
            userSummary + "\n\n" +
            $"💰 مبلغ شارژ: <code>{payment.BaseAmountToman.FormatCurrency()}</code>\n" +
            $"💳 مبلغ فاکتور AtlasPay: <code>{payment.TotalAmountToman?.FormatCurrency()}</code>\n" +
            "💸 کارمزد اعلامی: <code>۱۲٪</code>\n" +
            $"🧾 Payment ID: <code>AP:{payment.Id}</code>\n" +
            $"🧾 Provider Order ID: <code>{payment.ProviderOrderId}</code>\n" +
            $"🧾 Merchant Ref: <code>{WebUtility.HtmlEncode(payment.MerchantOrderRef)}</code>\n" +
            $"🔎 Tracking code: <code>{WebUtility.HtmlEncode(payment.TrackingCode)}</code>\n" +
            $"📌 وضعیت رسمی درگاه: <code>{WebUtility.HtmlEncode(payment.ProviderStatus)}</code>\n" +
            $"👨‍💼 تاییدکننده: <code>{payment.ProvisionalApprovedByTelegramUserId}</code>\n\n" +
            $"💳 موجودی قبل: <code>{before.FormatCurrency()}</code>\n" +
            $"💳 موجودی بعد: <code>{after.FormatCurrency()}</code>\n" +
            "🔒 این شارژ موقت است؛ تایید رسمی بعدی دوباره کیف پول یا ledger را تغییر نمی‌دهد.");
    }

    /// <summary>Records a later official AtlasPay confirmation for a provisionally credited wallet without crediting again.</summary>
    /// <param name="payment">Provisionally credited payment that has now received an official successful provider state.</param>
    /// <param name="source">Non-secret trigger label that observed the official provider confirmation.</param>
    /// <param name="cancellationToken">Cancellation token for the users.db audit update.</param>
    /// <returns>A task completing after the audit marker and logger message are written, or a safe no-op.</returns>
    /// <remarks>No wallet, ledger, referral, or customer-notification mutation is performed here. Official proof can
    /// stage the invoice's separately keyed campaign gift for the reconciliation worker.</remarks>
    public async Task RecordProviderConfirmationAfterProvisionalAsync(
        AtlasPayPaymentInfo payment,
        string source,
        CancellationToken cancellationToken = default)
    {
        if (payment == null)
            return;

        using var lease = await SettlementGate.EnterAsync(payment.Id.ToString(CultureInfo.InvariantCulture), cancellationToken);
        try
        {
            var context = new UserWorkflowStore(_factory);
            var tracked = await context.ReadAsync(async db => await db.AtlasPayPaymentInfos
                .FirstOrDefaultAsync(x => x.Id == payment.Id, cancellationToken));
            if (tracked == null ||
                !tracked.IsProvisionallyApproved ||
                !tracked.IsAddedToBalance ||
                !AtlasPayStatuses.IsSuccess(tracked.ProviderStatus) ||
                tracked.ProviderConfirmedAfterProvisionalAtUtc.HasValue)
            {
                return;
            }

            tracked.ProviderConfirmedAfterProvisionalAtUtc = DateTime.UtcNow;
            await WalletChargeCampaignService.StageProvisionalConfirmationAsync(context, _credentials,
                "atlaspay", tracked.Id, tracked.BotId, cancellationToken);
            tracked.NextInquiryAtUtc = null;
            tracked.ErrorCode = null;
            tracked.ErrorMessage = null;
            tracked.UpdatedAtUtc = DateTime.UtcNow;
            await context.SaveAsync(cancellationToken);

            var user = await _credentials.GetUserStatusWithId(tracked.TelegramUserId);
            var userSummary = TelegramUserLinkFormatter.HtmlSummary(user);
            if (string.IsNullOrWhiteSpace(userSummary))
                userSummary = $"👤 کاربر: <code>{tracked.TelegramUserId}</code>";

            _logger.LogPayment(
                "ℹ️ AtlasPay شارژ موقت را رسماً تایید کرد\n\n" +
                userSummary + "\n\n" +
                $"🧾 Payment ID: <code>AP:{tracked.Id}</code>\n" +
                $"🧾 Provider Order ID: <code>{tracked.ProviderOrderId}</code>\n" +
                $"🔎 Tracking code: <code>{WebUtility.HtmlEncode(tracked.TrackingCode)}</code>\n" +
                $"💰 مبلغ شارژ: <code>{tracked.BaseAmountToman.FormatCurrency()}</code>\n" +
                $"📌 وضعیت رسمی: <code>{WebUtility.HtmlEncode(tracked.ProviderStatus)}</code>\n" +
                $"👨‍💼 تایید موقت توسط: <code>{tracked.ProvisionalApprovedByTelegramUserId}</code>\n" +
                $"📡 منبع تایید رسمی: <code>{WebUtility.HtmlEncode(FormatConfirmationSource(source))}</code>\n" +
                $"📨 Webhook event: <code>{WebUtility.HtmlEncode(tracked.WebhookEvent ?? "-")}</code>\n" +
                "🔒 کیف پول، ledger، referral و اعلان مشتری دوباره تغییر نکردند.");
        }
        finally
        {
            lease.Dispose();
        }
    }

    /// <summary>Maps internal AtlasPay trigger labels to concise operator-facing audit text.</summary>
    /// <param name="source">Internal non-secret reconciliation source.</param>
    /// <returns>Human-readable source text suitable for the Telegram logger channel.</returns>
    /// <remarks>Audit presentation only; this label never determines which evidence authorizes a credit.</remarks>
    /// <example><code>var label = FormatConfirmationSource("atlaspay-webhook");</code></example>
    internal static string FormatConfirmationSource(string source)
        => source switch
        {
            "atlaspay-webhook" => "Webhook/IPN AtlasPay",
            "superadmin-verify" => "استعلام رسمی Super Admin",
            "admin-provisional-confirm-refresh" => "بررسی نهایی Super Admin",
            "customer-check" => "بررسی دستی کاربر",
            "reconciliation-worker" => "Legacy polling (Webhook تنظیم نشده)",
            _ => string.IsNullOrWhiteSpace(source) ? "-" : source
        };

    /// <summary>Determines whether a freshly verified owned-wallet charge can receive a provisional admin credit.</summary>
    /// <param name="payment">Local charge refreshed by the official verification endpoint before final admin confirmation.</param>
    /// <returns><c>true</c> only for a still-pending valid charge or the restricted, freshly expired manual-review exception.</returns>
    /// <remarks>
    /// An expired status is never payment proof: only the configured super-admin's deliberate two-stage bank-verified
    /// decision can authorize the existing idempotent provisional receipt. Tenant funds, cancelled/rejected orders,
    /// known underpayments, identity mismatches, provider failures and ambiguous settlement claims fail closed.
    /// </remarks>
    public static bool CanApplyProvisionalCredit(AtlasPayPaymentInfo payment)
        => string.Equals(payment?.SettlementState, AtlasPaySettlementStates.Pending, StringComparison.Ordinal) &&
           (CanOfferExpiredAdminReview(payment) ||
            (CanOfferAdminReview(payment) &&
             string.Equals(payment.ProviderStatus, "awaiting_payment", StringComparison.OrdinalIgnoreCase) &&
             string.IsNullOrWhiteSpace(payment.ErrorCode)));

    /// <summary>Appends the receipt-backed wallet-charge audit using the persisted payment origin.</summary>
    /// <param name="payment">Settled local payment with immutable customer, amount and originating bot.</param>
    /// <param name="before">Balance before credit in toman, from its immutable receipt.</param>
    /// <param name="after">Balance after credit in toman, from the same receipt.</param>
    /// <param name="token">Cancellation of the idempotent users.db ledger write.</param>
    /// <returns>The existing or inserted detached ledger entry; no balance is changed.</returns>
    /// <remarks>Reuse the payment ID and the credited principal in toman even if a provider fee changed the invoice total. This is not another credit.</remarks>
    /// <example><code>await EnsureLedgerAsync(payment, before, after, token);</code></example>
    private Task<WalletLedgerEntry> EnsureLedgerAsync(AtlasPayPaymentInfo payment, long before, long after, CancellationToken token)
        => _ledger.RecordAsync(payment.TelegramUserId, WalletLedgerDirections.Credit, payment.BaseAmountToman, before, after,
            WalletLedgerReasons.WalletCharge, provider: "atlaspay", referenceType: nameof(AtlasPayPaymentInfo),
            referenceId: payment.Id.ToString(CultureInfo.InvariantCulture), orderId: payment.MerchantOrderRef,
            description: "AtlasPay wallet charge", botId: payment.BotId, botUsername: payment.BotUsername,
            botType: payment.WalletOriginBotType, idempotencyKey: $"payment:atlaspay:{payment.Id}:credit", cancellationToken: token);

    /// <summary>Passes immutable origin to the owned referral engine so tenant charges cannot award referrals.</summary>
    /// <param name="payment">Official settled wallet charge; never a direct storefront order.</param>
    /// <param name="token">Cancellation of referral persistence and notifications.</param>
    /// <returns>A task completing after eligible owned rewards or a tenant-origin no-op.</returns>
    /// <remarks>Use the credited principal in toman, excluding the customer invoice fee. The reward has its own replay protection; retrying it must not credit principal again.</remarks>
    /// <example><code>await ProcessReferralAsync(payment, token);</code></example>
    private Task ProcessReferralAsync(AtlasPayPaymentInfo payment, CancellationToken token)
        => _referrals.ProcessFinalOwnedWalletPaymentAsync(new ReferralPaymentSource("atlaspay", payment.PaymentPurpose,
            payment.ProviderOrderId?.ToString(CultureInfo.InvariantCulture) ?? payment.MerchantOrderRef, payment.BotId,
            payment.WalletOriginBotType, payment.TelegramUserId, payment.BaseAmountToman,
            payment.SettledAtUtc ?? payment.PaidAtUtc ?? DateTime.UtcNow, payment.IsAddedToBalance,
            AtlasPayStatuses.IsSuccess(payment.ProviderStatus), IsProvisional: payment.IsProvisionallyApproved), token);
}
