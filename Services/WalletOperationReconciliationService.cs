using Adminbot.Application.Wallets;
using Adminbot.Domain;
using Adminbot.Services.Orders;
using Microsoft.EntityFrameworkCore;

/// <summary>Repairs committed wallet audit metadata and exact paid-test refunds after a cross-database crash.</summary>
/// <remarks>
/// Immutable credentials.db receipts are the financial source of truth; ledger idempotency closes the separate
/// users.db commit window. The worker never calls payment/XUI providers or creates an account. Its only balance
/// mutations are idempotent exact debit-linked colleague-test refunds and promised, officially authorized wallet bonuses.
/// </remarks>
public sealed partial class WalletOperationReconciliationService : BackgroundService
{
    private readonly CredentialsDbContextFactory _credentials;
    private readonly UserDbContextFactory _users;
    private readonly WalletLedgerService _ledger;
    private readonly TenantWalletOwnerTopUpMirrorService _ownerTopUpMirror;
    private readonly ILogger<WalletOperationReconciliationService> _logger;
    /// <summary>Suppresses repeated operator alerts for unresolved receipt keys without logging a key or exception text.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _reportedPendingReceipts = new(StringComparer.Ordinal);

    /// <summary>Last bounded page position, not proof of reconciliation. Restarting simply scans from the oldest unresolved receipt.</summary>
    private ScanPosition _after;

    /// <summary>Orders a page consistently when multiple journal operations commit at the same timestamp.</summary>
    /// <param name="Created">Original UTC commit timestamp, not the projection time.</param>
    /// <param name="Key">Internal unique operation key used only for ordering, never logged.</param>
    private sealed record ScanPosition(DateTime Created, string Key);

    /// <summary>Creates a recovery worker retaining factories and stateless services only.</summary>
    /// <param name="credentials">Global balance/receipt database factory.</param>
    /// <param name="users">Financial metadata and ledger database factory.</param>
    /// <param name="ledger">Idempotent users.db ledger writer.</param>
    /// <param name="logger">Operational logger; logs coarse failures without private row contents.</param>
    /// <remarks>Recovery reads committed wallet receipts, writes users.db idempotently, then marks credentials.db reconciled. These are separate local commits with no network calls.</remarks>
    public WalletOperationReconciliationService(CredentialsDbContextFactory credentials, UserDbContextFactory users,
        WalletLedgerService ledger, TenantWalletOwnerTopUpMirrorService ownerTopUpMirror,
        ILogger<WalletOperationReconciliationService> logger)
    { _credentials = credentials; _users = users; _ledger = ledger; _ownerTopUpMirror = ownerTopUpMirror; _logger = logger; }

    /// <summary>Compatibility constructor for isolated recovery tests that do not exercise tenant owner mirroring.</summary>
    public WalletOperationReconciliationService(CredentialsDbContextFactory credentials, UserDbContextFactory users,
        WalletLedgerService ledger, ILogger<WalletOperationReconciliationService> logger)
        : this(credentials, users, ledger, null, logger) { }

    /// <summary>Periodically reconciles committed receipts in bounded batches.</summary>
    /// <param name="stoppingToken">Host shutdown cancellation.</param>
    /// <returns>The tracked background lifetime.</returns>
    /// <remarks>Recovery reads committed wallet receipts, writes users.db idempotently, then marks credentials.db reconciled. These are separate local commits with no network calls.</remarks>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ReconcileAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _logger.LogError("Wallet receipt reconciliation failed. ErrorType={ErrorType}", ex.GetType().Name); }
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
    }

    /// <summary>Repairs one batch of wallet events whose normal caller had time to finish its second commit.</summary>
    /// <param name="token">Cancellation of database-only recovery.</param>
    /// <returns>Number of repaired wallet receipts, exact paid-test refunds and completed charge bonuses.</returns>
    /// <remarks>Receipts and refund recovery candidates younger than one minute remain with their active caller. No history is inferred from current balances.
    /// Confirmed website debt transfers first repair their idempotent local credit; no website mutation is retried.
    /// Payment origin, principal and approval must agree before projection. An absent payment permits only an
    /// unattributed audit of the committed receipt, never a provider marker, customer message or tenant mirror.
    /// Stable pages wrap at the tail so unresolved older receipts cannot monopolize the first batch.
    /// Tenant customer receipts reconstruct exact order-linked debit/refund metadata; charge origin comes from persisted
    /// provider rows so a background worker cannot mislabel tenant credit as owned or redirect its notification.
    /// A tenant provisional principal waits for the original provider's recorded confirmation before mirroring to its owner.
    /// Sealed owned purchases recover their order-linked ledger and settlement marker without debit or delivery authority.
    /// Owned paid-test receipts rebuild their grant-linked purchase/refund audit without starting panel work.
    /// Rejected or durably proven-absent paid tests receive the exact original debit-linked refund once, independently
    /// of cleared Telegram conversation state. Ambiguous/Applied creations never authorize compensation.
    /// Campaign credits use a separate namespace and require the previously authorized exact principal receipt.</remarks>
    /// <example><code>var repaired = await reconciliation.ReconcileAsync(token);</code></example>
    public async Task<int> ReconcileAsync(CancellationToken token = default)
    {
        var recoveredTrialRefunds = await RecoverColleagueTrialRefundsAsync(token);
        List<TenantDebtTransfer> transfers;
        await using (var db = _users.CreateDbContext())
            transfers = await db.Set<TenantDebtTransfer>().AsNoTracking()
                .Where(x => x.Status == "pending" && db.Set<SiteWalletDebitOperation>().Any(r =>
                    r.Id == "site:" + x.OwnerTelegramUserId + ":tenant-debt:" + x.Id && r.Status == "applied"))
                .OrderBy(x => x.CreatedAtUtc).Take(100).ToListAsync(token);
        foreach (var transfer in transfers)
        {
            try { await TenantAccessService.RecoverAsync(_users, new CredentialsStore(_credentials), transfer, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) { _logger.LogError("Debt transfer credit remains pending. ErrorType={ErrorType}", ex.GetType().Name); }
        }
        List<WalletOperation> receipts;
        await using (var db = _credentials.CreateDbContext())
        {
            var cutoff = DateTime.UtcNow.AddMinutes(-1);
            const int pageSize = 100;
            var remaining = db.WalletOperations.AsNoTracking().Where(x => x.ReconciledAtUtc == null && x.CreatedAtUtc <= cutoff &&
                !x.OperationKey.StartsWith(WalletChargeCampaignService.BonusOperationPrefix));
            var after = _after;
            if (after != null)
                remaining = remaining.Where(x => x.CreatedAtUtc > after.Created ||
                    (x.CreatedAtUtc == after.Created && string.Compare(x.OperationKey, after.Key) > 0));

            // A moving queue cannot be paged with Skip: successful rows leave the eligible set.
            receipts = await remaining.OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.OperationKey)
                .Take(pageSize + 1).ToListAsync(token);
            _after = null;
            if (receipts.Count > pageSize)
            {
                receipts.RemoveAt(pageSize);
                _after = new ScanPosition(receipts[^1].CreatedAtUtc, receipts[^1].OperationKey);
            }
        }
        var repaired = 0;
        var purchases = new OwnedPurchaseProjection(_users, _ledger);
        foreach (var receipt in receipts)
        {
            try
            {
                var credit = receipt.AmountToman > 0;
                if (receipt.OperationKey.StartsWith("tenant-customer-wallet:", StringComparison.Ordinal))
                {
                    var parts = receipt.OperationKey.Split(':');
                    if (parts.Length != 3 || !int.TryParse(parts[1], out var orderId))
                        throw new InvalidOperationException("Invalid tenant customer wallet receipt identity.");
                    await using var orders = _users.CreateDbContext();
                    var order = await orders.TenantBotOrders.AsNoTracking().SingleAsync(x => x.Id == orderId, token);
                    if (parts[2] is "owner-base-cost" or "owner-base-cost-refund")
                    {
                        var refund = parts[2] == "owner-base-cost-refund";
                        var expected = refund ? order.BaseCostToman : -order.BaseCostToman;
                        if (receipt.TelegramUserId != order.OwnerTelegramUserId ||
                            receipt.AmountToman != expected ||
                            receipt.BotId != order.TenantBotId ||
                            order.BaseCostToman <= 0)
                            throw new InvalidOperationException("Tenant owner base-cost receipt conflicts with the order.");
                        await _ledger.RecordAsync(
                            order.OwnerTelegramUserId,
                            refund ? WalletLedgerDirections.Credit : WalletLedgerDirections.Debit,
                            order.BaseCostToman,
                            receipt.BeforeBalance,
                            receipt.AfterBalance,
                            refund ? WalletLedgerReasons.TenantCustomerWalletBaseCostRefund : WalletLedgerReasons.TenantCustomerWalletBaseCost,
                            provider: "wallet",
                            referenceType: refund ? "tenant-customer-wallet-owner-refund" : "tenant-order",
                            referenceId: order.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            orderId: order.OrderId,
                            description: refund ? "Recovered owner base-cost reservation refund" : "Recovered owner base-cost reservation",
                            ownerTelegramUserId: order.OwnerTelegramUserId,
                            counterpartyTelegramUserId: order.CustomerTelegramUserId,
                            botId: order.TenantBotId,
                            botUsername: order.TenantBotUsername,
                            botType: BotInstanceTypes.Tenant,
                            idempotencyKey: receipt.OperationKey,
                            cancellationToken: token);
                    }
                    else
                    {
                        await new TenantCustomerWalletFunding(_users, new CredentialsStore(_credentials), _ledger)
                            .ReconcileReceiptAsync(order, receipt, token);
                    }
                }
                else if (receipt.OperationKey.StartsWith("tenant-card-wallet-charge:", StringComparison.Ordinal))
                {
                    await ReconcileTenantCardWalletChargeAsync(receipt, token);
                }
                else if (receipt.OperationKey.StartsWith("colleague-paid-trial:", StringComparison.Ordinal))
                {
                    var parts = receipt.OperationKey.Split(':');
                    if (parts.Length != 3 || parts[2] is not ("debit" or "refund") ||
                        (parts[2] == "refund") != credit)
                        throw new InvalidOperationException("Invalid colleague paid-test wallet receipt identity.");
                    await using var grants = _users.CreateDbContext();
                    var grant = await grants.ColleagueTrialGrants.AsNoTracking().SingleAsync(x =>
                        x.Id == parts[1] && x.TelegramUserId == receipt.TelegramUserId && x.BotId == receipt.BotId &&
                        x.State == ColleagueTrialGrantState.Denied, token);
                    if (credit && grant.PaidCreationState != ColleagueTrialPaidCreationState.Rejected)
                        throw new InvalidOperationException("Paid-test refund lacks definitive non-creation proof.");
                    // The committed receipt amount is authoritative even in the debit-before-executor crash window.
                    await _ledger.RecordAsync(receipt.TelegramUserId,
                        credit ? WalletLedgerDirections.Credit : WalletLedgerDirections.Debit,
                        Math.Abs(receipt.AmountToman), receipt.BeforeBalance, receipt.AfterBalance,
                        credit ? WalletLedgerReasons.ColleagueTrialRefund : WalletLedgerReasons.AccountPurchase,
                        provider: "wallet", referenceType: "colleague_trial", referenceId: grant.Id,
                        botId: grant.BotId, botType: BotInstanceTypes.Owned,
                        idempotencyKey: receipt.OperationKey, cancellationToken: token);
                }
                else if (receipt.OperationKey.StartsWith("referral-reward:", StringComparison.Ordinal))
                {
                    var reward = await RecoverRewardAsync(receipt, token);
                    await _ledger.RecordReferralAsync(reward, token);
                }
                else if (!await purchases.TryRecoverAsync(receipt, token))
                {
                    var payment = receipt.OperationKey.StartsWith("payment:", StringComparison.Ordinal);
                    var origin = payment ? await RepairSettlementAsync(receipt, token) : null;
                    // Even an orphan has a real committed balance change. Preserve a single receipt-only audit
                    // while withholding every settlement projection until its original invoice is found.
                    await _ledger.RecordAsync(receipt.TelegramUserId, credit ? WalletLedgerDirections.Credit : WalletLedgerDirections.Debit,
                        Math.Abs(receipt.AmountToman), receipt.BeforeBalance, receipt.AfterBalance,
                        payment && origin == null ? "wallet_recovery" : ResolveReason(receipt.OperationKey),
                        provider: origin?.Provider ?? "wallet-reconciliation", referenceType: nameof(WalletOperation),
                        referenceId: receipt.OperationKey, description: "Recovered committed wallet operation",
                        botId: receipt.BotId, botUsername: origin?.Username, botType: origin?.BotType, idempotencyKey: receipt.OperationKey, cancellationToken: token);
                    if (payment && origin == null)
                        throw new InvalidOperationException("Payment target is missing; settlement remains pending.");
                    if (_ownerTopUpMirror != null && origin != null &&
                        string.Equals(origin.BotType, BotInstanceTypes.Tenant, StringComparison.OrdinalIgnoreCase))
                    {
                        // A provisional customer advance is not provider revenue. Keep the receipt pending
                        // until the gateway-specific confirmation commits; then the same key can repair a missed mirror.
                        if (receipt.ApprovalKind == "provisional" && !origin.ConfirmedAfterProvisional)
                            continue;
                        await _ownerTopUpMirror.EnsureAsync(
                            origin.Provider,
                            origin.PaymentId,
                            receipt.BotId,
                            origin.Username,
                            origin.BotType,
                            origin.OwnerTelegramUserId,
                            receipt.TelegramUserId,
                            receipt.AmountToman,
                            token);
                    }
                }
                await SqliteOperation.RunAsync(async ct =>
                {
                    await using var db = _credentials.CreateDbContext();
                    return await db.WalletOperations.Where(x => x.OperationKey == receipt.OperationKey && x.ReconciledAtUtc == null)
                        .ExecuteUpdateAsync(set => set.SetProperty(x => x.ReconciledAtUtc, DateTime.UtcNow), ct);
                }, token);
                _reportedPendingReceipts.TryRemove(receipt.OperationKey, out _);
                repaired++;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (InvalidOperationException ex)
            {
                if (_reportedPendingReceipts.TryAdd(receipt.OperationKey, 0))
                    _logger.LogError(
                        "Wallet receipt requires review. ErrorType={ErrorType}", ex.GetType().Name);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    "Wallet projection deferred. ErrorType={ErrorType}", ex.GetType().Name);
            }
        }
        return repaired + recoveredTrialRefunds +
            await WalletChargeCampaignService.ReconcileAsync(_users, _credentials, _ledger, _logger, token);
    }

    /// <summary>Repairs a personal-card tenant wallet top-up after credentials.db committed before users.db.</summary>
    private async Task ReconcileTenantCardWalletChargeAsync(WalletOperation receipt, CancellationToken token)
    {
        var parts = receipt.OperationKey.Split(':');
        if (parts.Length != 3 || parts[0] != "tenant-card-wallet-charge" || parts[2] != "credit" ||
            !int.TryParse(parts[1], out var orderId))
            throw new InvalidOperationException("Invalid tenant personal-card wallet charge receipt identity.");

        await using var db = _users.CreateDbContext();
        var order = await db.TenantBotOrders.SingleOrDefaultAsync(x => x.Id == orderId, token)
            ?? throw new InvalidOperationException("Tenant personal-card wallet charge order is missing.");
        if (!string.Equals(order.OrderKind, TenantBotOrderKinds.WalletCharge, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(order.PaymentProvider, "tenant_card", StringComparison.OrdinalIgnoreCase) ||
            receipt.TelegramUserId != order.CustomerTelegramUserId ||
            receipt.AmountToman != order.SalePriceToman ||
            receipt.BotId != order.TenantBotId ||
            receipt.AmountToman <= 0)
            throw new InvalidOperationException("Tenant personal-card wallet charge receipt conflicts with the order.");

        var manual = await db.TenantManualPaymentReceipts.AsNoTracking().FirstOrDefaultAsync(x =>
            x.TenantBotOrderId == order.Id &&
            x.Status == TenantManualPaymentReceiptStatuses.Approved &&
            x.FinalConfirmedAtUtc != null, token);
        if (manual == null || manual.AmountToman != order.SalePriceToman ||
            manual.CustomerTelegramUserId != order.CustomerTelegramUserId ||
            manual.OwnerTelegramUserId != order.OwnerTelegramUserId)
            throw new InvalidOperationException("Approved manual receipt is missing for tenant wallet card recovery.");

        await _ledger.RecordAsync(
            order.CustomerTelegramUserId,
            WalletLedgerDirections.Credit,
            order.SalePriceToman,
            receipt.BeforeBalance,
            receipt.AfterBalance,
            WalletLedgerReasons.WalletCharge,
            provider: "tenant_card",
            referenceType: "tenant-wallet-card-topup",
            referenceId: order.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            orderId: order.OrderId,
            description: "Recovered tenant customer wallet top-up through storefront personal card",
            ownerTelegramUserId: order.OwnerTelegramUserId,
            counterpartyTelegramUserId: order.OwnerTelegramUserId,
            botId: order.TenantBotId,
            botUsername: order.TenantBotUsername,
            botType: BotInstanceTypes.Tenant,
            idempotencyKey: receipt.OperationKey,
            cancellationToken: token);

        if (!order.IsFulfilled)
        {
            order.PaymentStatus = TenantBotOrderStatuses.Fulfilled;
            order.PaidAtUtc ??= manual.FinalConfirmedAtUtc ?? receipt.CreatedAtUtc;
            order.IsFulfilled = true;
            order.IsOwnerCredited = false;
            order.OwnerWalletDelta = 0;
            order.FulfillmentSource ??= "wallet-reconciliation";
            order.FulfilledAtUtc ??= receipt.CreatedAtUtc;
            order.ErrorMessage = null;
            order.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(token);
        }
    }

    /// <summary>Maps the business event key to the existing ledger reason vocabulary.</summary>
    /// <param name="key">Stable non-secret wallet event identity.</param>
    /// <returns>The audit reason; unknown future events use an explicit recovery label.</returns>
    /// <remarks>Debt repayment is an owner wallet transfer, never purchase profit. Ledger recovery uses committed receipts only.</remarks>
    private static string ResolveReason(string key) => key.StartsWith("tenant-debt:", StringComparison.Ordinal) ? "owner_debt_settlement"
        : key.StartsWith("tenant-wallet-topup:", StringComparison.Ordinal) ? WalletLedgerReasons.TenantWalletTopUpMirror
        : key.StartsWith("payment:", StringComparison.Ordinal) ? WalletLedgerReasons.WalletCharge
        : key.StartsWith("renew:", StringComparison.Ordinal) || key.StartsWith("legacy-renew:", StringComparison.Ordinal) ? WalletLedgerReasons.AccountRenew
        : key.StartsWith("purchase:", StringComparison.Ordinal) || key.StartsWith("legacy-purchase:", StringComparison.Ordinal) ? WalletLedgerReasons.AccountPurchase
        : key.StartsWith("admin:", StringComparison.Ordinal) ? WalletLedgerReasons.AdminAdjustment : "wallet_recovery";

    /// <summary>Immutable non-secret attribution recovered from a central wallet-charge payment row.</summary>
    /// <param name="Provider">Stable existing provider key from the wallet receipt.</param>
    /// <param name="Username">Nullable originating bot username saved at invoice creation.</param>
    /// <param name="BotType">Persisted owned/tenant origin; never inferred from a recovery worker's ambient context.</param>
    /// <param name="OwnerTelegramUserId">Optional global tenant owner eligible for a distinct top-up mirror, not the payer.</param>
    /// <param name="PaymentId">Original local payment row ID used for idempotent tenant mirroring.</param>
    /// <param name="ConfirmedAfterProvisional">True only with persisted official confirmation of a previous administrator exception.</param>
    private sealed record ChargeOrigin(string Provider, string Username, string BotType, long? OwnerTelegramUserId,
        int PaymentId, bool ConfirmedAfterProvisional = false);

    /// <summary>Restores an interrupted referral projection without paying the beneficiary twice.</summary>
    /// <param name="receipt">Committed global reward receipt with the original signed amount in whole toman.</param>
    /// <param name="token">Cancellation of this local read and optional short users database transaction.</param>
    /// <returns>Detached credited or already applied reward carrying its immutable source payment and balances for audit.</returns>
    /// <exception cref="InvalidOperationException">The beneficiary, amount or receipt does not match a unique reward.</exception>
    /// <remarks>The original owned bot is recorded on the reward; recovery has no ambient bot. The referral worker completes notification.</remarks>
    /// <example><code>var credited = await RecoverRewardAsync(receipt, token);</code></example>
    private async Task<ReferralReward> RecoverRewardAsync(WalletOperation receipt, CancellationToken token)
    {
        return await SqliteOperation.RunAsync(async ct =>
        {
            await using var db = _users.CreateDbContext();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var reward = await db.ReferralRewards.SingleAsync(x => x.WalletMutationKey == receipt.OperationKey, ct);
            if (receipt.AmountToman <= 0 || receipt.AmountToman != reward.RewardAmountToman ||
                receipt.TelegramUserId != reward.BeneficiaryTelegramUserId ||
                (decimal)receipt.BeforeBalance + receipt.AmountToman != receipt.AfterBalance)
                throw new InvalidOperationException("Referral receipt conflicts with the original reward.");
            if (reward.Status != ReferralProcessingStatuses.Applied)
            {
                reward.Status = ReferralProcessingStatuses.Credited;
                reward.BalanceBefore = receipt.BeforeBalance;
                reward.BalanceAfter = receipt.AfterBalance;
                reward.LastError = null;
                reward.UpdatedAtUtc = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
            return reward;
        }, token);
    }

    /// <summary>Completes the original payment marker and notice without repeating the financial event.</summary>
    /// <param name="receipt">Detached proof of a committed balance change.</param>
    /// <param name="token">Cancellation of the short users.db transaction.</param>
    /// <returns>Validated charge origin after commit; null for a missing local payment, allowing only an orphan receipt audit.</returns>
    /// <exception cref="InvalidOperationException">The receipt, provider row or prior projection conflicts. No financial mutation is attempted.</exception>
    /// <remarks>Tenant order fulfillment and XUI delivery remain with their existing sagas; a wallet receipt alone does not prove delivery.
    /// Missing and mismatched targets both leave the receipt pending. Neither grants any benefit or sends a notification.
    /// A missing first-credit notice is restored once with the receipt's post-credit balance and purchase/renewal
    /// guidance, or schedules a matching campaign promise using official receipt evidence. It never treats wallet
    /// funding as account activation, promotes a provisional credit, or replaces an existing notice.</remarks>
    /// <example><code>await RepairSettlementAsync(committedReceipt, token);</code></example>
    private async Task<ChargeOrigin> RepairSettlementAsync(WalletOperation receipt, CancellationToken token)
    {
        var (provider, id) = WalletCreditTarget.Parse(receipt.OperationKey);
        if (receipt.TelegramUserId <= 0 || receipt.AmountToman <= 0 ||
            (decimal)receipt.BeforeBalance + receipt.AmountToman != receipt.AfterBalance)
            throw new InvalidOperationException("Payment journal entry is inconsistent.");
        return await SqliteOperation.RunAsync(async ct =>
        {
            await using var db = _users.CreateDbContext();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            ChargeOrigin origin = null;
            // Validate prior projections inside the same users.db writer boundary as the provider marker and outbox.
            var audit = await db.WalletLedgerEntries.AsNoTracking().SingleOrDefaultAsync(x => x.IdempotencyKey == receipt.OperationKey, ct);
            if (audit != null && (audit.TelegramUserId != receipt.TelegramUserId ||
                audit.Direction != WalletLedgerDirections.Credit || audit.AmountToman != receipt.AmountToman ||
                audit.BalanceBefore != receipt.BeforeBalance || audit.BalanceAfter != receipt.AfterBalance))
                throw new InvalidOperationException("Ledger conflicts with committed payment receipt.");
            string botId = null; long chatId = 0; string botType = BotInstanceTypes.Owned; long? walletOriginTelegramBotId = null;
            switch (provider)
            {
                case "hooshpay":
                    var hoosh = await db.HooshPayPaymentInfos.SingleOrDefaultAsync(x => x.Id == id, ct);
                    if (hoosh == null)
                        return null;
                    WalletCreditTargets.From(hoosh).RequireMatch(receipt);
                    origin = new ChargeOrigin(provider, hoosh.BotUsername, hoosh.WalletOriginBotType, hoosh.TenantOwnerTelegramUserId, id,
                        hoosh.ProviderConfirmedAfterProvisionalAtUtc.HasValue);
                    if (!hoosh.IsAddedToBalance)
                    {
                        hoosh.IsAddedToBalance = true; hoosh.BalanceBefore = receipt.BeforeBalance; hoosh.BalanceAfter = receipt.AfterBalance;
                        hoosh.SettledAtUtc ??= receipt.CreatedAtUtc; botId = hoosh.BotId; chatId = hoosh.ChatId; botType = hoosh.WalletOriginBotType; walletOriginTelegramBotId = hoosh.WalletOriginTelegramBotId;
                        if (receipt.ApprovalKind == "provisional")
                        {
                            hoosh.IsProvisionallyApproved = true; hoosh.ProvisionalApprovedAtUtc = receipt.CreatedAtUtc;
                            hoosh.ProvisionalApprovedByTelegramUserId = receipt.ApprovedByTelegramUserId;
                        }
                    }
                    break;
                case "nowpayments":
                    var now = await db.SwapinoPaymentInfos.SingleOrDefaultAsync(x => x.Id == id, ct);
                    if (now == null)
                        return null;
                    WalletCreditTargets.From(now).RequireMatch(receipt);
                    origin = new ChargeOrigin(provider, now.BotUsername, now.WalletOriginBotType, now.TenantOwnerTelegramUserId, id);
                    if (!now.IsAddedToBalance)
                    {
                        now.IsAddedToBalance = true; now.BalanceBefore = receipt.BeforeBalance; now.BalanceAfter = receipt.AfterBalance;
                        now.SettledAtUtc ??= receipt.CreatedAtUtc; botId = now.BotId; chatId = now.ChatId; botType = now.WalletOriginBotType; walletOriginTelegramBotId = now.WalletOriginTelegramBotId;
                        if (receipt.ApprovalKind == "partial")
                        {
                            now.AmountToman = receipt.AmountToman; now.ErrorCode = "partial_settlement";
                            now.ErrorMessage = "Partial crypto credit recovered from its durable wallet receipt.";
                        }
                    }
                    break;
                case "tetraminator":
                    var tetra = await db.TetraminatorPaymentInfos.SingleOrDefaultAsync(x => x.Id == id, ct);
                    if (tetra == null)
                        return null;
                    WalletCreditTargets.From(tetra).RequireMatch(receipt);
                    origin = new ChargeOrigin(provider, tetra.BotUsername, tetra.WalletOriginBotType, tetra.TenantOwnerTelegramUserId, id,
                        tetra.ProviderConfirmedAfterProvisionalAtUtc.HasValue);
                    if (!tetra.IsAddedToBalance)
                    {
                        tetra.IsAddedToBalance = true; tetra.BalanceBefore = receipt.BeforeBalance; tetra.BalanceAfter = receipt.AfterBalance;
                        tetra.SettledAtUtc ??= receipt.CreatedAtUtc; botId = tetra.BotId; chatId = tetra.ChatId; botType = tetra.WalletOriginBotType; walletOriginTelegramBotId = tetra.WalletOriginTelegramBotId;
                        if (receipt.ApprovalKind == "provisional")
                        {
                            tetra.IsProvisionallyApproved = true; tetra.ProvisionalApprovedAtUtc = receipt.CreatedAtUtc;
                            tetra.ProvisionalApprovedByTelegramUserId = receipt.ApprovedByTelegramUserId;
                        }
                    }
                    break;
                case "uniquepay":
                    var unique = await db.UniquePayPaymentInfos.SingleOrDefaultAsync(x => x.Id == id, ct);
                    if (unique == null)
                        return null;
                    WalletCreditTargets.From(unique).RequireMatch(receipt);
                    origin = new ChargeOrigin(provider, unique.BotUsername, unique.WalletOriginBotType, unique.TenantOwnerTelegramUserId, id,
                        unique.ProviderConfirmedAfterProvisionalAtUtc.HasValue);
                    if (!unique.IsAddedToBalance)
                    {
                        unique.IsAddedToBalance = true; unique.BalanceBefore = receipt.BeforeBalance; unique.BalanceAfter = receipt.AfterBalance;
                        unique.SettledAtUtc ??= receipt.CreatedAtUtc; unique.SettlementState = UniquePaySettlementStates.Settled;
                        unique.SettlementAttemptId = null; unique.SettlementStartedAtUtc = null;
                        botId = unique.BotId; chatId = unique.ChatId; botType = unique.WalletOriginBotType; walletOriginTelegramBotId = unique.WalletOriginTelegramBotId;
                        if (receipt.ApprovalKind == "provisional")
                        {
                            unique.IsProvisionallyApproved = true; unique.ProvisionalApprovedAtUtc = receipt.CreatedAtUtc;
                            unique.ProvisionalApprovedByTelegramUserId = receipt.ApprovedByTelegramUserId;
                        }
                    }
                    break;
                case "zibal":
                    var zibal = await db.ZibalPaymentInfos.SingleOrDefaultAsync(x => x.Id == id, ct);
                    if (zibal == null)
                        return null;
                    WalletCreditTargets.From(zibal).RequireMatch(receipt);
                    origin = new ChargeOrigin(provider, zibal.BotUsername, BotInstanceTypes.Owned, null, id);
                    zibal.IsAddedToBallance = true;
                    break;
                case "atlaspay":
                    var atlas = await db.AtlasPayPaymentInfos.SingleOrDefaultAsync(x => x.Id == id, ct);
                    if (atlas == null)
                        return null;
                    WalletCreditTargets.From(atlas).RequireMatch(receipt);
                    origin = new ChargeOrigin(provider, atlas.BotUsername, atlas.WalletOriginBotType, atlas.TenantOwnerTelegramUserId, id,
                        atlas.ProviderConfirmedAfterProvisionalAtUtc.HasValue);
                    if (!atlas.IsAddedToBalance)
                    {
                        atlas.IsAddedToBalance = true; atlas.BalanceBefore = receipt.BeforeBalance; atlas.BalanceAfter = receipt.AfterBalance;
                        atlas.SettledAtUtc ??= receipt.CreatedAtUtc; atlas.SettlementState = AtlasPaySettlementStates.Settled;
                        atlas.SettlementAttemptId = null; atlas.SettlementStartedAtUtc = null;
                        botId = atlas.BotId; chatId = atlas.ChatId; botType = atlas.WalletOriginBotType; walletOriginTelegramBotId = atlas.WalletOriginTelegramBotId;
                        if (receipt.ApprovalKind == "provisional")
                        {
                            atlas.IsProvisionallyApproved = true;
                            atlas.ProvisionalApprovedAtUtc = receipt.CreatedAtUtc;
                            atlas.ProvisionalApprovedByTelegramUserId = receipt.ApprovedByTelegramUserId;
                        }
                    }
                    break;
            }
            if (botId != null)
            {
                var notification = PaymentSettlementNotification.CreateWalletCredit(provider, id, botId,
                    receipt.TelegramUserId, chatId, receipt.AmountToman,
                    "اعتبار کیف پول شما افزایش یافت.", receipt.CreatedAtUtc, botType, receipt.AfterBalance,
                    walletOriginTelegramBotId);
                // Recovery uses only committed official receipts, never promotes partial/provisional credits.
                var bonusOwnsNotice = botType == BotInstanceTypes.Owned && receipt.ApprovalKind == "official" &&
                    WalletChargeCampaignService.MarkReady(await WalletChargeCampaignService.FindAsync(db, provider, id, ct),
                        receipt, botId, false);
                if (!bonusOwnsNotice && !await db.PaymentSettlementNotifications.AnyAsync(x => x.NotificationKey == notification.NotificationKey, ct))
                    db.PaymentSettlementNotifications.Add(notification);
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return origin;
        }, token);
    }
}
