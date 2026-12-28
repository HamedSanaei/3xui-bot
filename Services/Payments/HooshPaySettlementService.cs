using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Adminbot.Domain.Logging;
using Adminbot.Domain.Payments;
using Adminbot.Utils;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Telegram.Bot;
using Telegram.Bot.Types.Enums;

namespace Adminbot.Domain
{

    /// <summary>
    /// Settles paid HooshPay wallet-charge invoices.
    /// </summary>
    /// <remarks>
    /// Tenant storefront orders are intentionally excluded by <see cref="HooshPayPaymentInfo.PaymentPurpose"/>
    /// and are fulfilled by <see cref="TenantBotService.ApplyPaidTenantOrderAsync"/>.
    /// </remarks>
    public class HooshPaySettlementService
    {
        /// <summary>
        /// Coordinates official and provisional settlement per payment while independent invoices proceed concurrently.
        /// </summary>
        /// <remarks>
        /// The gate covers official and provisional wallet credits so an IPN and a super-admin confirmation cannot
        /// observe the same unpaid row and create duplicate balance or ledger mutations.
        /// </remarks>
        private static readonly AsyncKeyedGate WalletSettlementGate = new();

        /// <summary>
        /// Acquires the per-invoice synchronization lease shared between wallet settlement and signed IPN persistence.
        /// </summary>
        /// <param name="paymentId">Internal <see cref="HooshPayPaymentInfo.Id"/> database identifier.</param>
        /// <param name="cancellationToken">Cancellation token while waiting for an in-flight writer on the same invoice.</param>
        /// <returns>An exclusive disposable lease; callers must release it before invoking settlement methods to avoid re-entry.</returns>
        /// <remarks>
        /// Prevents a concurrent HooshPay IPN save from advancing the SQLite row version between a provisional
        /// approval's wallet credit and its payment-row commit.
        /// </remarks>
        internal static Task<IDisposable> EnterPaymentGateAsync(int paymentId, CancellationToken cancellationToken = default) =>
            WalletSettlementGate.EnterAsync(paymentId.ToString(CultureInfo.InvariantCulture), cancellationToken);
        private readonly UserDbContextFactory _userDbContextFactory;
        private readonly CredentialsStore _credentialsDbContext;
        private readonly BotClientProvider _botClientProvider;
        private readonly BotRegistry _botRegistry;
        private readonly BotContextAccessor _botContextAccessor;
        private readonly WalletLedgerService _walletLedgerService;
        /// <summary>Applies global owned-bot rewards only for official, non-provisional HooshPay settlement.</summary>
        private readonly ReferralService _referralService;
        private readonly TenantWalletOwnerTopUpMirrorService _ownerTopUpMirror;
        private readonly ILogger<HooshPaySettlementService> _logger;

        /// <summary>
        /// Creates the wallet-charge settlement service.
        /// </summary>
        /// <param name="userDbContext">Factory for operation-owned users.db contexts. Detached input rows are reloaded before writes.</param>
        /// <param name="credentialsDbContext">Shared wallet/profile database.</param>
        /// <param name="botClientProvider">Resolves the originating bot client used only for central log attribution.</param>
        /// <param name="botRegistry">Runtime bot registry used to resolve payment bot metadata.</param>
        /// <param name="botContextAccessor">Async bot context accessor used while notifying and logging.</param>
        /// <param name="walletLedgerService">Idempotent users.db ledger writer for every wallet mutation.</param>
        /// <param name="referralService">Global owned-bot referral engine invoked only after official final credits.</param>
        /// <param name="logger">Application logger.</param>
        /// <remarks>Register settlement as scoped. The payment is reloaded after its invoice-specific gate; global wallet mutations use independent atomic receipt transactions.</remarks>
        /// <param name="ownerTopUpMirror">Optional idempotent tenant owner credit for a verified customer top-up from the original store; never used for a direct order.</param>
        public HooshPaySettlementService(
            UserDbContextFactory userDbContext,
            CredentialsStore credentialsDbContext,
            BotClientProvider botClientProvider,
            BotRegistry botRegistry,
            BotContextAccessor botContextAccessor,
            WalletLedgerService walletLedgerService,
            ReferralService referralService,
            ILogger<HooshPaySettlementService> logger,
            TenantWalletOwnerTopUpMirrorService ownerTopUpMirror = null)
        {
            _userDbContextFactory = userDbContext;
            _credentialsDbContext = credentialsDbContext;
            _botClientProvider = botClientProvider;
            _botRegistry = botRegistry;
            _botContextAccessor = botContextAccessor;
            _walletLedgerService = walletLedgerService;
            _referralService = referralService;
            _ownerTopUpMirror = ownerTopUpMirror;
            _logger = logger;
        }

        /// <summary>
        /// Adds a paid HooshPay wallet invoice to the user's wallet exactly once.
        /// </summary>
        /// <param name="payment">Local HooshPay payment row that belongs to a wallet charge.</param>
        /// <param name="source">Settlement source, for example IPN or manual check.</param>
        /// <param name="notifyChatId">Optional chat id override for the user notification.</param>
        /// <param name="cancellationToken">Cancellation token for wallet, users.db, ledger, referral, and outbox work.</param>
        /// <returns>Settlement result describing applied, duplicate, or missing-user state.</returns>
        /// <remarks>
        /// Official and provisional wallet settlement share one payment-keyed gate so concurrent IPN and super-admin
        /// work cannot credit the same invoice twice. When a prior provisional credit exists, this method returns
        /// <c>AlreadyAdded</c>; official reconciliation is recorded separately before this method is called. The first
        /// credit enqueues one notification or stages its exact campaign promise with <c>IsAddedToBalance</c>.
        /// The separate bonus credit uses the official receipt; Telegram delivery can never re-enter settlement.
        /// The single customer notice includes the committed receipt balance and explains that funding alone does
        /// not activate an account; owned and admitted tenant wallets still require a later purchase or renewal.
        /// </remarks>
        /// <example><code>var result = await service.ApplyFinishedPaymentAsync(payment, "ipn", cancellationToken: token);</code></example>
            /// <exception cref="InvalidOperationException">The verified amount, origin or approval conflicts with the wallet evidence.</exception>
        public async Task<NowPaymentsSettlementResult> ApplyFinishedPaymentAsync(
            HooshPayPaymentInfo payment,
            string source,
            long? notifyChatId = null,
            CancellationToken cancellationToken = default)
        {
            var _workflow = new UserWorkflowStore(_userDbContextFactory);
            if (payment == null)
                return NowPaymentsSettlementResult.NotFound();

            if (!IsWalletChargePayment(payment) || !HooshPayStatuses.IsPaid(payment.PaymentStatus))
                return NowPaymentsSettlementResult.ProviderNotPaid();

            using var walletSettlementGateLease = await WalletSettlementGate.EnterAsync(payment.Id.ToString(CultureInfo.InvariantCulture), cancellationToken);
            try
            {
                // Reload after the payment-keyed gate: another bot or webhook may have committed while this caller waited.
                payment = await _workflow.ReadAsync(async db => await db.HooshPayPaymentInfos.SingleAsync(x => x.Id == payment.Id, cancellationToken));
                await _workflow.ReloadAsync(payment, cancellationToken);
                if (!IsWalletChargePayment(payment) || !HooshPayStatuses.IsPaid(payment.PaymentStatus))
                    return NowPaymentsSettlementResult.ProviderNotPaid();
                var credUser = await _credentialsDbContext.GetUserStatusWithId(payment.TelegramUserId);
                if (credUser == null)
                    return NowPaymentsSettlementResult.UserNotFound();

                if (payment.IsAddedToBalance)
                {
                    if (!payment.IsProvisionallyApproved)
                    {
                        await EnsureOriginalLedgerAsync(
                            payment,
                            payment.BalanceBefore ?? (credUser.AccountBalance - payment.AmountToman),
                            payment.BalanceAfter ?? credUser.AccountBalance,
                            cancellationToken);
                        await ProcessReferralAsync(payment, cancellationToken);
                    }
                    // A provisional customer credit is never mirrored early. This method is reached only after
                    // HooshPay is officially paid, so the owner mirror belongs outside the provisional branch.
                    if (_ownerTopUpMirror != null)
                        await _ownerTopUpMirror.EnsureAsync("hooshpay", payment.Id, payment.BotId, payment.BotUsername,
                            payment.WalletOriginBotType, payment.TenantOwnerTelegramUserId, payment.TelegramUserId,
                            payment.AmountToman, cancellationToken);
                    return NowPaymentsSettlementResult.AlreadyAdded(credUser.AccountBalance);
                }

                var walletReceipt = await _credentialsDbContext.CreditPaymentAsync(
                    WalletCreditTargets.From(payment), cancellationToken);
                if (walletReceipt == null)
                    return NowPaymentsSettlementResult.UserNotFound();
                var beforeBalance = walletReceipt.BeforeBalance;
                var afterBalance = walletReceipt.AfterBalance;

                payment.IsAddedToBalance = true;
                payment.BalanceBefore = beforeBalance;
                payment.BalanceAfter = afterBalance;
                payment.SettledAtUtc ??= DateTime.UtcNow;
                // Persist delivery with the first-credit marker; the delivery-only worker cannot re-enter settlement.
                var notificationChatId = notifyChatId.GetValueOrDefault(payment.WalletOriginBotType == BotInstanceTypes.Tenant ? payment.ChatId : credUser.ChatID);
                await WalletChargeCampaignService.StageOfficialCreditAsync(_workflow,
                    PaymentSettlementNotification.CreateWalletCredit(
                        provider: "hooshpay",
                        providerPaymentId: payment.Id,
                        botId: payment.BotId,
                        telegramUserId: payment.TelegramUserId,
                        chatId: notificationChatId,
                        amountToman: payment.AmountToman,
                        messageText: $"اعتبار کیف پول شما به میزان {payment.AmountToman.FormatCurrency()} افزایش یافت.",
                        createdAtUtc: payment.SettledAtUtc.Value, botType: payment.WalletOriginBotType, balanceAfter: afterBalance,
                        walletOriginTelegramBotId: payment.WalletOriginTelegramBotId), walletReceipt, cancellationToken);
                await _workflow.SaveAsync(cancellationToken);

                await EnsureOriginalLedgerAsync(
                    payment,
                    beforeBalance,
                    afterBalance,
                    cancellationToken);
                // Referral settlement starts only after the official provider credit and matching ledger are durable.
                await ProcessReferralAsync(payment, cancellationToken);
                if (_ownerTopUpMirror != null)
                    await _ownerTopUpMirror.EnsureAsync("hooshpay", payment.Id, payment.BotId, payment.BotUsername,
                        payment.WalletOriginBotType, payment.TenantOwnerTelegramUserId, payment.TelegramUserId,
                        payment.AmountToman, cancellationToken);
                using (_botContextAccessor.Push(CreatePaymentBotContext(payment)))
                {
                    LogPayment(
                        payment,
                        credUser,
                        beforeBalance,
                        afterBalance,
                        source);
                }

                return NowPaymentsSettlementResult.Applied(
                    beforeBalance,
                    afterBalance);
            }
            finally
            {
                walletSettlementGateLease.Dispose();
            }
        }

        /// <summary>
        /// Provisionally credits one pending HooshPay wallet charge after an explicit two-step super-admin decision.
        /// </summary>
        /// <param name="payment">
        /// Local HooshPay wallet-charge row selected by the super-admin. Tenant storefront orders and terminal provider
        /// failures are rejected by the caller and rechecked here through the payment-purpose guard.
        /// </param>
        /// <param name="approvedByTelegramUserId">
        /// Numeric Telegram user id of the super-admin making the financial exception. This id is persisted for audit
        /// and must come from the authenticated Telegram update sender.
        /// </param>
        /// <param name="notifyChatId">Optional user chat id override used for the provisional-credit notification.</param>
        /// <param name="cancellationToken">Cancellation token for users.db, credentials.db, ledger, and outbox work.</param>
        /// <returns>
        /// Applied when one provisional credit and ledger entry were persisted, AlreadyAdded when a prior official or
        /// provisional settlement already credited the row, or another result when the payment/user is invalid.
        /// </returns>
        /// <remarks>
        /// This is intentionally restricted to wallet charges. It does not create tenant accounts and it does not
        /// overwrite the provider's pending status. A later official HooshPay paid callback is reconciled by
        /// <see cref="RecordProviderConfirmationAfterProvisionalAsync"/> without another balance mutation or outbox row.
        /// Its one provisional confirmation includes the actual credited receipt balance and the same purchase/
        /// renewal requirement; it never activates an account or adds a second notice on official reconciliation.
        /// </remarks>
        /// <example><code>var result = await service.ApplyProvisionalWalletPaymentAsync(payment, admin.Id, cancellationToken: token);</code></example>
            /// <exception cref="InvalidOperationException">The verified amount, origin or approval conflicts with the wallet evidence.</exception>
        public async Task<NowPaymentsSettlementResult> ApplyProvisionalWalletPaymentAsync(
            HooshPayPaymentInfo payment,
            long approvedByTelegramUserId,
            long? notifyChatId = null,
            CancellationToken cancellationToken = default)
        {
            var _workflow = new UserWorkflowStore(_userDbContextFactory);
            if (payment == null)
                return NowPaymentsSettlementResult.NotFound();

            if (!IsWalletChargePayment(payment))
                return NowPaymentsSettlementResult.InvalidAmount();

            using var walletSettlementGateLease = await WalletSettlementGate.EnterAsync(payment.Id.ToString(CultureInfo.InvariantCulture), cancellationToken);
            try
            {
                // Reload after the payment-keyed gate: another bot or webhook may have committed while this caller waited.
                payment = await _workflow.ReadAsync(async db => await db.HooshPayPaymentInfos.SingleAsync(x => x.Id == payment.Id, cancellationToken));
                await _workflow.ReloadAsync(payment, cancellationToken);
                var credUser = await _credentialsDbContext.GetUserStatusWithId(payment.TelegramUserId);
                if (credUser == null)
                    return NowPaymentsSettlementResult.UserNotFound();

                if (payment.IsAddedToBalance)
                    return NowPaymentsSettlementResult.AlreadyAdded(credUser.AccountBalance);

                var walletReceipt = await _credentialsDbContext.CreditPaymentAsync(
                    WalletCreditTargets.From(payment), cancellationToken, administrator: approvedByTelegramUserId);
                if (walletReceipt == null)
                    return NowPaymentsSettlementResult.UserNotFound();
                var beforeBalance = walletReceipt.BeforeBalance;
                var afterBalance = walletReceipt.AfterBalance;

                // Keep provider status intact: this flag records a financial exception, not a fake HooshPay confirmation.
                payment.IsAddedToBalance = true;
                payment.IsProvisionallyApproved = true;
                payment.ProvisionalApprovedAtUtc = DateTime.UtcNow;
                payment.ProvisionalApprovedByTelegramUserId = approvedByTelegramUserId;
                payment.BalanceBefore = beforeBalance;
                payment.BalanceAfter = afterBalance;
                payment.SettledAtUtc = DateTime.UtcNow;
                // A later official confirmation reuses this credit and must not enqueue a second customer message.
                var notificationChatId = notifyChatId.GetValueOrDefault(payment.WalletOriginBotType == BotInstanceTypes.Tenant ? payment.ChatId : credUser.ChatID);
                _workflow.Add(
                    PaymentSettlementNotification.CreateWalletCredit(
                        provider: "hooshpay",
                        providerPaymentId: payment.Id,
                        botId: payment.BotId,
                        telegramUserId: payment.TelegramUserId,
                        chatId: notificationChatId,
                        amountToman: payment.AmountToman,
                        messageText: $"اعتبار کیف پول شما به میزان {payment.AmountToman.FormatCurrency()} به صورت موقت توسط مدیر تایید و افزایش یافت.\n" +
                                     "پس از تایید نهایی HooshPay، وضعیت درگاه نیز ثبت می‌شود.",
                        createdAtUtc: payment.SettledAtUtc.Value, botType: payment.WalletOriginBotType, balanceAfter: afterBalance,
                        walletOriginTelegramBotId: payment.WalletOriginTelegramBotId));
                await _workflow.SaveAsync(cancellationToken);

                await _walletLedgerService.RecordAsync(
                    payment.TelegramUserId,
                    WalletLedgerDirections.Credit,
                    payment.AmountToman,
                    beforeBalance,
                    afterBalance,
                    WalletLedgerReasons.WalletCharge,
                    provider: "hooshpay_provisional_admin",
                    referenceType: nameof(HooshPayPaymentInfo),
                    referenceId: payment.Id.ToString(CultureInfo.InvariantCulture),
                    orderId: payment.OrderId,
                    description: $"HooshPay provisional wallet charge approved by {approvedByTelegramUserId}",
                    botId: payment.BotId,
                    botUsername: payment.BotUsername,
                    botType: payment.WalletOriginBotType,
                    idempotencyKey: $"payment:hooshpay:{payment.Id}:credit",
                    cancellationToken: cancellationToken);
                using (_botContextAccessor.Push(CreatePaymentBotContext(payment)))
                {
                    LogPayment(
                        payment,
                        credUser,
                        beforeBalance,
                        afterBalance,
                        "admin-provisional");
                }

                return NowPaymentsSettlementResult.Applied(
                    beforeBalance,
                    afterBalance);
            }
            finally
            {
                walletSettlementGateLease.Dispose();
            }
        }

        /// <summary>
        /// Presents one officially paid HooshPay wallet charge to the global owned-bot referral engine.
        /// </summary>
        /// <param name="payment">Officially paid wallet row whose immutable origin is passed through so tenant charges cannot earn owned referral rewards.</param>
        /// <param name="cancellationToken">Cancellation token for referral persistence and fail-soft notifications.</param>
        /// <returns>A task that completes after rewards are applied or safely persisted for reconciliation.</returns>
        /// <remarks>Use the original bot and credited wallet amount in toman, not a later profile or provider total. The reward has its own replay protection; retrying it must not credit principal again.</remarks>
        /// <example><code>await ProcessReferralAsync(payment, token);</code></example>
        private Task ProcessReferralAsync(HooshPayPaymentInfo payment, CancellationToken cancellationToken)
        {
            return _referralService.ProcessFinalOwnedWalletPaymentAsync(
                new ReferralPaymentSource(
                    "hooshpay",
                    payment.PaymentPurpose,
                    GetReferralProviderPaymentId(payment),
                    payment.BotId,
                    payment.WalletOriginBotType,
                    payment.TelegramUserId,
                    payment.AmountToman,
                    payment.SettledAtUtc ?? payment.PaidAtUtc ?? DateTime.UtcNow,
                    payment.IsAddedToBalance,
                    HooshPayStatuses.IsPaid(payment.PaymentStatus),
                    payment.IsProvisionallyApproved),
                cancellationToken);
        }

        /// <summary>
        /// Ensures an officially paid HooshPay wallet charge has one idempotent users.db ledger entry.
        /// </summary>
        /// <param name="payment">Official, non-provisional wallet-charge row.</param>
        /// <param name="beforeBalance">Authoritative wallet balance in Iranian toman before the provider credit.</param>
        /// <param name="afterBalance">Authoritative wallet balance in Iranian toman after the provider credit.</param>
        /// <param name="cancellationToken">Cancellation token for users.db audit persistence.</param>
        /// <returns>A task returning the existing or newly persisted ledger row.</returns>
        /// <remarks>
        /// Repeated official callbacks use this method to recover a crash after balance/payment persistence but before
        /// ledger insertion. Provisional admin credits deliberately use their separate provider and key.
        /// </remarks>
        private Task<WalletLedgerEntry> EnsureOriginalLedgerAsync(
            HooshPayPaymentInfo payment,
            long beforeBalance,
            long afterBalance,
            CancellationToken cancellationToken)
        {
            var sourcePaymentKey = ReferralService.BuildSourcePaymentKey(
                "hooshpay",
                TenantBotPaymentPurposes.WalletCharge,
                GetReferralProviderPaymentId(payment));
            return _walletLedgerService.RecordAsync(
                payment.TelegramUserId,
                WalletLedgerDirections.Credit,
                payment.AmountToman,
                beforeBalance,
                afterBalance,
                WalletLedgerReasons.WalletCharge,
                provider: "hooshpay",
                referenceType: nameof(HooshPayPaymentInfo),
                referenceId: payment.Id.ToString(CultureInfo.InvariantCulture),
                orderId: payment.OrderId,
                description: "HooshPay wallet charge",
                botId: payment.BotId,
                botUsername: payment.BotUsername,
                botType: payment.WalletOriginBotType,
                idempotencyKey: $"payment:hooshpay:{payment.Id}:credit",
                cancellationToken: cancellationToken);
        }

        /// <summary>
        /// Selects the strongest stable HooshPay identifier for wallet and referral idempotency keys.
        /// </summary>
        /// <param name="payment">Local HooshPay row containing provider and local identifiers.</param>
        /// <returns>Invoice uid, order id, or local row id in that precedence order.</returns>
        /// <remarks>Use the recorded invoice identity across retries. A Telegram update or notification ID changes on redelivery and is not a substitute.</remarks>
        /// <example><code>var reference = GetReferralProviderPaymentId(payment);</code></example>
        private static string GetReferralProviderPaymentId(HooshPayPaymentInfo payment)
        {
            if (!string.IsNullOrWhiteSpace(payment.InvoiceUid))
                return payment.InvoiceUid.Trim();
            if (!string.IsNullOrWhiteSpace(payment.OrderId))
                return payment.OrderId.Trim();
            return payment.Id.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Records the one-time official HooshPay confirmation that arrives after a provisional wallet credit.
        /// </summary>
        /// <param name="payment">
        /// HooshPay payment row whose provider status has already been refreshed to <c>paid</c> by IPN or a verified
        /// invoice lookup.
        /// </param>
        /// <param name="source">Provider confirmation source, such as <c>ipn</c>, <c>admin-check</c>, or <c>manual-check</c>.</param>
        /// <param name="cancellationToken">Cancellation token for users.db and logger work.</param>
        /// <returns>
        /// <c>true</c> when the official reconciliation timestamp and audit log were written; <c>false</c> when the
        /// row was not provisional, was not yet provider-paid, or had already been reconciled.
        /// </returns>
        /// <remarks>
        /// No wallet or ledger mutation occurs here. The method records HooshPay's official proof and stages any
        /// positive invoice-time campaign promise for the independent wallet reconciliation worker.
        /// </remarks>
        public async Task<bool> RecordProviderConfirmationAfterProvisionalAsync(
            HooshPayPaymentInfo payment,
            string source,
            CancellationToken cancellationToken = default)
        {
            var _workflow = new UserWorkflowStore(_userDbContextFactory);
            if (payment == null ||
                !payment.IsProvisionallyApproved ||
                !payment.IsAddedToBalance ||
                !HooshPayStatuses.IsPaid(payment.PaymentStatus) ||
                payment.ProviderConfirmedAfterProvisionalAtUtc.HasValue)
            {
                return false;
            }

            using var walletSettlementGateLease = await WalletSettlementGate.EnterAsync(payment.Id.ToString(CultureInfo.InvariantCulture), cancellationToken);
            try
            {
                // Reload after the payment-keyed gate: another bot or webhook may have committed while this caller waited.
                payment = await _workflow.ReadAsync(async db => await db.HooshPayPaymentInfos.SingleAsync(x => x.Id == payment.Id, cancellationToken));
                await _workflow.ReloadAsync(payment, cancellationToken);
                if (payment.ProviderConfirmedAfterProvisionalAtUtc.HasValue)
                    return false;

                payment.ProviderConfirmedAfterProvisionalAtUtc = DateTime.UtcNow;
                await WalletChargeCampaignService.StageProvisionalConfirmationAsync(_workflow, _credentialsDbContext,
                    "hooshpay", payment.Id, payment.BotId, cancellationToken);
                payment.UpdatedAtUtc = DateTime.UtcNow;
                await _workflow.SaveAsync(cancellationToken);

                var credUser = await _credentialsDbContext.GetUserStatusWithId(payment.TelegramUserId);
                using (_botContextAccessor.Push(CreatePaymentBotContext(payment)))
                {
                    LogProviderConfirmationAfterProvisional(payment, credUser, source);
                }

                return true;
            }
            finally
            {
                walletSettlementGateLease.Dispose();
            }
        }

        /// <summary>
        /// Writes the HooshPay wallet-charge settlement log to the configured logger channel.
        /// </summary>
        /// <param name="payment">Settled payment row.</param>
        /// <param name="credUser">Wallet user shown in the log.</param>
        /// <param name="beforeBalance">Wallet balance before settlement.</param>
        /// <param name="afterBalance">Wallet balance after settlement.</param>
        /// <param name="source">Settlement source shown in the log.</param>
        /// <remarks>Tenant central top-ups are reported by TenantWalletOwnerTopUpMirrorService using both immutable receipts;
        /// this legacy formatter remains for owned payments and existing provisional exceptions.</remarks>
        private void LogPayment(
            HooshPayPaymentInfo payment,
            CredUser credUser,
            long beforeBalance,
            long afterBalance,
            string source)
        {
            // Tenant central top-ups emit one receipt-backed report through the shared mirror service.
            if (payment.WalletOriginBotType == BotInstanceTypes.Tenant && _ownerTopUpMirror != null && source != "admin-provisional") return;
            var userSummary = TelegramUserLinkFormatter.HtmlSummary(credUser);
            if (string.IsNullOrWhiteSpace(userSummary))
                userSummary = $"👤 کاربر: <code>{Html(payment.TelegramUserId.ToString())}</code>";

            var logMessage = "✅ پرداخت ریالی HooshPay تایید شد\n\n" +
                             $"{userSummary}\n\n" +
                             $"💰 مبلغ شارژ: <code>{Html(payment.AmountToman.FormatCurrency())}</code>\n" +
                             $"💳 مبلغ پرداختی کاربر: <code>{Html(payment.PayableAmountToman.FormatCurrency())}</code>\n" +
                             $"🧾 کارمزد: <code>{Html(payment.FeeAmountToman.FormatCurrency())}</code>\n" +
                             $"📌 وضعیت: <code>{Html(payment.PaymentStatus)}</code>\n" +
                             $"🧾 Order ID: <code>{Html(payment.OrderId)}</code>\n" +
                             $"🧾 Invoice UID: <code>{Html(payment.InvoiceUid)}</code>\n" +
                             $"🔎 Tracking code: <code>{Html(payment.TrackingCode)}</code>\n\n" +
                             $"💳 موجودی قبل: <code>{Html(beforeBalance.FormatCurrency())}</code>\n" +
                             $"💳 موجودی بعد: <code>{Html(afterBalance.FormatCurrency())}</code>\n" +
                             $"📡 منبع تایید: <code>{Html(source)}</code>\n" +
                             $"🕒 زمان ثبت: <code>{Html(DateTime.UtcNow.AddMinutes(210).ConvertToHijriShamsi())}</code>";

            _logger.LogPayment(logMessage);
        }

        /// <summary>
        /// Sends the central audit log when HooshPay officially confirms a previously provisional wallet credit.
        /// </summary>
        /// <param name="payment">Provisionally credited payment that has now received the provider-paid status.</param>
        /// <param name="credUser">Wallet owner shown in the audit message, when still present in credentials.db.</param>
        /// <param name="source">IPN or manual-check source that observed the official provider confirmation.</param>
        /// <remarks>
        /// The log deliberately states that no second balance credit was applied. This makes reconciliation visible to
        /// administrators without misleading them into thinking the same invoice was settled twice.
        /// </remarks>
        private void LogProviderConfirmationAfterProvisional(
            HooshPayPaymentInfo payment,
            CredUser credUser,
            string source)
        {
            var userSummary = TelegramUserLinkFormatter.HtmlSummary(credUser);
            if (string.IsNullOrWhiteSpace(userSummary))
                userSummary = $"👤 کاربر: <code>{Html(payment.TelegramUserId.ToString())}</code>";

            var message = "ℹ️ HooshPay پرداخت موقت را بعداً تایید کرد\n\n" +
                          userSummary + "\n\n" +
                          $"🧾 Order ID: <code>{Html(payment.OrderId)}</code>\n" +
                          $"🧾 Invoice UID: <code>{Html(payment.InvoiceUid)}</code>\n" +
                          $"💰 مبلغ شارژ: <code>{Html(payment.AmountToman.FormatCurrency())}</code>\n" +
                          $"📌 وضعیت رسمی درگاه: <code>{Html(payment.PaymentStatus)}</code>\n" +
                          $"👨‍💼 تایید موقت توسط: <code>{payment.ProvisionalApprovedByTelegramUserId}</code>\n" +
                          $"📡 منبع تایید رسمی: <code>{Html(source)}</code>\n" +
                          "🔒 کیف پول و ledger دوباره شارژ نشدند.";

            _logger.LogPayment(message);
        }

        /// <summary>
        /// Determines whether a HooshPay row is a bot wallet charge rather than a tenant storefront order.
        /// </summary>
        /// <param name="payment">Local HooshPay payment row to classify.</param>
        /// <returns>
        /// <c>true</c> for current wallet-charge rows and legacy rows without a purpose value; otherwise <c>false</c>.
        /// </returns>
        /// <remarks>
        /// Legacy pre-tenant rows have a null purpose and must remain compatible with normal wallet settlement.
        /// </remarks>
        private static bool IsWalletChargePayment(HooshPayPaymentInfo payment)
            => PaymentPurposePolicy.CanSettleAsWalletCharge(payment?.PaymentPurpose);

        /// <summary>
        /// Encodes text before inserting it into Telegram HTML messages.
        /// </summary>
        /// <param name="value">Raw text that may contain HTML-sensitive characters.</param>
        /// <returns>HTML-encoded text; null becomes an empty string.</returns>
        /// <remarks>Escape display values once. Encoding markup is not redaction; keep credentials and provider payloads out of messages.</remarks>
        /// <example><code>var escaped = Html(displayName);</code></example>
        private static string Html(string value)
        {
            return System.Net.WebUtility.HtmlEncode(value ?? string.Empty);
        }

        /// <summary>
        /// Builds a bot runtime context from the bot metadata stored on the payment row.
        /// </summary>
        /// <param name="payment">Payment row that contains <c>BotId</c>.</param>
        /// <returns>Runtime context used while writing the central settlement audit through the originating bot.</returns>
        /// <remarks>Use the persisted origin during asynchronous confirmation. Selecting this log context does not authorize a wallet operation.</remarks>
        /// <example><code>var context = CreatePaymentBotContext(payment);</code></example>
        private BotRuntimeContext CreatePaymentBotContext(HooshPayPaymentInfo payment)
        {
            var bot = _botRegistry.GetById(payment.BotId);
            return new BotRuntimeContext
            {
                Config = bot,
                Client = _botClientProvider.GetClient(bot?.Id)
            };
        }
    }
}
