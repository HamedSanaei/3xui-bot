using System.Globalization;
using System.Net;
using Adminbot.Domain.Logging;
using Adminbot.Domain.Payments;
using Adminbot.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Telegram.Bot;

namespace Adminbot.Domain;

/// <summary>
/// Credits officially verified or explicitly provisionally approved UniquePay owned-wallet invoices exactly once.
/// </summary>
/// <remarks>
/// Tenant payments are deliberately rejected and routed through <see cref="TenantBotService"/>. Provisional approval
/// is restricted to configured super-admin flows, uses a separate ledger identity, and never creates referral rewards.
/// </remarks>
public sealed class UniquePaySettlementService
{
    private static readonly AsyncKeyedGate SettlementGate = new();
    private readonly AppConfig _configuration;
    private readonly UserDbContextFactory _userDbContextFactory;
    private readonly CredentialsStore _credentialsDbContext;
    private readonly WalletLedgerService _walletLedgerService;
    private readonly ReferralService _referralService;
    private readonly TenantWalletOwnerTopUpMirrorService _ownerTopUpMirror;
    private readonly ILogger<UniquePaySettlementService> _logger;

    /// <summary>
    /// Creates the owned-wallet UniquePay settlement boundary.
    /// </summary>
    /// <param name="configuration">Startup configuration containing the immutable super-admin Telegram allow-list.</param>
    /// <param name="userDbContextFactory">
    /// Factory that creates an independent users.db context for each settlement attempt. A fresh change tracker is
    /// required because reconciliation records provider-paid state through a separate context immediately before
    /// this service claims the wallet credit.
    /// </param>
    /// <param name="credentialsDbContext">credentials.db context containing the shared wallet balance.</param>
    /// <param name="walletLedgerService">Idempotent append-only wallet-ledger writer.</param>
    /// <param name="referralService">Global owned-bot referral engine for final official wallet payments.</param>
    /// <param name="logger">Operational and payment logger; provider credentials are never included.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="userDbContextFactory"/> is null because settlement cannot safely reuse the legacy
    /// singleton users.db change tracker after reconciliation.
    /// </exception>
    /// <remarks>Payment processing owns fresh database contexts; the singleton recovery worker resolves scoped settlement services only within each attempt.</remarks>
    /// <param name="ownerTopUpMirror">Optional idempotent tenant owner credit for a verified customer top-up from the original store; never used for a direct order.</param>
    public UniquePaySettlementService(
        IConfiguration configuration,
        UserDbContextFactory userDbContextFactory,
        CredentialsStore credentialsDbContext,
        WalletLedgerService walletLedgerService,
        ReferralService referralService,
        ILogger<UniquePaySettlementService> logger,
        TenantWalletOwnerTopUpMirrorService ownerTopUpMirror = null)
    {
        _configuration = configuration.Get<AppConfig>() ?? new AppConfig();
        _userDbContextFactory = userDbContextFactory ?? throw new ArgumentNullException(nameof(userDbContextFactory));
        _credentialsDbContext = credentialsDbContext;
        _walletLedgerService = walletLedgerService;
        _referralService = referralService;
        _ownerTopUpMirror = ownerTopUpMirror;
        _logger = logger;
    }

    /// <summary>
    /// Applies a fully verified platform-wallet UniquePay payment exactly once with immutable origin attribution.
    /// </summary>
    /// <param name="payment">Tracked payment already verified against an authoritative check response.</param>
    /// <param name="source">Safe audit source such as customer-check, return-trigger, or reconciliation-worker.</param>
    /// <param name="notifyChatId">Optional Telegram destination override; null uses the saved payment chat.</param>
    /// <param name="cancellationToken">Cancellation token for wallet, database, referral, and outbox work.</param>
    /// <returns>Applied, AlreadyAdded, ProviderNotPaid, UserNotFound, or NotFound.</returns>
    /// <remarks>
    /// The payment-keyed gate, durable wallet receipt, and persisted <see cref="UniquePayPaymentInfo.IsAddedToBalance"/> marker prevent duplicate
    /// wallet mutations when return, customer button, and worker race. The append-only ledger has a second unique key.
    /// Each attempt reloads the payment through an independent users.db context so the paid state written by the
    /// authoritative reconciliation context cannot be hidden by a stale singleton EF Core change tracker. The first
    /// credit marker and either its unique notification or official campaign promise share one users.db save.
    /// Delivery retry cannot call settlement, and the amount used for referral excludes campaign credit.
    /// The one combined customer confirmation includes the committed wallet receipt balance and explains that credit
    /// can buy or renew an account; funding alone does not activate it or change its status.
    /// </remarks>
    /// <example><code>var result = await service.ApplyOfficialPaymentAsync(payment, "customer-check", cancellationToken: token);</code></example>
        /// <exception cref="InvalidOperationException">The verified amount, origin or approval conflicts with the wallet evidence.</exception>
    public async Task<NowPaymentsSettlementResult> ApplyOfficialPaymentAsync(
        UniquePayPaymentInfo payment,
        string source,
        long? notifyChatId = null,
        CancellationToken cancellationToken = default)
    {
        if (payment == null)
            return NowPaymentsSettlementResult.NotFound();
        if (!IsOwnedWalletCharge(payment) ||
            !UniquePayStatuses.IsPaid(payment.PaymentStatus) ||
            !payment.PaidAtUtc.HasValue)
        {
            return NowPaymentsSettlementResult.ProviderNotPaid();
        }

        using var settlementGateLease = await SettlementGate.EnterAsync(payment.Id.ToString(CultureInfo.InvariantCulture), cancellationToken);
        try
        {
            // Reconciliation writes paid state through its own context. A new tracker here is required so a legacy
            // singleton entity cached as pending cannot suppress the durable wallet claim.
            var context = new UserWorkflowStore(_userDbContextFactory);
            var tracked = await context.ReadAsync(async db => await db.UniquePayPaymentInfos
                .FirstOrDefaultAsync(x => x.Id == payment.Id, cancellationToken));
            if (tracked == null)
                return NowPaymentsSettlementResult.NotFound();
            if (!UniquePayStatuses.IsPaid(tracked.PaymentStatus))
                return NowPaymentsSettlementResult.ProviderNotPaid();

            var user = await _credentialsDbContext.GetUserStatusWithId(tracked.TelegramUserId);
            if (user == null)
            {
                tracked.ErrorCode = "wallet_user_not_found";
                tracked.ErrorMessage = "The credentials wallet user was not found.";
                tracked.NextInquiryAtUtc = DateTime.UtcNow.AddMinutes(1);
                tracked.UpdatedAtUtc = DateTime.UtcNow;
                await context.SaveAsync(cancellationToken);
                return NowPaymentsSettlementResult.UserNotFound();
            }

            if (tracked.IsAddedToBalance)
            {
                if (!string.Equals(tracked.SettlementState, UniquePaySettlementStates.Settled, StringComparison.Ordinal))
                {
                    tracked.SettlementState = UniquePaySettlementStates.Settled;
                    tracked.SettlementAttemptId = null;
                    tracked.SettlementStartedAtUtc = null;
                    tracked.UpdatedAtUtc = DateTime.UtcNow;
                    await context.SaveAsync(cancellationToken);
                }
                if (tracked.IsProvisionallyApproved)
                {
                    await EnsureProvisionalLedgerAsync(
                        tracked,
                        tracked.BalanceBefore ?? user.AccountBalance - tracked.BaseAmountToman,
                        tracked.BalanceAfter ?? user.AccountBalance,
                        cancellationToken);
                    await RecordProviderConfirmationAfterProvisionalAsync(
                        context,
                        tracked,
                        user,
                        source,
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
                    await _ownerTopUpMirror.EnsureAsync("uniquepay", tracked.Id, tracked.BotId, tracked.BotUsername,
                        tracked.WalletOriginBotType, tracked.TenantOwnerTelegramUserId, tracked.TelegramUserId,
                        tracked.BaseAmountToman, cancellationToken);
                return NowPaymentsSettlementResult.AlreadyAdded(user.AccountBalance);
            }

            if (await RejectActiveOrAmbiguousClaimAsync(context, tracked, cancellationToken))
                return NowPaymentsSettlementResult.ProviderNotPaid();

            var attemptId = Guid.NewGuid().ToString("N");
            var claimedAtUtc = DateTime.UtcNow;
            var claimed = await context.WriteAsync(async db => await db.UniquePayPaymentInfos
                .Where(x => x.Id == tracked.Id &&
                            !x.IsAddedToBalance &&
                            (x.SettlementState == null || x.SettlementState == UniquePaySettlementStates.Pending))
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.SettlementState, UniquePaySettlementStates.Processing)
                        .SetProperty(x => x.SettlementAttemptId, attemptId)
                        .SetProperty(x => x.SettlementStartedAtUtc, claimedAtUtc)
                        .SetProperty(x => x.UpdatedAtUtc, claimedAtUtc),
                    cancellationToken));
            if (claimed != 1)
            {
                await context.ReloadAsync(tracked, cancellationToken);
                return tracked.IsAddedToBalance
                    ? NowPaymentsSettlementResult.AlreadyAdded(tracked.BalanceAfter ?? user.AccountBalance)
                    : NowPaymentsSettlementResult.ProviderNotPaid();
            }

            await context.ReloadAsync(tracked, cancellationToken);

            var walletReceipt = await _credentialsDbContext.CreditPaymentAsync(
                WalletCreditTargets.From(tracked), cancellationToken);
            if (walletReceipt == null)
            {
                tracked.SettlementState = UniquePaySettlementStates.Pending;
                tracked.SettlementAttemptId = null;
                tracked.SettlementStartedAtUtc = null;
                tracked.NextInquiryAtUtc = DateTime.UtcNow.AddMinutes(1);
                tracked.UpdatedAtUtc = DateTime.UtcNow;
                await context.SaveAsync(cancellationToken);
                return NowPaymentsSettlementResult.UserNotFound();
            }
            var before = walletReceipt.BeforeBalance;
            var after = walletReceipt.AfterBalance;

            tracked.IsAddedToBalance = true;
            tracked.SettlementState = UniquePaySettlementStates.Settled;
            tracked.SettlementAttemptId = null;
            tracked.SettlementStartedAtUtc = null;
            tracked.BalanceBefore = before;
            tracked.BalanceAfter = after;
            tracked.SettledAtUtc ??= DateTime.UtcNow;
            tracked.UpdatedAtUtc = DateTime.UtcNow;
            // The unique outbox row shares the same users.db save as the exactly-once settlement marker.
            var notificationChatId = notifyChatId ?? tracked.ChatId;
            await WalletChargeCampaignService.StageOfficialCreditAsync(context,
                PaymentSettlementNotification.CreateWalletCredit(
                    provider: "uniquepay",
                    providerPaymentId: tracked.Id,
                    botId: tracked.BotId,
                    telegramUserId: tracked.TelegramUserId,
                    chatId: notificationChatId,
                    amountToman: tracked.BaseAmountToman,
                    messageText: $"اعتبار کیف پول شما به میزان {tracked.BaseAmountToman.FormatCurrency()} افزایش یافت.",
                    createdAtUtc: tracked.SettledAtUtc.Value, botType: tracked.WalletOriginBotType, balanceAfter: after,
                    walletOriginTelegramBotId: tracked.WalletOriginTelegramBotId), walletReceipt, cancellationToken);
            await context.SaveAsync(cancellationToken);
            await EnsureLedgerAsync(tracked, before, after, cancellationToken);
            await ProcessReferralAsync(tracked, cancellationToken);
            if (_ownerTopUpMirror != null)
                await _ownerTopUpMirror.EnsureAsync("uniquepay", tracked.Id, tracked.BotId, tracked.BotUsername,
                    tracked.WalletOriginBotType, tracked.TenantOwnerTelegramUserId, tracked.TelegramUserId,
                    tracked.BaseAmountToman, cancellationToken);
            await LogSettlementOnceAsync(context, tracked, user, before, after, source, cancellationToken);
            return NowPaymentsSettlementResult.Applied(before, after);
        }
        finally
        {
            settlementGateLease.Dispose();
        }
    }

    /// <summary>
    /// Applies a two-stage super-admin provisional credit to one recently rechecked pending UniquePay wallet invoice.
    /// </summary>
    /// <param name="payment">Owned-wallet payment whose latest official inquiry still reports unpaid.</param>
    /// <param name="approvedByTelegramUserId">Configured super-admin Telegram id persisted for financial audit.</param>
    /// <param name="notifyChatId">Optional customer chat override; null uses the chat saved on the payment row.</param>
    /// <param name="cancellationToken">Cancellation token for claim, wallet, users.db, ledger, and outbox operations.</param>
    /// <returns>Applied for the first credit, AlreadyAdded for a duplicate decision, or a non-mutating failure status.</returns>
    /// <remarks>
    /// The amount always comes from immutable <see cref="UniquePayPaymentInfo.BaseAmountToman"/>. Tenant orders,
    /// terminal/mismatched responses, provider-check failures, and already paid rows are rejected. A persisted claim is
    /// acquired before credentials.db is changed so a crash becomes manual review instead of a duplicate wallet credit.
    /// Referral processing is permanently excluded for this provisional credit; a later official confirmation writes
    /// audit only and never retroactively creates a referral reward. The refreshed eligibility row is loaded with an
    /// independent users.db context so an older tracked status cannot authorize or reject the administrator's action.
    /// The provisional first-credit marker and customer notification are saved together; later official confirmation
    /// does not create a second notification.
    /// That combined confirmation preserves provisional approval, includes the committed wallet receipt balance,
    /// and explains that funding alone does not activate an account or change its status before purchase or renewal.
    /// </remarks>
    /// <example>
    /// <code>
    /// var result = await settlement.ApplyProvisionalPaymentAsync(payment, adminTelegramId, payment.ChatId, token);
    /// </code>
    /// </example>
        /// <exception cref="InvalidOperationException">The verified amount, origin or approval conflicts with the wallet evidence.</exception>
    public async Task<NowPaymentsSettlementResult> ApplyProvisionalPaymentAsync(
        UniquePayPaymentInfo payment,
        long approvedByTelegramUserId,
        long? notifyChatId = null,
        CancellationToken cancellationToken = default)
    {
        if (payment == null)
            return NowPaymentsSettlementResult.NotFound();
        if (approvedByTelegramUserId <= 0 ||
            _configuration.AdminsUserIds?.Contains(approvedByTelegramUserId) != true ||
            !IsOwnedWalletCharge(payment))
        {
            return NowPaymentsSettlementResult.InvalidAmount();
        }

        using var settlementGateLease = await SettlementGate.EnterAsync(payment.Id.ToString(CultureInfo.InvariantCulture), cancellationToken);
        try
        {
            // The admin decision must use the row produced by the immediately preceding inquiry, not an entity that
            // an earlier Telegram update left in the singleton users.db tracker.
            var context = new UserWorkflowStore(_userDbContextFactory);
            var tracked = await context.ReadAsync(async db => await db.UniquePayPaymentInfos
                .FirstOrDefaultAsync(x => x.Id == payment.Id, cancellationToken));
            if (tracked == null)
                return NowPaymentsSettlementResult.NotFound();

            var user = await _credentialsDbContext.GetUserStatusWithId(tracked.TelegramUserId);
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
                return NowPaymentsSettlementResult.AlreadyAdded(user.AccountBalance);
            }

            if (!CanApplyProvisionalCredit(tracked) ||
                await RejectActiveOrAmbiguousClaimAsync(context, tracked, cancellationToken))
            {
                return NowPaymentsSettlementResult.ProviderNotPaid();
            }

            var attemptId = Guid.NewGuid().ToString("N");
            var claimedAtUtc = DateTime.UtcNow;
            var claimed = await context.WriteAsync(async db => await db.UniquePayPaymentInfos
                .Where(x => x.Id == tracked.Id &&
                            !x.IsAddedToBalance &&
                            x.PaymentStatus == UniquePayStatuses.Pending &&
                            (x.SettlementState == null || x.SettlementState == UniquePaySettlementStates.Pending))
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.SettlementState, UniquePaySettlementStates.Processing)
                        .SetProperty(x => x.SettlementAttemptId, attemptId)
                        .SetProperty(x => x.SettlementStartedAtUtc, claimedAtUtc)
                        .SetProperty(x => x.UpdatedAtUtc, claimedAtUtc),
                    cancellationToken));
            if (claimed != 1)
                return NowPaymentsSettlementResult.ProviderNotPaid();

            await context.ReloadAsync(tracked, cancellationToken);
            var walletReceipt = await _credentialsDbContext.CreditPaymentAsync(
                WalletCreditTargets.From(tracked), cancellationToken, administrator: approvedByTelegramUserId);
            if (walletReceipt == null)
            {
                tracked.SettlementState = UniquePaySettlementStates.Pending;
                tracked.SettlementAttemptId = null;
                tracked.SettlementStartedAtUtc = null;
                tracked.UpdatedAtUtc = DateTime.UtcNow;
                await context.SaveAsync(cancellationToken);
                return NowPaymentsSettlementResult.UserNotFound();
            }
            var before = walletReceipt.BeforeBalance;
            var after = walletReceipt.AfterBalance;

            tracked.IsAddedToBalance = true;
            tracked.IsProvisionallyApproved = true;
            tracked.ProvisionalApprovedAtUtc = DateTime.UtcNow;
            tracked.ProvisionalApprovedByTelegramUserId = approvedByTelegramUserId;
            tracked.SettlementState = UniquePaySettlementStates.Settled;
            tracked.SettlementAttemptId = null;
            tracked.SettlementStartedAtUtc = null;
            tracked.BalanceBefore = before;
            tracked.BalanceAfter = after;
            tracked.SettledAtUtc ??= DateTime.UtcNow;
            tracked.NextInquiryAtUtc ??= DateTime.UtcNow.AddMinutes(1);
            tracked.UpdatedAtUtc = DateTime.UtcNow;
            // Later official provider confirmation audits this credit only; it cannot enqueue another message.
            var notificationChatId = notifyChatId ?? tracked.ChatId;
            context.Add(
                PaymentSettlementNotification.CreateWalletCredit(
                    provider: "uniquepay",
                    providerPaymentId: tracked.Id,
                    botId: tracked.BotId,
                    telegramUserId: tracked.TelegramUserId,
                    chatId: notificationChatId,
                    amountToman: tracked.BaseAmountToman,
                    messageText: $"اعتبار کیف پول شما به میزان {tracked.BaseAmountToman.FormatCurrency()} به صورت موقت توسط مدیر افزایش یافت.",
                    createdAtUtc: tracked.SettledAtUtc.Value, botType: tracked.WalletOriginBotType, balanceAfter: after,
                    walletOriginTelegramBotId: tracked.WalletOriginTelegramBotId));
            await context.SaveAsync(cancellationToken);

            await EnsureProvisionalLedgerAsync(tracked, before, after, cancellationToken);
            LogProvisionalSettlement(tracked, user, before, after);
            return NowPaymentsSettlementResult.Applied(before, after);
        }
        finally
        {
            settlementGateLease.Dispose();
        }
    }

    /// <summary>
    /// Rejects an active settlement claim and converts a stale crash-ambiguous claim to manual review.
    /// </summary>
    /// <param name="context">
    /// Per-operation users.db context tracking <paramref name="payment"/> and the durable settlement claim.
    /// It must belong to this settlement operation so pre-inquiry snapshots cannot overwrite fresh payment state.
    /// </param>
    /// <param name="payment">Tracked paid UniquePay row that has not yet reached the durable settled marker.</param>
    /// <param name="cancellationToken">Cancellation token for persisting the manual-review transition.</param>
    /// <returns>
    /// <c>true</c> when automatic settlement must stop because another processor owns the claim or a stale claim is
    /// ambiguous; <c>false</c> when a new atomic claim may be attempted.
    /// </returns>
    /// <remarks>
    /// A crash after credentials.db was credited but before users.db was finalized cannot be resolved safely without
    /// a cross-database transaction. This transition fails closed instead of risking a duplicate wallet credit.
    /// </remarks>
    private async Task<bool> RejectActiveOrAmbiguousClaimAsync(
        UserWorkflowStore context,
        UniquePayPaymentInfo payment,
        CancellationToken cancellationToken)
    {
        if (string.Equals(payment.SettlementState, UniquePaySettlementStates.ManualReview, StringComparison.Ordinal))
            return true;
        if (!string.Equals(payment.SettlementState, UniquePaySettlementStates.Processing, StringComparison.Ordinal))
            return false;

        if (payment.SettlementStartedAtUtc.HasValue &&
            DateTime.UtcNow - payment.SettlementStartedAtUtc.Value < TimeSpan.FromMinutes(30))
        {
            return true;
        }

        payment.SettlementState = UniquePaySettlementStates.ManualReview;
        payment.ErrorCode = "settlement_claim_ambiguous";
        payment.ErrorMessage = "A previous UniquePay wallet settlement claim became stale and requires manual review.";
        payment.NextInquiryAtUtc = null;
        payment.UpdatedAtUtc = DateTime.UtcNow;
        await context.SaveAsync(cancellationToken);
        _logger.LogError(
            "UniquePay wallet settlement stopped for manual review. paymentId={PaymentId}, attemptId={AttemptId}, userId={UserId}, amountToman={AmountToman}",
            payment.Id,
            payment.SettlementAttemptId,
            payment.TelegramUserId,
            payment.BaseAmountToman);
        return true;
    }

    /// <summary>
    /// Determines whether a refreshed UniquePay row may receive a super-admin provisional owned-wallet credit.
    /// </summary>
    /// <param name="payment">Tracked payment after the immediately preceding official inquiry.</param>
    /// <returns>
    /// <c>true</c> only for an unsettled owned-wallet invoice that remains pending without verification or transport
    /// errors and has both local and provider identities; otherwise <c>false</c>.
    /// </returns>
    /// <remarks>
    /// Paid, terminal, mismatched, network-failed, tenant, and ambiguous settlement rows are deliberately excluded.
    /// The caller must still acquire the durable settlement claim before changing credentials.db.
    /// </remarks>
    public static bool CanApplyProvisionalCredit(UniquePayPaymentInfo payment)
    {
        return payment != null &&
               IsOwnedWalletCharge(payment) &&
               !payment.IsAddedToBalance &&
               string.Equals(payment.PaymentStatus, UniquePayStatuses.Pending, StringComparison.Ordinal) &&
               string.IsNullOrWhiteSpace(payment.ErrorCode) &&
               !string.IsNullOrWhiteSpace(payment.HashId) &&
               !string.IsNullOrWhiteSpace(payment.RefId) &&
               !string.IsNullOrWhiteSpace(payment.PaymentLink) &&
               !string.Equals(payment.SettlementState, UniquePaySettlementStates.ManualReview, StringComparison.Ordinal) &&
               !string.Equals(payment.SettlementState, UniquePaySettlementStates.Processing, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures a UniquePay wallet credit has one append-only audit row.
    /// </summary>
    /// <param name="payment">Settled owned-wallet payment.</param>
    /// <param name="before">Wallet balance in toman before credit.</param>
    /// <param name="after">Wallet balance in toman after credit.</param>
    /// <param name="cancellationToken">Cancellation token for users.db work.</param>
    /// <returns>The existing or newly inserted idempotent ledger row.</returns>
    /// <remarks>Payment processing owns fresh database contexts; the singleton recovery worker resolves scoped settlement services only within each attempt.</remarks>
    private Task<WalletLedgerEntry> EnsureLedgerAsync(
        UniquePayPaymentInfo payment,
        long before,
        long after,
        CancellationToken cancellationToken)
    {
        var providerId = GetStableProviderId(payment);
        var sourceKey = ReferralService.BuildSourcePaymentKey(
            "uniquepay",
            TenantBotPaymentPurposes.WalletCharge,
            providerId);
        return _walletLedgerService.RecordAsync(
            payment.TelegramUserId,
            WalletLedgerDirections.Credit,
            payment.BaseAmountToman,
            before,
            after,
            WalletLedgerReasons.WalletCharge,
            provider: "uniquepay",
            referenceType: nameof(UniquePayPaymentInfo),
            referenceId: payment.Id.ToString(CultureInfo.InvariantCulture),
            orderId: payment.HashId,
            description: "UniquePay wallet charge",
            botId: payment.BotId,
            botUsername: payment.BotUsername,
            botType: payment.WalletOriginBotType,
            idempotencyKey: $"payment:uniquepay:{payment.Id}:credit",
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Ensures a super-admin provisional UniquePay credit has one append-only wallet-ledger row.
    /// </summary>
    /// <param name="payment">Provisionally credited owned-wallet payment containing the approving administrator.</param>
    /// <param name="before">Authoritative shared wallet balance in toman before the provisional credit.</param>
    /// <param name="after">Authoritative shared wallet balance in toman after the provisional credit.</param>
    /// <param name="cancellationToken">Cancellation token for the independent users.db ledger write.</param>
    /// <returns>The existing or newly inserted ledger entry selected by its provider-specific idempotency key.</returns>
    /// <remarks>
    /// Duplicate admin callbacks and later provider confirmation call this helper again only to repair a missing audit
    /// row. The unique key prevents a second ledger entry and this method never changes credentials.db.
    /// </remarks>
    private Task<WalletLedgerEntry> EnsureProvisionalLedgerAsync(
        UniquePayPaymentInfo payment,
        long before,
        long after,
        CancellationToken cancellationToken)
    {
        var providerId = GetStableProviderId(payment);
        return _walletLedgerService.RecordAsync(
            payment.TelegramUserId,
            WalletLedgerDirections.Credit,
            payment.BaseAmountToman,
            before,
            after,
            WalletLedgerReasons.WalletCharge,
            provider: "uniquepay_provisional_admin",
            referenceType: nameof(UniquePayPaymentInfo),
            referenceId: payment.Id.ToString(CultureInfo.InvariantCulture),
            orderId: payment.HashId,
            description: $"UniquePay provisional wallet charge approved by {payment.ProvisionalApprovedByTelegramUserId}",
            botId: payment.BotId,
            botUsername: payment.BotUsername,
            botType: payment.WalletOriginBotType,
            idempotencyKey: $"payment:uniquepay:{payment.Id}:credit",
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Presents one settled official UniquePay wallet payment to the global referral engine.
    /// </summary>
    /// <param name="payment">Final wallet payment with durable credit; immutable origin excludes tenant charges from referral rewards.</param>
    /// <param name="cancellationToken">Cancellation token for referral event processing.</param>
    /// <returns>A task that completes after reward work succeeds or is durably left retryable.</returns>
    /// <remarks>Use the credited principal in toman, excluding the customer invoice fee. The reward has its own replay protection; retrying it must not credit principal again.</remarks>
    /// <example><code>await ProcessReferralAsync(payment, token);</code></example>
    private Task ProcessReferralAsync(UniquePayPaymentInfo payment, CancellationToken cancellationToken)
        => _referralService.ProcessFinalOwnedWalletPaymentAsync(
            new ReferralPaymentSource(
                "uniquepay",
                payment.PaymentPurpose,
                GetStableProviderId(payment),
                payment.BotId,
                payment.WalletOriginBotType,
                payment.TelegramUserId,
                payment.BaseAmountToman,
                payment.SettledAtUtc ?? payment.PaidAtUtc ?? DateTime.UtcNow,
                payment.IsAddedToBalance,
                UniquePayStatuses.IsPaid(payment.PaymentStatus),
                IsProvisional: false),
            cancellationToken);

    /// <summary>
    /// Sends the central one-time successful UniquePay payment report after durable financial work.
    /// </summary>
    /// <param name="context">
    /// Per-operation users.db context tracking <paramref name="payment"/>. It persists the one-time logging marker
    /// without consulting the stale legacy singleton change tracker.
    /// </param>
    /// <param name="payment">Settled payment identifiers and amounts.</param>
    /// <param name="user">Shared wallet owner shown in the private audit.</param>
    /// <param name="before">Wallet balance in toman before credit.</param>
    /// <param name="after">Wallet balance in toman after credit.</param>
    /// <param name="source">Safe settlement trigger label.</param>
    /// <param name="cancellationToken">Cancellation token for persisting the users.db log marker.</param>
    /// <returns>A task that completes after the durable marker and central payment audit are emitted once.</returns>
    /// <remarks>
    /// Wallet credit, settlement state, ledger, referral processing, and customer notification are already durable
    /// before this helper runs. A Telegram logging failure must not cause the financial mutation to be replayed.
    /// </remarks>
    /// <remarks>Tenant central top-ups are reported by TenantWalletOwnerTopUpMirrorService using both immutable receipts;
    /// this legacy formatter remains for owned payments and existing provisional exceptions.</remarks>
    private async Task LogSettlementOnceAsync(
        UserWorkflowStore context,
        UniquePayPaymentInfo payment,
        CredUser user,
        long before,
        long after,
        string source,
        CancellationToken cancellationToken)
    {
        // Tenant top-ups are logged with both committed receipts by the mirror service.
        if (payment.WalletOriginBotType == BotInstanceTypes.Tenant && _ownerTopUpMirror != null) return;
        if (payment.SuccessLoggedAtUtc.HasValue)
            return;
        payment.SuccessLoggedAtUtc = DateTime.UtcNow;
        payment.UpdatedAtUtc = DateTime.UtcNow;
        await context.SaveAsync(cancellationToken);

        _logger.LogPayment(
            "✅ پرداخت ریالی یونیک‌پی تایید شد\n\n" +
            TelegramUserLinkFormatter.HtmlSummary(user) + "\n\n" +
            $"💰 مبلغ پایه: <code>{Html(payment.BaseAmountToman.FormatCurrency())}</code>\n" +
            $"💸 کارمزد درگاه: <code>{Html((payment.ProviderFeeToman ?? 0).FormatCurrency())}</code>\n" +
            $"👤 پرداخت‌کننده کارمزد: <code>{Html(payment.FeePayer)}</code>\n" +
            $"💱 واحد: <code>{Html(payment.Currency)}</code>\n" +
            $"🧾 Hash ID: <code>{Html(payment.HashId)}</code>\n" +
            $"🧾 Ref ID: <code>{Html(payment.RefId)}</code>\n" +
            $"💳 موجودی قبل: <code>{Html(before.FormatCurrency())}</code>\n" +
            $"💳 موجودی بعد: <code>{Html(after.FormatCurrency())}</code>\n" +
            $"📡 منبع: <code>{Html(source)}</code>");
    }

    /// <summary>Sends the one-time central audit for a provisional UniquePay wallet credit.</summary>
    /// <param name="payment">Provisionally credited owned-wallet payment and provider identifiers.</param>
    /// <param name="user">Shared wallet owner displayed in the protected payment log.</param>
    /// <param name="before">Wallet balance in toman before the provisional credit.</param>
    /// <param name="after">Wallet balance in toman after the provisional credit.</param>
    /// <remarks>The provider status remains pending; this audit never represents an official UniquePay confirmation.</remarks>
    private void LogProvisionalSettlement(
        UniquePayPaymentInfo payment,
        CredUser user,
        long before,
        long after)
    {
        _logger.LogPayment(
            "⚠️ شارژ موقت یونیک‌پی\n\n" +
            TelegramUserLinkFormatter.HtmlSummary(user) + "\n\n" +
            $"💰 مبلغ: <code>{Html(payment.BaseAmountToman.FormatCurrency())}</code>\n" +
            $"🧾 Hash ID: <code>{Html(payment.HashId)}</code>\n" +
            $"🧾 Ref ID: <code>{Html(payment.RefId)}</code>\n" +
            $"👨‍💼 تاییدکننده: <code>{payment.ProvisionalApprovedByTelegramUserId}</code>\n" +
            $"💳 موجودی قبل: <code>{Html(before.FormatCurrency())}</code>\n" +
            $"💳 موجودی بعد: <code>{Html(after.FormatCurrency())}</code>\n" +
            "🔒 وضعیت رسمی درگاه همچنان pending است.");
    }

    /// <summary>
    /// Records a later official UniquePay confirmation for a provisionally credited wallet without crediting again.
    /// </summary>
    /// <param name="context">
    /// Per-operation users.db context that tracks the payment and persists only the provider-confirmation audit.
    /// </param>
    /// <param name="payment">Tracked row already marked paid and provisionally credited.</param>
    /// <param name="user">Shared wallet owner displayed in the protected audit.</param>
    /// <param name="source">Non-secret inquiry source that observed the official confirmation.</param>
    /// <param name="cancellationToken">Cancellation token for the users.db audit update.</param>
    /// <returns>A task that completes after a new audit is saved or an existing confirmation is left unchanged.</returns>
    /// <remarks>No wallet, referral, or ledger mutation is performed here. A positive invoice-time campaign promise
    /// can be staged for credit once this official confirmation is durable.</remarks>
    private async Task RecordProviderConfirmationAfterProvisionalAsync(
        UserWorkflowStore context,
        UniquePayPaymentInfo payment,
        CredUser user,
        string source,
        CancellationToken cancellationToken)
    {
        if (!payment.IsProvisionallyApproved ||
            !payment.IsAddedToBalance ||
            !UniquePayStatuses.IsPaid(payment.PaymentStatus) ||
            payment.ProviderConfirmedAfterProvisionalAtUtc.HasValue)
        {
            return;
        }

        payment.ProviderConfirmedAfterProvisionalAtUtc = DateTime.UtcNow;
        await WalletChargeCampaignService.StageProvisionalConfirmationAsync(context, _credentialsDbContext,
            "uniquepay", payment.Id, payment.BotId, cancellationToken);
        payment.UpdatedAtUtc = DateTime.UtcNow;
        await context.SaveAsync(cancellationToken);
        _logger.LogPayment(
            "ℹ️ یونیک‌پی پرداخت موقت را بعداً تایید کرد\n\n" +
            TelegramUserLinkFormatter.HtmlSummary(user) + "\n\n" +
            $"🧾 Hash ID: <code>{Html(payment.HashId)}</code>\n" +
            $"🧾 Ref ID: <code>{Html(payment.RefId)}</code>\n" +
            $"👨‍💼 تایید موقت توسط: <code>{payment.ProvisionalApprovedByTelegramUserId}</code>\n" +
            $"📡 منبع تایید رسمی: <code>{Html(source)}</code>\n" +
            "🔒 کیف پول و ledger دوباره تغییر نکردند.");
    }

    /// <summary>
    /// Selects the strongest provider identity used by wallet and referral idempotency keys.
    /// </summary>
    /// <param name="payment">UniquePay payment containing provider and merchant identifiers.</param>
    /// <returns>Provider reference when present; otherwise merchant hash or invariant local id.</returns>
    /// <remarks>Use the recorded invoice identity across retries. A Telegram update or notification ID changes on redelivery and is not a substitute.</remarks>
    /// <example><code>var reference = GetStableProviderId(payment);</code></example>
    private static string GetStableProviderId(UniquePayPaymentInfo payment)
        => !string.IsNullOrWhiteSpace(payment.RefId)
            ? payment.RefId.Trim()
            : !string.IsNullOrWhiteSpace(payment.HashId)
                ? payment.HashId.Trim()
                : payment.Id.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Restricts settlement to global wallet-charge rows, including approved tenant-origin charges; direct tenant orders remain separate.
    /// </summary>
    /// <param name="payment">Payment proposed for wallet settlement.</param>
    /// <returns><c>true</c> for wallet charges and <c>false</c> for tenant orders.</returns>
    /// <remarks>This checks the purpose label only, including compatible historical blanks. Revalidate invoice ownership and order linkage before settlement.</remarks>
    /// <example><code>var charge = IsOwnedWalletCharge(payment);</code></example>
    private static bool IsOwnedWalletCharge(UniquePayPaymentInfo payment)
        => PaymentPurposePolicy.CanSettleAsWalletCharge(payment?.PaymentPurpose);

    /// <summary>HTML-encodes provider and audit values before Telegram delivery.</summary>
    /// <param name="value">Potentially null user/provider text.</param>
    /// <returns>Non-null HTML-safe text.</returns>
    /// <remarks>Escape display values once. Encoding markup is not redaction; keep credentials and provider payloads out of messages.</remarks>
    /// <example><code>var escaped = Html(displayName);</code></example>
    private static string Html(string value) => WebUtility.HtmlEncode(value ?? string.Empty);
}
