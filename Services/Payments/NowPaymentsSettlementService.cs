using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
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

    /// <summary>Settles authoritative and verified partial NOWPayments top-ups using one wallet receipt per payment.</summary>
    /// <remarks>Tenant direct orders cannot credit wallets. Receipt, payment projection, ledger and notification are separately recoverable effects.</remarks>
    public class NowPaymentsSettlementService
    {
        /// <summary>
        /// Serializes local NOWPayments wallet settlement while database uniqueness remains the cross-process guard.
        /// </summary>
        private static readonly AsyncKeyedGate WalletSettlementGate = new();

        /// <summary>
        /// Acquires the per-invoice synchronization lease shared between wallet settlement and signed IPN persistence.
        /// </summary>
        /// <param name="paymentId">Internal <see cref="SwapinoPaymentInfo.Id"/> database identifier.</param>
        /// <param name="cancellationToken">Cancellation token while waiting for an in-flight writer on the same invoice.</param>
        /// <returns>An exclusive disposable lease; callers must release it before invoking settlement methods to avoid re-entry.</returns>
        /// <remarks>
        /// Prevents a concurrent NOWPayments IPN save from advancing the SQLite row version between a partial or
        /// finished wallet credit and its payment-row commit.
        /// </remarks>
        internal static Task<IDisposable> EnterPaymentGateAsync(int paymentId, CancellationToken cancellationToken = default) =>
            WalletSettlementGate.EnterAsync(paymentId.ToString(CultureInfo.InvariantCulture), cancellationToken);
        private readonly UserDbContextFactory _userDbContextFactory;
        private readonly CredentialsStore _credentialsDbContext;
        private readonly BotClientProvider _botClientProvider;
        private readonly BotRegistry _botRegistry;
        private readonly BotContextAccessor _botContextAccessor;
        private readonly WalletLedgerService _walletLedgerService;
        /// <summary>Applies global owned-bot rewards only after a final original NOWPayments credit.</summary>
        private readonly ReferralService _referralService;
        private readonly TenantWalletOwnerTopUpMirrorService _ownerTopUpMirror;
        private readonly NowPayments _nowPayments;
        private readonly ILogger<NowPaymentsSettlementService> _logger;

        /// <summary>
        /// Creates the settlement service that applies verified NOWPayments wallet charges.
        /// </summary>
        /// <param name="userDbContext">Factory for operation-owned users.db contexts. Detached input rows are reloaded before writes.</param>
        /// <param name="credentialsDbContext">credentials.db context that owns shared wallet balances.</param>
        /// <param name="botClientProvider">Resolves the originating bot client used only for central log attribution.</param>
        /// <param name="botRegistry">Runtime bot registry used to resolve the payment's bot context for logging.</param>
        /// <param name="botContextAccessor">Async-local context accessor used while sending payment logs.</param>
        /// <param name="walletLedgerService">Append-only ledger writer for successful wallet credits.</param>
        /// <param name="referralService">Global owned-bot referral settlement invoked after the original final credit.</param>
        /// <param name="nowPayments">NOWPayments API client used to re-check provider status during manual admin checks.</param>
        /// <param name="logger">Application logger for diagnostics that should not mutate payment state.</param>
        /// <remarks>
        /// The service never treats an admin-entered order id as proof of payment. Manual confirmation first
        /// refreshes provider status through <paramref name="nowPayments"/> and only credits the wallet when
        /// NOWPayments reports a paid status.
        /// </remarks>
        /// <param name="ownerTopUpMirror">Optional idempotent tenant owner credit for a verified customer top-up from the original store; never used for a direct order.</param>
        public NowPaymentsSettlementService(
            UserDbContextFactory userDbContext,
            CredentialsStore credentialsDbContext,
            BotClientProvider botClientProvider,
            BotRegistry botRegistry,
            BotContextAccessor botContextAccessor,
            WalletLedgerService walletLedgerService,
            ReferralService referralService,
            NowPayments nowPayments,
            ILogger<NowPaymentsSettlementService> logger,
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
            _nowPayments = nowPayments;
            _logger = logger;
        }

        /// <summary>
        /// Applies one final provider-paid origin-attributed wallet charge under the payment-row guard and then processes referral rewards.
        /// </summary>
        /// <param name="payment">Tracked NOWPayments wallet-charge row with a final paid provider status.</param>
        /// <param name="source">Non-secret settlement source such as IPN, return check, or admin provider re-check.</param>
        /// <param name="notifyChatId">Optional Telegram chat id override used only for the success notification.</param>
        /// <param name="cancellationToken">Cancellation token for both databases, ledger, referral, and outbox work.</param>
        /// <returns>
        /// Applied with original before/after balances, AlreadyAdded for an idempotent replay, ProviderNotPaid when
        /// the row is not a final wallet charge, or a missing-user result without mutation.
        /// </returns>
        /// <remarks>
        /// Per-invoice receipts prevent duplicate credits. Repeated full IPNs can repair a missing ledger and
        /// replay eligible referral work. A full event after a committed partial receipt cannot turn it into
        /// an eligible campaign or referral. Direct tenant orders and provisional credits are excluded.
        /// The first credit marker saves with either its unique outbox row or its official campaign promise; partial
        /// crypto credit cannot release the latter. Telegram retries have no wallet or settlement dependency.
        /// The single combined customer confirmation includes the committed wallet receipt balance and explains that
        /// credit can buy or renew an account; funding alone does not activate it or change its status.
        /// </remarks>
        /// <example><code>var result = await service.ApplyFinishedPaymentAsync(payment, "ipn", cancellationToken: token);</code></example>
        /// <exception cref="InvalidOperationException">The verified amount, origin or approval conflicts with the wallet evidence.</exception>
        public async Task<NowPaymentsSettlementResult> ApplyFinishedPaymentAsync(
            SwapinoPaymentInfo payment,
            string source,
            long? notifyChatId = null,
            CancellationToken cancellationToken = default)
        {
            var _workflow = new UserWorkflowStore(_userDbContextFactory);
            if (payment == null)
                return NowPaymentsSettlementResult.NotFound();

            if (!PaymentPurposePolicy.CanSettleAsWalletCharge(payment.PaymentPurpose, allowBlankLegacy: false) ||
                !NowPaymentsStatuses.IsPaid(payment.PaymentStatus))
            {
                return NowPaymentsSettlementResult.ProviderNotPaid();
            }

            using var walletSettlementGateLease = await WalletSettlementGate.EnterAsync(payment.Id.ToString(CultureInfo.InvariantCulture), cancellationToken);
            try
            {
                // Reload after the payment-keyed gate: another bot or webhook may have committed while this caller waited.
                payment = await _workflow.ReadAsync(async db => await db.SwapinoPaymentInfos.SingleAsync(x => x.Id == payment.Id, cancellationToken));
                await _workflow.ReloadAsync(payment, cancellationToken);
                if (payment.TenantBotOrderId.HasValue || !PaymentPurposePolicy.CanSettleAsWalletCharge(payment.PaymentPurpose, allowBlankLegacy: false) ||
                    !NowPaymentsStatuses.IsPaid(payment.PaymentStatus))
                    return NowPaymentsSettlementResult.ProviderNotPaid();
                var credUser = await _credentialsDbContext.GetUserStatusWithId(payment.TelegramUserId);
                if (credUser == null)
                    return NowPaymentsSettlementResult.UserNotFound();

                if (payment.IsAddedToBalance)
                {
                    await EnsureOriginalLedgerAsync(
                        payment,
                        payment.BalanceBefore ?? (credUser.AccountBalance - payment.AmountToman),
                        payment.BalanceAfter ?? credUser.AccountBalance,
                        cancellationToken);
                    if (payment.ErrorCode != "partial_settlement")
                        await ProcessReferralAsync(payment, isProvisional: false, cancellationToken);
                    if (_ownerTopUpMirror != null)
                        await _ownerTopUpMirror.EnsureAsync("nowpayments", payment.Id, payment.BotId, payment.BotUsername,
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
                // Persist delivery with the first-credit marker; retries never call this financial service.
                var notificationChatId = notifyChatId.GetValueOrDefault(payment.WalletOriginBotType == BotInstanceTypes.Tenant ? payment.ChatId : credUser.ChatID);
                await WalletChargeCampaignService.StageOfficialCreditAsync(_workflow,
                    PaymentSettlementNotification.CreateWalletCredit(
                        provider: "nowpayments",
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

                // Referral runs only after the original wallet credit and its audit ledger are available.
                await ProcessReferralAsync(payment, isProvisional: false, cancellationToken);
                if (_ownerTopUpMirror != null)
                    await _ownerTopUpMirror.EnsureAsync("nowpayments", payment.Id, payment.BotId, payment.BotUsername,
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
        /// Credits a verified partial NOWPayments amount exactly once without creating referral eligibility.
        /// </summary>
        /// <param name="payment">Tracked NOWPayments wallet row approved for partial settlement.</param>
        /// <param name="creditedAmountToman">Positive whole toman matching the persisted partial transfer, not a client-selected amount.</param>
        /// <param name="source">Non-secret settlement audit source.</param>
        /// <param name="notifyChatId">Optional Telegram chat id override for the partial-credit notification.</param>
        /// <param name="cancellationToken">Cancellation token for wallet, payment row, ledger, and outbox work.</param>
        /// <returns>Applied once, AlreadyAdded for a replay, ProviderNotPaid for a superseded status,
        /// InvalidAmount for a changed offer, or UserNotFound if no wallet exists.</returns>
        /// <remarks>
        /// Partial payments share the invoice's wallet and ledger key with final settlement but never
        /// consume referral eligibility. One notification is enqueued with the first-credit marker.
        /// A webhook may have superseded the offer while waiting. Refresh status and recompute under the
        /// invoice lease; reject changed amounts without consuming the credit key.
        /// The combined confirmation preserves the partial-payment fact, includes the committed wallet receipt balance,
        /// and explains that funding alone does not activate an account or change its status before purchase or renewal.
        /// </remarks>
        /// <example><code>var result = await service.ApplyPartialPaymentAsync(payment, verifiedPartialAmountToman, "customer-check", cancellationToken: token);</code></example>
        /// <exception cref="InvalidOperationException">The verified amount, origin or approval conflicts with the wallet evidence.</exception>
        public async Task<NowPaymentsSettlementResult> ApplyPartialPaymentAsync(
            SwapinoPaymentInfo payment,
            long creditedAmountToman,
            string source,
            long? notifyChatId = null,
            CancellationToken cancellationToken = default)
        {
            var _workflow = new UserWorkflowStore(_userDbContextFactory);
            if (payment == null)
                return NowPaymentsSettlementResult.NotFound();

            if (creditedAmountToman <= 0)
                return NowPaymentsSettlementResult.InvalidAmount();

            // Direct tenant orders must never be converted into partial customer wallet credits.
            if (!PaymentPurposePolicy.CanSettleAsWalletCharge(payment.PaymentPurpose, allowBlankLegacy: false))
                return NowPaymentsSettlementResult.ProviderNotPaid();

            using var paymentLease = await WalletSettlementGate.EnterAsync(payment.Id.ToString(CultureInfo.InvariantCulture), cancellationToken);
            payment = await _workflow.ReadAsync(async db => await db.SwapinoPaymentInfos.SingleAsync(x => x.Id == payment.Id, cancellationToken));
            await _workflow.ReloadAsync(payment, cancellationToken);
            if (payment.TenantBotOrderId.HasValue || !PaymentPurposePolicy.CanSettleAsWalletCharge(payment.PaymentPurpose, allowBlankLegacy: false))
                return NowPaymentsSettlementResult.ProviderNotPaid();

            var credUser = await _credentialsDbContext.GetUserStatusWithId(payment.TelegramUserId);
            if (credUser == null)
                return NowPaymentsSettlementResult.UserNotFound();

            if (payment.IsAddedToBalance)
                return NowPaymentsSettlementResult.AlreadyAdded(credUser.AccountBalance);

            // Authorization comes from the current snapshot, not the value computed before the lease.
            var data = payment.GetNowPaymentsData();
            if (!NowPaymentsStatuses.IsPartiallyPaid(payment.PaymentStatus) ||
                !NowPaymentsStatuses.IsPartiallyPaid(data.PaymentStatus) ||
                string.IsNullOrWhiteSpace(payment.PaymentId) || payment.PaymentId != data.PaymentId ||
                payment.OrderId != data.OrderId || payment.InvoiceId != data.InvoiceId)
                return NowPaymentsSettlementResult.ProviderNotPaid();
            if (payment.PartialQuote(data).Toman != creditedAmountToman)
                return NowPaymentsSettlementResult.InvalidAmount();

            var originalAmountToman = payment.AmountToman;
            var walletReceipt = await _credentialsDbContext.CreditPaymentAsync(
                WalletCreditTargets.From(payment), cancellationToken, partialToman: creditedAmountToman);
            if (walletReceipt == null)
                return NowPaymentsSettlementResult.UserNotFound();
            var beforeBalance = walletReceipt.BeforeBalance;
            var afterBalance = walletReceipt.AfterBalance;

            payment.AmountToman = creditedAmountToman;
            payment.IsAddedToBalance = true;
            payment.BalanceBefore = beforeBalance;
            payment.BalanceAfter = afterBalance;
            payment.SettledAtUtc = DateTime.UtcNow;
            payment.ErrorCode = "partial_settlement";
            payment.ErrorMessage = $"Partial crypto payment credited. OriginalAmountToman={originalAmountToman}, CreditedAmountToman={creditedAmountToman}";
            payment.RawResponseJson = JsonConvert.SerializeObject(new
            {
                partial_settlement = true,
                source,
                original_amount_toman = originalAmountToman,
                credited_amount_toman = creditedAmountToman,
                settled_at_utc = payment.SettledAtUtc,
                order_id = payment.OrderId,
                payment_id = payment.PaymentId,
                invoice_id = payment.InvoiceId,
                payment_status = payment.PaymentStatus
            }, Formatting.None);

            // Partial settlement is still a one-time wallet credit and owns exactly one durable customer message.
            var notificationChatId = notifyChatId.GetValueOrDefault(payment.WalletOriginBotType == BotInstanceTypes.Tenant ? payment.ChatId : credUser.ChatID);
            _workflow.Add(
                PaymentSettlementNotification.CreateWalletCredit(
                    provider: "nowpayments",
                    providerPaymentId: payment.Id,
                    botId: payment.BotId,
                    telegramUserId: payment.TelegramUserId,
                    chatId: notificationChatId,
                    amountToman: payment.AmountToman,
                    messageText: $"اعتبار کیف پول شما بابت پرداخت جزئی به میزان {payment.AmountToman.FormatCurrency()} افزایش یافت.",
                    createdAtUtc: payment.SettledAtUtc.Value, botType: payment.WalletOriginBotType, balanceAfter: afterBalance,
                        walletOriginTelegramBotId: payment.WalletOriginTelegramBotId));

            await _workflow.SaveAsync(cancellationToken);

            await _walletLedgerService.RecordAsync(
                payment.TelegramUserId,
                WalletLedgerDirections.Credit,
                creditedAmountToman,
                beforeBalance,
                afterBalance,
                WalletLedgerReasons.WalletCharge,
                provider: "nowpayments_partial",
                referenceType: nameof(SwapinoPaymentInfo),
                referenceId: payment.Id.ToString(CultureInfo.InvariantCulture),
                orderId: payment.OrderId,
                description: "NOWPayments partial wallet charge",
                botId: payment.BotId,
                botUsername: payment.BotUsername,
                botType: payment.WalletOriginBotType,
                idempotencyKey: $"payment:nowpayments:{payment.Id}:credit",
                cancellationToken: cancellationToken);
            if (_ownerTopUpMirror != null)
                await _ownerTopUpMirror.EnsureAsync("nowpayments", payment.Id, payment.BotId, payment.BotUsername,
                    payment.WalletOriginBotType, payment.TenantOwnerTelegramUserId, payment.TelegramUserId,
                    creditedAmountToman, cancellationToken);
            using (_botContextAccessor.Push(CreatePaymentBotContext(payment)))
            {
                LogPayment(payment, credUser, beforeBalance, afterBalance, source);
            }

            return NowPaymentsSettlementResult.Applied(beforeBalance, afterBalance);
        }

        /// <summary>
        /// Presents one final NOWPayments wallet credit to the global owned-bot referral engine.
        /// </summary>
        /// <param name="payment">Locally settled wallet-charge row.</param>
        /// <param name="isProvisional">Whether the source credit is provisional; NOWPayments callers pass <c>false</c>.</param>
        /// <param name="cancellationToken">Cancellation token for referral persistence and notifications.</param>
        /// <returns>A task that completes after referral work is applied or safely persisted for retry.</returns>
        /// <remarks>Pass partial or provisional status through unchanged: neither is eligible for a final referral. The reward has its own replay protection; retrying it must not credit principal again.</remarks>
        /// <example><code>await ProcessReferralAsync(payment, isProvisional, token);</code></example>
        private Task ProcessReferralAsync(
            SwapinoPaymentInfo payment,
            bool isProvisional,
            CancellationToken cancellationToken)
        {
            return _referralService.ProcessFinalOwnedWalletPaymentAsync(
                new ReferralPaymentSource(
                    "nowpayments",
                    payment.PaymentPurpose,
                    GetReferralProviderPaymentId(payment),
                    payment.BotId,
                    payment.WalletOriginBotType,
                    payment.TelegramUserId,
                    payment.AmountToman,
                    payment.SettledAtUtc ?? payment.PaidAtUtc ?? DateTime.UtcNow,
                    payment.IsAddedToBalance,
                    NowPaymentsStatuses.IsPaid(payment.PaymentStatus),
                    isProvisional),
                cancellationToken);
        }

        /// <summary>
        /// Ensures the original final NOWPayments wallet credit has one matching idempotent ledger entry.
        /// </summary>
        /// <param name="payment">Final wallet-charge row whose original wallet credit already succeeded.</param>
        /// <param name="beforeBalance">Authoritative wallet balance in Iranian toman before the original credit.</param>
        /// <param name="afterBalance">Authoritative wallet balance in Iranian toman after the original credit.</param>
        /// <param name="cancellationToken">Cancellation token for users.db audit persistence.</param>
        /// <returns>A task that completes after the ledger exists.</returns>
        /// <remarks>
        /// Repeated IPNs call this method even when <see cref="SwapinoPaymentInfo.IsAddedToBalance"/> is already true.
        /// This repairs a crash between payment-row persistence and ledger insertion without changing the wallet again.
        /// </remarks>
        private Task<WalletLedgerEntry> EnsureOriginalLedgerAsync(
            SwapinoPaymentInfo payment,
            long beforeBalance,
            long afterBalance,
            CancellationToken cancellationToken)
        {
            var sourcePaymentKey = ReferralService.BuildSourcePaymentKey(
                "nowpayments",
                TenantBotPaymentPurposes.WalletCharge,
                GetReferralProviderPaymentId(payment));
            return _walletLedgerService.RecordAsync(
                payment.TelegramUserId,
                WalletLedgerDirections.Credit,
                payment.AmountToman,
                beforeBalance,
                afterBalance,
                WalletLedgerReasons.WalletCharge,
                provider: "nowpayments",
                referenceType: nameof(SwapinoPaymentInfo),
                referenceId: payment.Id.ToString(CultureInfo.InvariantCulture),
                orderId: payment.OrderId,
                description: "NOWPayments wallet charge",
                botId: payment.BotId,
                botUsername: payment.BotUsername,
                botType: payment.WalletOriginBotType,
                idempotencyKey: $"payment:nowpayments:{payment.Id}:credit",
                cancellationToken: cancellationToken);
        }

        /// <summary>
        /// Selects the strongest stable NOWPayments identifier for referral and wallet idempotency keys.
        /// </summary>
        /// <param name="payment">Local NOWPayments row containing provider and local identifiers.</param>
        /// <returns>Payment id, invoice id, order id, or local row id in that precedence order.</returns>
        /// <remarks>Use the recorded invoice identity across retries. A Telegram update or notification ID changes on redelivery and is not a substitute.</remarks>
        /// <example><code>var reference = GetReferralProviderPaymentId(payment);</code></example>
        private static string GetReferralProviderPaymentId(SwapinoPaymentInfo payment)
        {
            return FirstNonEmpty(
                payment.PaymentId,
                payment.InvoiceId,
                payment.OrderId,
                payment.Id.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Returns the first non-empty identifier supplied by a settlement row.
        /// </summary>
        /// <param name="values">Identifiers ordered from strongest provider id to local fallback.</param>
        /// <returns>A trimmed non-empty identifier.</returns>
        /// <remarks>Supply a stable final fallback, normally the invariant local invoice ID, so recovery never chooses a fresh identifier.</remarks>
        /// <exception cref="InvalidOperationException">No nonblank identifier was supplied.</exception>
        /// <example><code>var reference = FirstNonEmpty(paymentId, invoiceId, orderId);</code></example>
        private static string FirstNonEmpty(params string[] values)
        {
            return values.First(x => !string.IsNullOrWhiteSpace(x)).Trim();
        }

        /// <summary>
        /// Re-checks a NOWPayments row during a super-admin manual confirmation and settles only provider-paid rows.
        /// </summary>
        /// <param name="payment">
        /// Local NOWPayments row selected by order id, payment id, or invoice id. The row may contain only invoice
        /// data when the customer has not completed payment yet.
        /// </param>
        /// <param name="source">Audit source recorded in successful payment logs, such as <c>admin-manual-order</c>.</param>
        /// <param name="notifyChatId">Optional Telegram chat id to notify after successful wallet credit.</param>
        /// <param name="cancellationToken">Cancellation token for provider lookup, database writes, ledger, and Telegram notification.</param>
        /// <returns>
        /// <see cref="NowPaymentsSettlementStatus.Applied"/> when a provider-paid row was credited;
        /// <see cref="NowPaymentsSettlementStatus.AlreadyAdded"/> when it was previously credited;
        /// <see cref="NowPaymentsSettlementStatus.ProviderNotPaid"/> when NOWPayments did not report a paid status.
        /// </returns>
        /// <remarks>
        /// This method replaced the old local force-confirm behavior. It must not set
        /// <see cref="SwapinoPaymentInfo.PaymentStatus"/> to <c>finished</c> unless the status came from NOWPayments.
        /// Incomplete statuses such as <c>waiting</c>, <c>wrongasset</c>, and <c>partially_paid</c> are saved as
        /// diagnostics only and never change wallet balances.
        /// A fresh lookup must agree with the issued identifiers and crypto quote before updating the stored payment.
        /// </remarks>
        /// <example><code>await service.ApplyManualConfirmationAsync(payment, "admin-manual-order", null, token);</code></example>
        /// <exception cref="OperationCanceledException">The caller cancelled the probe or local persistence.</exception>
        public async Task<NowPaymentsSettlementResult> ApplyManualConfirmationAsync(
            SwapinoPaymentInfo payment,
            string source,
            long? notifyChatId = null,
            CancellationToken cancellationToken = default)
        {
            var _workflow = new UserWorkflowStore(_userDbContextFactory);
            if (payment == null)
                return NowPaymentsSettlementResult.NotFound();

            payment = await _workflow.ReadAsync(async db => await db.SwapinoPaymentInfos.SingleAsync(x => x.Id == payment.Id, cancellationToken));

            if (payment.TenantBotOrderId.HasValue ||
                !Adminbot.Domain.Payments.PaymentPurposePolicy.CanSettleAsWalletCharge(payment.PaymentPurpose))
                return NowPaymentsSettlementResult.ProviderNotPaid();

            if (payment.IsAddedToBalance)
                return await ApplyFinishedPaymentAsync(payment, source, notifyChatId, cancellationToken);

            var data = payment.GetNowPaymentsData();
            data.OrderId ??= payment.OrderId;
            data.InvoiceId ??= payment.InvoiceId;
            data.InvoiceUrl ??= payment.InvoiceUrl;

            NowPaymentsPaymentStatusResult remoteStatus = null;
            try
            {
                remoteStatus = await FindRemotePaymentStatusForManualConfirmationAsync(payment, data, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                payment.ErrorCode = "nowpayments_provider_check_failed";
                payment.ErrorMessage = $"Provider inquiry failed ({ex.GetType().Name}).";
                await _workflow.SaveAsync(cancellationToken);
                return NowPaymentsSettlementResult.ProviderNotPaid();
            }

            var proof = payment.VerifyInquiry(data, remoteStatus);
            if (!proof.IsVerified && proof.ErrorCode != "provider_not_paid")
                return NowPaymentsSettlementResult.ProviderNotPaid();
            data.Apply(remoteStatus);
            var providerReportedPaid = proof.IsVerified;

            payment.SetNowPaymentsData(data);
            payment.RawResponseJson = JsonConvert.SerializeObject(new
            {
                manual_confirmation_check = true,
                source,
                checked_at_utc = DateTime.UtcNow,
                order_id = payment.OrderId,
                payment_id = payment.PaymentId ?? data.PaymentId,
                invoice_id = payment.InvoiceId ?? data.InvoiceId,
                remote_status = remoteStatus?.payment_status,
                can_settle = providerReportedPaid
            }, Formatting.None);

            if (!providerReportedPaid)
            {
                payment.ErrorCode = "nowpayments_provider_not_paid";
                payment.ErrorMessage = BuildProviderNotPaidMessage(payment, data, remoteStatus);
                await _workflow.SaveAsync(cancellationToken);
                return NowPaymentsSettlementResult.ProviderNotPaid();
            }

            payment.PaidAtUtc ??= DateTime.UtcNow;
            payment.ErrorCode = null;
            payment.ErrorMessage = null;
            payment.SetNowPaymentsData(data);

            await _workflow.SaveAsync(cancellationToken);
            return await ApplyFinishedPaymentAsync(payment, source, notifyChatId, cancellationToken);
        }

        /// <summary>
        /// Refreshes the provider-side NOWPayments status used by a super-admin manual check.
        /// </summary>
        /// <param name="payment">
        /// Local users.db payment row selected by order id, payment id, or invoice id. The row is not settled by this
        /// method; it is only used to choose the safest provider lookup key.
        /// </param>
        /// <param name="data">
        /// Local serialized NOWPayments data already stored on the payment row. Missing identifiers are read from
        /// both the row and this record before falling back to invoice/order search.
        /// </param>
        /// <param name="cancellationToken">Cancellation token for NOWPayments API calls.</param>
        /// <returns>
        /// The provider status result when NOWPayments can identify the payment; otherwise <c>null</c>. A null result
        /// must be treated as not paid by the caller.
        /// </returns>
        /// <remarks>
        /// Manual confirmation in the bot is a provider re-check, not a local force operation. The method first uses
        /// a concrete payment id when available, then searches recent provider payments by invoice/order id. It never
        /// mutates local status to <c>finished</c> by itself.
        /// </remarks>
        private async Task<NowPaymentsPaymentStatusResult> FindRemotePaymentStatusForManualConfirmationAsync(
            SwapinoPaymentInfo payment,
            NowPaymentsPaymentRecordData data,
            CancellationToken cancellationToken)
        {
            var paymentId = payment.PaymentId ?? data.PaymentId;
            if (!string.IsNullOrWhiteSpace(paymentId))
                return await _nowPayments.GetPaymentStatusAsync(paymentId, cancellationToken);

            return await _nowPayments.FindPaymentStatusByInvoiceOrOrderAsync(
                payment.InvoiceId ?? data.InvoiceId,
                payment.OrderId ?? data.OrderId,
                cancellationToken);
        }

        /// <summary>
        /// Determines whether a NOWPayments provider status is safe to settle locally.
        /// </summary>
        /// <param name="status">
        /// Provider status returned by NOWPayments. Empty or unknown values are treated as not paid because manual
        /// admin checks must never create a local payment confirmation without provider evidence.
        /// </param>
        /// <returns>
        /// <c>true</c> only for provider-paid states accepted by <see cref="NowPaymentsStatuses.IsPaid(string)"/>;
        /// otherwise <c>false</c>.
        /// </returns>
        /// <remarks>
        /// This method exists for the super-admin manual check path. It intentionally rejects incomplete states such
        /// as <c>waiting</c>, <c>confirming</c>, <c>partially_paid</c>, <c>wrongasset</c>, <c>failed</c>,
        /// <c>expired</c>, and missing payment ids. Admins must first force/confirm the invoice inside NOWPayments
        /// and then run the bot check again.
        /// </remarks>
        public static bool CanSettleNowPaymentsStatus(string status)
        {
            return NowPaymentsStatuses.IsPaid(status);
        }

        /// <summary>
        /// Builds the audit message stored on a NOWPayments row when a manual check finds no paid provider status.
        /// </summary>
        /// <param name="payment">Local users.db payment row that the admin attempted to verify.</param>
        /// <param name="data">Merged local and provider data after the remote lookup attempt.</param>
        /// <param name="remoteStatus">Provider response, or <c>null</c> when NOWPayments did not find a payment.</param>
        /// <returns>
        /// A concise diagnostic string safe to show to super-admins and store in users.db.
        /// </returns>
        /// <remarks>
        /// The message deliberately explains the operational rule: incomplete payments must be fixed in
        /// NOWPayments first. It is not sent to users and does not trigger a payment success log.
        /// </remarks>
        private static string BuildProviderNotPaidMessage(
            SwapinoPaymentInfo payment,
            NowPaymentsPaymentRecordData data,
            NowPaymentsPaymentStatusResult remoteStatus)
        {
            var status = remoteStatus?.payment_status ?? "not_found_or_unavailable";
            var paymentId = payment.PaymentId ?? data.PaymentId ?? remoteStatus?.payment_id;
            var invoiceId = payment.InvoiceId ?? data.InvoiceId ?? remoteStatus?.invoice_id;
            return "NOWPayments provider status is not paid; no balance was added. " +
                   $"OrderId={payment.OrderId}; InvoiceId={invoiceId}; PaymentId={paymentId}; " +
                   $"Status={status}; ActuallyPaid={data.ActuallyPaid}; PayCurrency={payment.PayCurrency ?? data.PayCurrency}; " +
                   "Confirm or force the payment inside NOWPayments first, then run the bot check again.";
        }

        /// <summary>Logs owned wallet settlements; tenant settlements use the shared dual-receipt report.</summary>
        /// <param name="payment">Persisted provider invoice with immutable bot origin.</param>
        /// <param name="credUser">Customer profile for display only.</param>
        /// <param name="beforeBalance">Committed customer receipt balance before credit, in toman.</param>
        /// <param name="afterBalance">Committed customer receipt balance after credit, in toman.</param>
        /// <param name="source">Non-secret settlement source label.</param>
        /// <remarks>Tenant reports and owner notifications are emitted after mirror credit; no financial mutation occurs here.</remarks>
        private void LogPayment(
            SwapinoPaymentInfo payment,
            CredUser credUser,
            long beforeBalance,
            long afterBalance,
            string source)
        {
            // Tenant central top-ups emit one receipt-backed report through the shared mirror service.
            if (payment.WalletOriginBotType == BotInstanceTypes.Tenant && _ownerTopUpMirror != null) return;
            var data = payment.GetNowPaymentsData();
            var baseCurrency = payment.BaseCurrency ?? data.PriceCurrency;
            var baseAmount = payment.BaseAmount == 0 ? data.PriceAmount : payment.BaseAmount;
            var payCurrency = payment.PayCurrency ?? data.PayCurrency;
            var payAmount = data.PayAmount == 0 ? payment.OutcomeAmount : data.PayAmount;
            var actuallyPaid = payment.ActuallyPaid == 0 ? data.ActuallyPaid : payment.ActuallyPaid;
            var actuallyPaidAtFiat = payment.ActuallyPaidAtFiat == 0 ? data.ActuallyPaidAtFiat : payment.ActuallyPaidAtFiat;
            var outcomeAmount = payment.OutcomeAmount == 0 ? data.OutcomeAmount : payment.OutcomeAmount;
            var outcomeCurrency = payment.OutcomeCurrency ?? data.OutcomeCurrency;

            var userSummary = TelegramUserLinkFormatter.HtmlSummary(credUser);
            if (string.IsNullOrWhiteSpace(userSummary))
                userSummary = $"👤 کاربر: <code>{Html(payment.TelegramUserId.ToString())}</code>";
            var logMessage = "✅ پرداخت ارز دیجیتال تایید شد\n\n" +
                             $"{userSummary}\n\n" +
                             $"💰 مبلغ شارژ: <code>{Html(payment.AmountToman.FormatCurrency())}</code>\n" +
                             $"💵 ارز مبنا: <code>{Html(FormatDecimal(baseAmount))} {Html(baseCurrency)}</code>\n" +
                             $"🪙 ارز پرداختی: <code>{Html(FormatDecimal(payAmount))} {Html(payCurrency)}</code>\n" +
                             $"✅ مقدار پرداخت‌شده واقعی: <code>{Html(FormatDecimal(actuallyPaid))} {Html(payCurrency)}</code>\n" +
                             $"💲 معادل فیات پرداخت‌شده: <code>{Html(FormatDecimal(actuallyPaidAtFiat))}</code>\n" +
                             $"📤 خروجی NOWPayments: <code>{Html(FormatDecimal(outcomeAmount))} {Html(outcomeCurrency)}</code>\n\n" +
                             $"📌 وضعیت: <code>{Html(data.PaymentStatus ?? payment.PaymentStatus)}</code>\n" +
                             $"🧾 Order ID: <code>{Html(payment.OrderId)}</code>\n" +
                             $"🧾 Invoice ID: <code>{Html(payment.InvoiceId ?? data.InvoiceId)}</code>\n" +
                             $"🧾 Payment ID: <code>{Html(payment.PaymentId ?? data.PaymentId)}</code>\n" +
                             $"🔗 Invoice URL: <code>{Html(payment.InvoiceUrl ?? data.InvoiceUrl)}</code>\n" +
                             $"🔐 Pay address: <code>{Html(payment.PayAddress ?? data.PayAddress)}</code>\n" +
                             $"📥 Payin hash: <code>{Html(payment.PayinHash ?? data.PayinHash)}</code>\n" +
                             $"📤 Payout hash: <code>{Html(payment.PayoutHash ?? data.PayoutHash)}</code>\n\n" +
                             $"💳 موجودی قبل: <code>{Html(beforeBalance.FormatCurrency())}</code>\n" +
                             $"💳 موجودی بعد: <code>{Html(afterBalance.FormatCurrency())}</code>\n" +
                             $"📡 منبع تایید: <code>{Html(source)}</code>\n" +
                             $"🕒 زمان ثبت: <code>{Html(DateTime.UtcNow.AddMinutes(210).ConvertToHijriShamsi())}</code>";

            _logger.LogPayment(logMessage);
        }

        /// <summary>Escapes a value for the HTML payment audit message.</summary>
        /// <param name="value">Optional non-secret display text from the payment or user record.</param>
        /// <returns>HTML-safe text, empty for null. Never use this to expose a secret.</returns>
        /// <remarks>Escape display values once. Encoding markup is not redaction; keep credentials and provider payloads out of messages.</remarks>
        /// <example><code>var escaped = Html(displayName);</code></example>
        private static string Html(string value)
        {
            return System.Net.WebUtility.HtmlEncode(value ?? string.Empty);
        }

        /// <summary>Formats a crypto amount for the audit, without changing its stored precision.</summary>
        /// <param name="value">Provider-reported decimal in the associated crypto currency.</param>
        /// <returns>Invariant text with at most eight fractional digits, not an accounting input.</returns>
        /// <remarks>Formatting rounds the audit display only. The provider comparison must use the original numeric value.</remarks>
        /// <example><code>var displayed = FormatDecimal(payAmount);</code></example>
        private static string FormatDecimal(decimal value)
        {
            return value.ToString("0.########", CultureInfo.InvariantCulture);
        }

        /// <summary>Resolves the original Telegram route for this wallet charge.</summary>
        /// <param name="payment">Required persisted payment carrying its internal runtime bot ID.</param>
        /// <returns>A transient context for the existing owned or tenant bot, not a new receiver.</returns>
        /// <remarks>This lookup has no financial effect and does not select a new wallet beneficiary.</remarks>
        private BotRuntimeContext CreatePaymentBotContext(SwapinoPaymentInfo payment)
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
