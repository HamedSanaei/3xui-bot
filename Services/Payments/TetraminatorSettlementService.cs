using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Net;
using System.Text;
using Adminbot.Domain.Logging;
using Adminbot.Domain.Payments;
using Adminbot.Utils;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Telegram.Bot;
using Telegram.Bot.Types.Enums;

namespace Adminbot.Domain;

/// <summary>
/// Settles officially paid and super-admin provisional Tetraminator owned-wallet charges.
/// </summary>
/// <remarks>
/// Tenant orders are explicitly excluded and are fulfilled by <see cref="TenantBotService"/>. Telegram delivery is
/// fail-soft and runs only after durable wallet/payment/ledger work.
/// </remarks>
public sealed class TetraminatorSettlementService
{
    private static readonly AsyncKeyedGate SettlementGate = new();

    /// <summary>
    /// Acquires the per-invoice synchronization lease shared between settlement and callback row updates.
    /// </summary>
    /// <param name="paymentId">Internal <see cref="TetraminatorPaymentInfo.Id"/> database identifier.</param>
    /// <param name="cancellationToken">Cancellation token while waiting for an in-flight writer on the same invoice.</param>
    /// <returns>An exclusive disposable lease; callers must release it before invoking settlement methods to avoid re-entry.</returns>
    /// <remarks>
    /// Coordinates <see cref="PaymentController"/> inquiry persistence with concurrent official and provisional
    /// settlements so row-version updates cannot race with an active wallet credit.
    /// </remarks>
    internal static Task<IDisposable> EnterPaymentGateAsync(int paymentId, CancellationToken cancellationToken = default) =>
        SettlementGate.EnterAsync(paymentId.ToString(CultureInfo.InvariantCulture), cancellationToken);
    private readonly UserDbContextFactory _userDbContextFactory;
    private readonly CredentialsStore _credentialsDbContext;
    private readonly WalletLedgerService _walletLedgerService;
    private readonly ReferralService _referralService;
    private readonly TenantWalletOwnerTopUpMirrorService _ownerTopUpMirror;
    private readonly BotClientProvider _botClientProvider;
    private readonly BotRegistry _botRegistry;
    private readonly BotContextAccessor _botContextAccessor;
    private readonly ILogger<TetraminatorSettlementService> _logger;

    /// <summary>
    /// Creates the owned-wallet settlement boundary for Tetraminator payments.
    /// </summary>
    /// <param name="userDbContext">Factory for operation-owned users.db contexts. Detached input rows are reloaded before writes.</param>
    /// <param name="credentialsDbContext">credentials.db context containing the original user wallet balance.</param>
    /// <param name="walletLedgerService">Append-only users.db ledger writer with unique idempotency keys.</param>
    /// <param name="referralService">Existing global owned-bot referral settlement and reconciliation service.</param>
    /// <param name="botClientProvider">Resolves the originating bot client used only for central log attribution.</param>
    /// <param name="botRegistry">Runtime bot metadata registry used to restore the originating bot context.</param>
    /// <param name="botContextAccessor">Async bot context accessor used while logging and notifying settlement.</param>
    /// <param name="logger">Structured operational logger; API credentials are never included.</param>
    /// <remarks>Official and provisional settlement coordinate per invoice and reuse the same wallet receipt key. The users.db ledger remains a separate commit.</remarks>
    /// <param name="ownerTopUpMirror">Optional idempotent tenant owner credit for a verified customer top-up from the original store; never used for a direct order.</param>
    public TetraminatorSettlementService(
        UserDbContextFactory userDbContext,
        CredentialsStore credentialsDbContext,
        WalletLedgerService walletLedgerService,
        ReferralService referralService,
        BotClientProvider botClientProvider,
        BotRegistry botRegistry,
        BotContextAccessor botContextAccessor,
        ILogger<TetraminatorSettlementService> logger,
        TenantWalletOwnerTopUpMirrorService ownerTopUpMirror = null)
    {
        _userDbContextFactory = userDbContext;
        _credentialsDbContext = credentialsDbContext;
        _walletLedgerService = walletLedgerService;
        _referralService = referralService;
        _ownerTopUpMirror = ownerTopUpMirror;
        _botClientProvider = botClientProvider;
        _botRegistry = botRegistry;
        _botContextAccessor = botContextAccessor;
        _logger = logger;
    }

    /// <summary>
    /// Credits an officially paid platform-wallet invoice exactly once using its immutable owned or tenant origin.
    /// </summary>
    /// <param name="payment">Locally persisted payment already verified against provider pay id and amount.</param>
    /// <param name="source">Audit source such as callback, customer check, or super-admin check.</param>
    /// <param name="notifyChatId">Optional Telegram chat override.</param>
    /// <param name="cancellationToken">Cancellation token for wallet, users.db, ledger, referral, and outbox work.</param>
    /// <returns>Applied, AlreadyAdded, ProviderNotPaid, UserNotFound, or NotFound.</returns>
    /// <remarks>
    /// The first wallet credit marker shares one users.db save with its unique notification or matched campaign promise.
    /// Official confirmation can stage a bonus for a provisionally credited principal; it cannot credit principal again.
    /// The delivery worker runs later and cannot enter this financial path.
    /// The one combined customer confirmation includes the committed wallet receipt balance and explains that credit
    /// can buy or renew an account; funding alone does not activate it or change its status.
    /// </remarks>
    /// <example><code>var result = await service.ApplyOfficialPaymentAsync(payment, "callback", cancellationToken: token);</code></example>
        /// <exception cref="InvalidOperationException">The verified amount, origin or approval conflicts with the wallet evidence.</exception>
    public async Task<NowPaymentsSettlementResult> ApplyOfficialPaymentAsync(
        TetraminatorPaymentInfo payment,
        string source,
        long? notifyChatId = null,
        CancellationToken cancellationToken = default)
    {
        var _workflow = new UserWorkflowStore(_userDbContextFactory);
        if (payment == null)
            return NowPaymentsSettlementResult.NotFound();
        if (!IsWalletCharge(payment) ||
            !TetraminatorStatuses.IsPaid(payment.PaymentStatus) ||
            string.IsNullOrWhiteSpace(payment.PayId) ||
            !payment.PaidAtUtc.HasValue ||
            !string.IsNullOrWhiteSpace(payment.ErrorCode))
        {
            return NowPaymentsSettlementResult.ProviderNotPaid();
        }

        using var settlementGateLease = await SettlementGate.EnterAsync(payment.Id.ToString(CultureInfo.InvariantCulture), cancellationToken);
        try
        {
            // Reload after the payment-keyed gate: another bot or webhook may have committed while this caller waited.
            payment = await _workflow.ReadAsync(async db => await db.TetraminatorPaymentInfos.SingleAsync(x => x.Id == payment.Id, cancellationToken));
            await _workflow.ReloadAsync(payment, cancellationToken);
            if (!IsWalletCharge(payment) || !TetraminatorStatuses.IsPaid(payment.PaymentStatus) || string.IsNullOrWhiteSpace(payment.PayId) || !payment.PaidAtUtc.HasValue || !string.IsNullOrWhiteSpace(payment.ErrorCode))
                return NowPaymentsSettlementResult.ProviderNotPaid();
            var user = await _credentialsDbContext.GetUserStatusWithId(payment.TelegramUserId);
            if (user == null)
                return NowPaymentsSettlementResult.UserNotFound();

            if (payment.IsAddedToBalance)
            {
                if (payment.IsProvisionallyApproved)
                {
                    if (!payment.ProviderConfirmedAfterProvisionalAtUtc.HasValue)
                    {
                        payment.ProviderConfirmedAfterProvisionalAtUtc = DateTime.UtcNow;
                        await WalletChargeCampaignService.StageProvisionalConfirmationAsync(_workflow, _credentialsDbContext,
                            "tetraminator", payment.Id, payment.BotId, cancellationToken);
                        payment.UpdatedAtUtc = DateTime.UtcNow;
                        await _workflow.SaveAsync(cancellationToken);
                        LogOfficialConfirmationAfterProvisional(payment, user, source);
                    }
                }
                else
                {
                    await EnsureOfficialLedgerAsync(payment, payment.BalanceBefore ?? user.AccountBalance - payment.AmountToman, payment.BalanceAfter ?? user.AccountBalance, cancellationToken);
                    await ProcessReferralAsync(payment, cancellationToken);
                }
                if (_ownerTopUpMirror != null)
                    await _ownerTopUpMirror.EnsureAsync("tetraminator", payment.Id, payment.BotId, payment.BotUsername,
                        payment.WalletOriginBotType, payment.TenantOwnerTelegramUserId, payment.TelegramUserId,
                        payment.AmountToman, cancellationToken);
                return NowPaymentsSettlementResult.AlreadyAdded(user.AccountBalance);
            }

            var walletReceipt = await _credentialsDbContext.CreditPaymentAsync(
                WalletCreditTargets.From(payment), cancellationToken);
            if (walletReceipt == null)
                return NowPaymentsSettlementResult.UserNotFound();
            var before = walletReceipt.BeforeBalance;
            var after = walletReceipt.AfterBalance;

            payment.IsAddedToBalance = true;
            payment.BalanceBefore = before;
            payment.BalanceAfter = after;
            payment.SettledAtUtc ??= DateTime.UtcNow;
            payment.UpdatedAtUtc = DateTime.UtcNow;
            // Persist the notification with the first-credit marker before ledger/referral follow-up work.
            var notificationChatId = notifyChatId ?? (payment.WalletOriginBotType == BotInstanceTypes.Tenant ? payment.ChatId : user.ChatID);
            await WalletChargeCampaignService.StageOfficialCreditAsync(_workflow,
                PaymentSettlementNotification.CreateWalletCredit(
                    provider: "tetraminator",
                    providerPaymentId: payment.Id,
                    botId: payment.BotId,
                    telegramUserId: payment.TelegramUserId,
                    chatId: notificationChatId,
                    amountToman: payment.AmountToman,
                    messageText: $"اعتبار کیف پول شما به میزان {payment.AmountToman.FormatCurrency()} افزایش یافت.",
                    createdAtUtc: payment.SettledAtUtc.Value, botType: payment.WalletOriginBotType, balanceAfter: after,
                    walletOriginTelegramBotId: payment.WalletOriginTelegramBotId), walletReceipt, cancellationToken);
            await _workflow.SaveAsync(cancellationToken);
            await EnsureOfficialLedgerAsync(payment, before, after, cancellationToken);
            await ProcessReferralAsync(payment, cancellationToken);
            if (_ownerTopUpMirror != null)
                await _ownerTopUpMirror.EnsureAsync("tetraminator", payment.Id, payment.BotId, payment.BotUsername,
                    payment.WalletOriginBotType, payment.TenantOwnerTelegramUserId, payment.TelegramUserId,
                    payment.AmountToman, cancellationToken);

            using (_botContextAccessor.Push(CreatePaymentBotContext(payment)))
            {
                LogSettlement(payment, user, before, after, source, false);
            }
            return NowPaymentsSettlementResult.Applied(before, after);
        }
        finally
        {
            settlementGateLease.Dispose();
        }
    }

    /// <summary>
    /// Applies a two-stage super-admin provisional credit to a non-terminal owned wallet invoice.
    /// </summary>
    /// <param name="payment">Pending wallet-charge payment; tenant orders are rejected.</param>
    /// <param name="approvedByTelegramUserId">Authenticated super-admin Telegram id persisted for audit.</param>
    /// <param name="notifyChatId">Optional customer chat id override.</param>
    /// <param name="cancellationToken">Cancellation token for wallet, users.db, ledger, and outbox operations.</param>
    /// <returns>Applied for the first provisional credit or a non-mutating settlement status.</returns>
    /// <remarks>
    /// The one combined confirmation preserves provisional approval, includes the committed wallet receipt balance,
    /// and explains that funding alone does not activate an account or change its status before purchase or renewal.
    /// Later official confirmation cannot enqueue or deliver a second customer notification.
    /// </remarks>
    /// <example><code>var result = await service.ApplyProvisionalPaymentAsync(payment, admin.Id, cancellationToken: token);</code></example>
        /// <exception cref="InvalidOperationException">The verified amount, origin or approval conflicts with the wallet evidence.</exception>
    public async Task<NowPaymentsSettlementResult> ApplyProvisionalPaymentAsync(
        TetraminatorPaymentInfo payment,
        long approvedByTelegramUserId,
        long? notifyChatId = null,
        CancellationToken cancellationToken = default)
    {
        var _workflow = new UserWorkflowStore(_userDbContextFactory);
        if (payment == null)
            return NowPaymentsSettlementResult.NotFound();
        if (!IsWalletCharge(payment) || (!payment.IsAddedToBalance && !CanApplyProvisionalCredit(payment)))
            return NowPaymentsSettlementResult.InvalidAmount();

        using var settlementGateLease = await SettlementGate.EnterAsync(payment.Id.ToString(CultureInfo.InvariantCulture), cancellationToken);
        try
        {
            // Reload after the payment-keyed gate: another bot or webhook may have committed while this caller waited.
            payment = await _workflow.ReadAsync(async db => await db.TetraminatorPaymentInfos.SingleAsync(x => x.Id == payment.Id, cancellationToken));
            await _workflow.ReloadAsync(payment, cancellationToken);
            var user = await _credentialsDbContext.GetUserStatusWithId(payment.TelegramUserId);
            if (user == null)
                return NowPaymentsSettlementResult.UserNotFound();
            if (payment.IsAddedToBalance)
            {
                if (payment.IsProvisionallyApproved)
                {
                    await EnsureProvisionalLedgerAsync(
                        payment,
                        payment.BalanceBefore ?? user.AccountBalance - payment.AmountToman,
                        payment.BalanceAfter ?? user.AccountBalance,
                        cancellationToken);
                }
                return NowPaymentsSettlementResult.AlreadyAdded(user.AccountBalance);
            }

            var walletReceipt = await _credentialsDbContext.CreditPaymentAsync(
                WalletCreditTargets.From(payment), cancellationToken, administrator: approvedByTelegramUserId);
            if (walletReceipt == null)
                return NowPaymentsSettlementResult.UserNotFound();
            var before = walletReceipt.BeforeBalance;
            var after = walletReceipt.AfterBalance;
            payment.IsAddedToBalance = true;
            payment.IsProvisionallyApproved = true;
            payment.ProvisionalApprovedAtUtc = DateTime.UtcNow;
            payment.ProvisionalApprovedByTelegramUserId = approvedByTelegramUserId;
            payment.BalanceBefore = before;
            payment.BalanceAfter = after;
            payment.SettledAtUtc = DateTime.UtcNow;
            payment.UpdatedAtUtc = DateTime.UtcNow;
            // Official reconciliation after this provisional credit cannot enqueue a duplicate notification.
            var notificationChatId = notifyChatId ?? (payment.WalletOriginBotType == BotInstanceTypes.Tenant ? payment.ChatId : user.ChatID);
            _workflow.Add(
                PaymentSettlementNotification.CreateWalletCredit(
                    provider: "tetraminator",
                    providerPaymentId: payment.Id,
                    botId: payment.BotId,
                    telegramUserId: payment.TelegramUserId,
                    chatId: notificationChatId,
                    amountToman: payment.AmountToman,
                    messageText: $"اعتبار کیف پول شما به میزان {payment.AmountToman.FormatCurrency()} به صورت موقت توسط مدیر افزایش یافت.",
                    createdAtUtc: payment.SettledAtUtc.Value, botType: payment.WalletOriginBotType, balanceAfter: after,
                    walletOriginTelegramBotId: payment.WalletOriginTelegramBotId));
            await _workflow.SaveAsync(cancellationToken);

            await EnsureProvisionalLedgerAsync(payment, before, after, cancellationToken);

            using (_botContextAccessor.Push(CreatePaymentBotContext(payment)))
            {
                LogSettlement(payment, user, before, after, "admin-provisional", true);
            }
            return NowPaymentsSettlementResult.Applied(before, after);
        }
        finally
        {
            settlementGateLease.Dispose();
        }
    }

    /// <summary>
    /// Ensures the official wallet credit has a unique append-only ledger row.
    /// </summary>
    /// <param name="payment">Settled owned-wallet payment used for provider and reference identity.</param>
    /// <param name="before">Wallet balance in toman before the credit.</param>
    /// <param name="after">Wallet balance in toman after the credit.</param>
    /// <param name="cancellationToken">Cancellation token for the users.db ledger insert.</param>
    /// <returns>The existing or newly persisted ledger entry selected by its stable idempotency key.</returns>
    /// <remarks>Official and provisional settlement coordinate per invoice and reuse the same wallet receipt key. The users.db ledger remains a separate commit.</remarks>
    private Task<WalletLedgerEntry> EnsureOfficialLedgerAsync(TetraminatorPaymentInfo payment, long before, long after, CancellationToken cancellationToken)
    {
        var sourceKey = ReferralService.BuildSourcePaymentKey("tetraminator", TenantBotPaymentPurposes.WalletCharge, GetStablePaymentId(payment));
        return _walletLedgerService.RecordAsync(
            payment.TelegramUserId,
            WalletLedgerDirections.Credit,
            payment.AmountToman,
            before,
            after,
            WalletLedgerReasons.WalletCharge,
            provider: "tetraminator",
            referenceType: nameof(TetraminatorPaymentInfo),
            referenceId: payment.Id.ToString(CultureInfo.InvariantCulture),
            orderId: payment.OrderId,
            description: "Tetraminator wallet charge",
            botId: payment.BotId,
            botUsername: payment.BotUsername,
            botType: payment.WalletOriginBotType,
            idempotencyKey: $"payment:tetraminator:{payment.Id}:credit",
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Ensures a super-admin provisional wallet credit has one append-only ledger row.
    /// </summary>
    /// <param name="payment">Provisionally settled owned-wallet payment and its persisted approving administrator.</param>
    /// <param name="before">Wallet balance in toman before the provisional credit.</param>
    /// <param name="after">Wallet balance in toman after the provisional credit.</param>
    /// <param name="cancellationToken">Cancellation token for the users.db ledger insert or lookup.</param>
    /// <returns>The existing or newly persisted ledger entry selected by the provider-specific idempotency key.</returns>
    /// <remarks>
    /// This helper is also called on an already-settled retry. It repairs an interrupted ledger write without changing
    /// the credentials wallet a second time.
    /// </remarks>
    private Task<WalletLedgerEntry> EnsureProvisionalLedgerAsync(
        TetraminatorPaymentInfo payment,
        long before,
        long after,
        CancellationToken cancellationToken)
        => _walletLedgerService.RecordAsync(
            payment.TelegramUserId,
            WalletLedgerDirections.Credit,
            payment.AmountToman,
            before,
            after,
            WalletLedgerReasons.WalletCharge,
            provider: "tetraminator_provisional_admin",
            referenceType: nameof(TetraminatorPaymentInfo),
            referenceId: payment.Id.ToString(CultureInfo.InvariantCulture),
            orderId: payment.OrderId,
            description: $"Tetraminator provisional wallet charge approved by {payment.ProvisionalApprovedByTelegramUserId}",
            botId: payment.BotId,
            botUsername: payment.BotUsername,
            botType: payment.WalletOriginBotType,
            idempotencyKey: $"payment:tetraminator:{payment.Id}:credit",
            cancellationToken: cancellationToken);

    /// <summary>
    /// Sends an official, non-provisional owned-wallet payment to the existing global referral engine.
    /// </summary>
    /// <param name="payment">Officially paid wallet payment; its immutable origin excludes tenant credits from owned referrals.</param>
    /// <param name="cancellationToken">Cancellation token for referral persistence and notifications.</param>
    /// <returns>A task that completes after reward application or durable retry state is recorded.</returns>
    /// <remarks>Use the original bot and credited wallet amount in toman, not a later profile or provider total. The reward has its own replay protection; retrying it must not credit principal again.</remarks>
    /// <example><code>await ProcessReferralAsync(payment, token);</code></example>
    private Task ProcessReferralAsync(TetraminatorPaymentInfo payment, CancellationToken cancellationToken)
        => _referralService.ProcessFinalOwnedWalletPaymentAsync(
            new ReferralPaymentSource(
                "tetraminator",
                payment.PaymentPurpose,
                GetStablePaymentId(payment),
                payment.BotId,
                payment.WalletOriginBotType,
                payment.TelegramUserId,
                payment.AmountToman,
                payment.SettledAtUtc ?? payment.PaidAtUtc ?? DateTime.UtcNow,
                payment.IsAddedToBalance,
                TetraminatorStatuses.IsPaid(payment.PaymentStatus),
                payment.IsProvisionallyApproved),
            cancellationToken);

    /// <summary>
    /// Writes the central financial audit for an official or provisional wallet credit.
    /// </summary>
    /// <param name="payment">Settled payment identifiers and amount.</param>
    /// <param name="user">Wallet owner shown in the central private audit.</param>
    /// <param name="before">Wallet balance in toman before settlement.</param>
    /// <param name="after">Wallet balance in toman after settlement.</param>
    /// <param name="source">Non-secret settlement source label.</param>
    /// <param name="provisional">Whether the audit represents a provisional financial exception.</param>
    /// <remarks>Tenant central top-ups are reported by TenantWalletOwnerTopUpMirrorService using both immutable receipts;
    /// this legacy formatter remains for owned payments and existing provisional exceptions.</remarks>
    private void LogSettlement(TetraminatorPaymentInfo payment, CredUser user, long before, long after, string source, bool provisional)
    {
        // Tenant central top-ups emit one receipt-backed report through the shared mirror service.
        if (payment.WalletOriginBotType == BotInstanceTypes.Tenant && _ownerTopUpMirror != null && !provisional) return;
        var userSummary = TelegramUserLinkFormatter.HtmlSummary(user);
        var message = (provisional ? "⚠️ شارژ موقت تترامیناتور" : "✅ پرداخت ریالی تترامیناتور تایید شد") + "\n\n" +
                      userSummary + "\n\n" +
                      $"💰 مبلغ: <code>{Html(payment.AmountToman.FormatCurrency())}</code>\n" +
                      $"🧾 Order ID: <code>{Html(payment.OrderId)}</code>\n" +
                      $"🧾 Pay ID: <code>{Html(payment.PayId)}</code>\n" +
                      $"💳 موجودی قبل: <code>{Html(before.FormatCurrency())}</code>\n" +
                      $"💳 موجودی بعد: <code>{Html(after.FormatCurrency())}</code>\n" +
                      $"📡 منبع: <code>{Html(source)}</code>";
        _logger.LogPayment(message);
    }

    /// <summary>
    /// Logs one official confirmation after an earlier provisional credit without changing balance or ledger.
    /// </summary>
    /// <param name="payment">Payment officially confirmed after its prior provisional credit.</param>
    /// <param name="user">Wallet owner displayed in the central audit.</param>
    /// <param name="source">Non-secret callback or manual-check source.</param>
    /// <remarks>A previously credited invoice is reported as confirmed, not credited again. Failure to notify does not reverse either receipt.</remarks>
    /// <example><code>LogOfficialConfirmationAfterProvisional(payment, user, source);</code></example>
    private void LogOfficialConfirmationAfterProvisional(TetraminatorPaymentInfo payment, CredUser user, string source)
    {
        _logger.LogPayment(
            "ℹ️ تترامیناتور پرداخت موقت را بعداً تایید کرد\n\n" +
            TelegramUserLinkFormatter.HtmlSummary(user) + "\n\n" +
            $"🧾 Order ID: <code>{Html(payment.OrderId)}</code>\n" +
            $"🧾 Pay ID: <code>{Html(payment.PayId)}</code>\n" +
            $"📡 منبع تایید رسمی: <code>{Html(source)}</code>\n" +
            "🔒 کیف پول و ledger دوباره شارژ نشدند.");
    }

    /// <summary>
    /// Returns the provider pay id, local order id, or local row id for deterministic idempotency keys.
    /// </summary>
    /// <param name="payment">Payment whose strongest stable identifier is required.</param>
    /// <returns>Provider pay id, local order id, or invariant internal id in that priority order.</returns>
    /// <remarks>Use the recorded invoice identity across retries. A Telegram update or notification ID changes on redelivery and is not a substitute.</remarks>
    /// <example><code>var reference = GetStablePaymentId(payment);</code></example>
    private static string GetStablePaymentId(TetraminatorPaymentInfo payment)
        => !string.IsNullOrWhiteSpace(payment.PayId)
            ? payment.PayId.Trim()
            : !string.IsNullOrWhiteSpace(payment.OrderId)
                ? payment.OrderId.Trim()
                : payment.Id.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Restricts wallet settlement to owned wallet-charge records, including legacy empty-purpose rows.
    /// </summary>
    /// <param name="payment">Payment being considered for owned-wallet settlement.</param>
    /// <returns><c>true</c> for owned wallet charges; <c>false</c> for tenant orders.</returns>
    /// <remarks>This checks the purpose label only, including compatible historical blanks. Revalidate invoice ownership and order linkage before settlement.</remarks>
    /// <example><code>var charge = IsWalletCharge(payment);</code></example>
    private static bool IsWalletCharge(TetraminatorPaymentInfo payment)
        => PaymentPurposePolicy.CanSettleAsWalletCharge(payment?.PaymentPurpose);

    /// <summary>
    /// Enforces provisional-credit eligibility at the financial boundary independently of Telegram UI checks.
    /// </summary>
    /// <param name="payment">Latest authoritatively inquired payment row proposed for a manual exception.</param>
    /// <returns>
    /// <c>true</c> only for an owned wallet charge with a saved pay id whose latest inquiry was non-paid and whose
    /// local wallet has not already been credited; otherwise <c>false</c>.
    /// </returns>
    /// <remarks>
    /// Requiring the stable <c>provider_not_paid</c> verification code prevents a stale, failed, mismatched, tenant,
    /// or never-inquired invoice from bypassing the two-stage super-admin workflow.
    /// </remarks>
    private static bool CanApplyProvisionalCredit(TetraminatorPaymentInfo payment)
        => IsWalletCharge(payment) &&
           !payment.IsAddedToBalance &&
           !string.IsNullOrWhiteSpace(payment.PayId) &&
           payment.LastInquiryAtUtc.HasValue &&
           !TetraminatorStatuses.IsPaid(payment.PaymentStatus) &&
           string.Equals(payment.ErrorCode, "provider_not_paid", StringComparison.Ordinal);

    /// <summary>
    /// Builds the original owned-bot runtime context captured on the payment row.
    /// </summary>
    /// <param name="payment">Payment containing originating bot id and username attribution.</param>
    /// <returns>Runtime context used only for central payment logging.</returns>
    /// <remarks>Use the persisted origin during asynchronous confirmation. Selecting this log context does not authorize a wallet operation.</remarks>
    /// <example><code>var context = CreatePaymentBotContext(payment);</code></example>
    private BotRuntimeContext CreatePaymentBotContext(TetraminatorPaymentInfo payment)
    {
        var bot = _botRegistry.GetById(payment.BotId);
        return new BotRuntimeContext { Config = bot, Client = _botClientProvider.GetClient(bot?.Id) };
    }

    /// <summary>HTML-encodes provider and audit values before Telegram delivery.</summary>
    /// <param name="value">Potentially null text that may contain Telegram HTML metacharacters.</param>
    /// <returns>Non-null HTML-safe text.</returns>
    /// <remarks>Escape display values once. Encoding markup is not redaction; keep credentials and provider payloads out of messages.</remarks>
    /// <example><code>var escaped = Html(displayName);</code></example>
    private static string Html(string value) => WebUtility.HtmlEncode(value ?? string.Empty);
}
