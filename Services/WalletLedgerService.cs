using Adminbot.Domain;
using Microsoft.EntityFrameworkCore;

namespace Adminbot.Domain
{
    /// <summary>
    /// Writes and reads append-only wallet ledger entries stored in <c>users.db</c>.
    /// </summary>
    /// <remarks>
    /// The service does not change wallet balances in <c>credentials.db</c>. Callers must perform the
    /// balance mutation first, then record the before/after values here so every credit or debit can be audited.
    /// </remarks>
    public class WalletLedgerService
    {
        private const string GozargahSiteWalletProvider = "gozargah_site_wallet";
        /// <summary>Creates independent users.db contexts so concurrent financial writers do not share EF tracking state.</summary>
        private readonly UserDbContextFactory _userDbContextFactory;
        private readonly CredentialsStore _credentials;

        /// <summary>Projects one owned-bot referral credit identically during normal delivery and restart repair.</summary>
        /// <param name="reward">Durable credited reward with positive whole-toman amount and the beneficiary's committed balances.</param>
        /// <param name="cancellationToken">Cancellation of the local ledger operation; does not revoke the wallet credit.</param>
        /// <returns>The detached existing or new ledger entry for this reward, never a fresh wallet mutation.</returns>
        /// <exception cref="InvalidOperationException">Committed proof is incomplete or conflicts with the reward.</exception>
        /// <remarks>The source payment identifies the referral event, not a second payment. The distinct wallet mutation key prevents duplicate audit rows.</remarks>
        /// <example><code>var row = await ledger.RecordReferralAsync(reward, token);</code></example>
        internal Task<WalletLedgerEntry> RecordReferralAsync(ReferralReward reward, CancellationToken cancellationToken)
        {
            if (reward.RewardAmountToman <= 0 || !reward.BalanceBefore.HasValue || !reward.BalanceAfter.HasValue ||
                (decimal)reward.BalanceBefore.Value + reward.RewardAmountToman != reward.BalanceAfter.Value)
                throw new InvalidOperationException("Referral reward lacks a consistent wallet balance snapshot.");
            return RecordAsync(
                reward.BeneficiaryTelegramUserId,
                WalletLedgerDirections.Credit,
                reward.RewardAmountToman,
                reward.BalanceBefore.Value,
                reward.BalanceAfter.Value,
                WalletLedgerReasons.ReferralReward,
                provider: "referral",
                referenceType: nameof(ReferralReward),
                referenceId: reward.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                orderId: reward.SourcePaymentKey,
                description: reward.RewardKind,
                counterpartyTelegramUserId: reward.BeneficiaryTelegramUserId == reward.ReferrerTelegramUserId
                    ? reward.ReferredTelegramUserId
                    : reward.ReferrerTelegramUserId,
                botId: reward.BotId,
                botType: BotInstanceTypes.Owned,
                idempotencyKey: reward.WalletMutationKey,
                cancellationToken: cancellationToken);
        }

        /// <summary>
        /// Creates a wallet ledger service backed by the runtime users database.
        /// </summary>
        /// <param name="userDbContextFactory">
        /// Per-operation EF Core context factory for <c>users.db</c>. A fresh context prevents concurrent Telegram
        /// receivers from sharing one non-thread-safe change tracker.
        /// </param>
        /// <param name="credentials">Factory-backed global wallet receipt reader; no financial mutations are made here.</param>
        /// <remarks>Returned entries are detached from the disposed context. A matching wallet receipt supplies authoritative balances; this service never changes wallet balances.</remarks>
        public WalletLedgerService(UserDbContextFactory userDbContextFactory, CredentialsStore credentials)
        {
            _userDbContextFactory = userDbContextFactory;
            _credentials = credentials;
        }

        /// <summary>Reads an existing financial audit entry by its unique operation identity.</summary>
        /// <param name="key">Required non-secret ledger idempotency key.</param>
        /// <param name="token">Cancellation of the local read.</param>
        /// <returns>A detached audit entry or null. Historical entries alone do not prove a credentials.db mutation.</returns>
        /// <remarks>Returned entries are detached from the disposed context. A matching wallet receipt supplies authoritative balances; this service never changes wallet balances.</remarks>
        public async Task<WalletLedgerEntry> GetByKeyAsync(string key, CancellationToken token = default)
        {
            await using var db = _userDbContextFactory.CreateDbContext();
            return await db.WalletLedgerEntries.AsNoTracking().SingleOrDefaultAsync(x => x.IdempotencyKey == key, token);
        }

        /// <summary>
        /// Appends one wallet ledger row for a completed credit or debit operation.
        /// </summary>
        /// <param name="telegramUserId">Telegram user id of the wallet owner whose balance changed.</param>
        /// <param name="direction">Ledger direction, normally <see cref="WalletLedgerDirections.Credit" /> or <see cref="WalletLedgerDirections.Debit" />.</param>
        /// <param name="amountToman">Positive transaction amount in Iranian toman; zero or negative values are ignored.</param>
        /// <param name="beforeBalance">Wallet balance in toman before the caller changed the credentials balance.</param>
        /// <param name="afterBalance">Wallet balance in toman after the caller changed the credentials balance.</param>
        /// <param name="reason">Business reason key for reports, such as wallet charge, account purchase, or tenant profit.</param>
        /// <param name="provider">Optional payment provider or source key, such as hooshpay, nowpayments, admin, or tenant_card.</param>
        /// <param name="referenceType">Optional local entity type that caused the ledger row.</param>
        /// <param name="referenceId">Optional local entity id or external provider id used for audit lookup.</param>
        /// <param name="orderId">Optional order id shown in payment/order reports.</param>
        /// <param name="description">Optional human-readable description safe for admin review.</param>
        /// <param name="ownerTelegramUserId">Optional tenant owner Telegram id when the wallet entry belongs to a tenant sale.</param>
        /// <param name="counterpartyTelegramUserId">Optional Telegram id of the other party, such as a tenant customer.</param>
        /// <param name="botId">Bot id that originated the financial event; falls back to the current bot context.</param>
        /// <param name="botUsername">Bot username that originated the financial event; falls back to the current bot context.</param>
        /// <param name="botType">Bot type that originated the financial event; falls back to the current bot context.</param>
        /// <param name="idempotencyKey">
        /// Optional stable financial mutation key. When supplied, repeated calls return the existing ledger row and
        /// do not append a duplicate. The value must not contain secrets.
        /// </param>
        /// <param name="cancellationToken">Cancellation token for the users.db insert.</param>
        /// <returns>The persisted ledger entry, or null when <paramref name="amountToman" /> is not positive.</returns>
        /// <remarks>
        /// Financial settlement code should always supply <paramref name="idempotencyKey"/>. The users.db unique
        /// index is the final duplicate protection, while legacy call sites that omit the key retain append-only
        /// behavior until they are migrated. When an older row has the same provider/reference identity but no key,
        /// the service backfills the key on that row instead of appending a duplicate audit entry.
        /// The lookup and insert share a short users.db transaction, retried on SQLite BUSY/LOCKED at most three
        /// times with fresh contexts. No external request or credentials balance mutation is repeated.
        /// </remarks>
        public async Task<WalletLedgerEntry> RecordAsync(
            long telegramUserId,
            string direction,
            long amountToman,
            long beforeBalance,
            long afterBalance,
            string reason,
            string provider = null,
            string referenceType = null,
            string referenceId = null,
            string orderId = null,
            string description = null,
            long? ownerTelegramUserId = null,
            long? counterpartyTelegramUserId = null,
            string botId = null,
            string botUsername = null,
            string botType = null,
            string idempotencyKey = null,
            CancellationToken cancellationToken = default)
        {
            if (amountToman <= 0)
                return null;

            var normalizedIdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey)
                ? null
                : idempotencyKey.Trim();
            if (normalizedIdempotencyKey?.Length > 240)
                throw new ArgumentException("Wallet ledger idempotency key cannot exceed 240 characters.", nameof(idempotencyKey));

            WalletOperation walletReceipt = null;
            if (normalizedIdempotencyKey != null)
            {
                var receipt = await _credentials.GetWalletOperationAsync(normalizedIdempotencyKey, cancellationToken);
                walletReceipt = receipt;
                if (receipt != null)
                {
                    var signedAmount = direction == WalletLedgerDirections.Debit ? -amountToman : amountToman;
                    if (receipt.TelegramUserId != telegramUserId || receipt.AmountToman != signedAmount)
                        throw new InvalidOperationException("Ledger parameters conflict with the durable wallet receipt.");
                    beforeBalance = receipt.BeforeBalance;
                    afterBalance = receipt.AfterBalance;
                }
            }

            return await SqliteOperation.RunAsync(async cancellationToken =>
            {
                await using var context = _userDbContextFactory.CreateDbContext();
                await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
                if (normalizedIdempotencyKey != null)
                {
                    var existing = await context.WalletLedgerEntries
                        .FirstOrDefaultAsync(x => x.IdempotencyKey == normalizedIdempotencyKey, cancellationToken);
                    if (existing != null)
                    {
                        if (existing.TelegramUserId != telegramUserId || existing.AmountToman != amountToman || existing.Direction != direction)
                            throw new InvalidOperationException("Ledger operation key conflicts with its committed financial parameters.");
                        return existing;
                    }

                    if (!string.IsNullOrWhiteSpace(referenceType) && !string.IsNullOrWhiteSpace(referenceId))
                    {
                        var legacyEntry = await context.WalletLedgerEntries.FirstOrDefaultAsync(
                            x => (x.IdempotencyKey == null || walletReceipt == null) &&
                                 x.TelegramUserId == telegramUserId &&
                                 x.Direction == direction &&
                                 x.AmountToman == amountToman &&
                                 x.BalanceBefore == beforeBalance &&
                                 x.BalanceAfter == afterBalance &&
                                 x.Reason == reason &&
                                 x.Provider == provider &&
                                 x.ReferenceType == referenceType &&
                                 x.ReferenceId == referenceId,
                            cancellationToken);
                        if (legacyEntry != null)
                        {
                            // Backfill the new key on a pre-referral ledger row instead of creating a duplicate audit row.
                            legacyEntry.IdempotencyKey ??= normalizedIdempotencyKey;
                            await context.SaveChangesAsync(cancellationToken);
                            await transaction.CommitAsync(cancellationToken);
                            return legacyEntry;
                        }
                    }
                }

                var entry = new WalletLedgerEntry
                {
                    BotId = string.IsNullOrWhiteSpace(botId) ? BotContextAccessor.CurrentBotId : botId,
                    BotUsername = string.IsNullOrWhiteSpace(botUsername) ? BotContextAccessor.CurrentBotUsername : botUsername,
                    BotType = string.IsNullOrWhiteSpace(botType) ? BotContextAccessor.CurrentBotType : botType,
                    OwnerTelegramUserId = ownerTelegramUserId,
                    TelegramUserId = telegramUserId,
                    CounterpartyTelegramUserId = counterpartyTelegramUserId,
                    Direction = direction,
                    AmountToman = amountToman,
                    BalanceBefore = beforeBalance,
                    BalanceAfter = afterBalance,
                    Reason = reason,
                    Provider = provider,
                    ReferenceType = referenceType,
                    ReferenceId = referenceId,
                    OrderId = orderId,
                    Description = description,
                    IdempotencyKey = normalizedIdempotencyKey,
                    CreatedAtUtc = DateTime.UtcNow
                };

                context.WalletLedgerEntries.Add(entry);
                await context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return entry;
            }, cancellationToken);
        }

        /// <summary>
        /// Reads a newest-first page of wallet ledger rows for one Telegram user.
        /// </summary>
        /// <param name="telegramUserId">Telegram user id whose wallet history should be displayed.</param>
        /// <param name="page">Zero-based page index; negative values are treated as zero.</param>
        /// <param name="pageSize">Requested page size; clamped to a safe range of 1 through 20 rows.</param>
        /// <param name="cancellationToken">Cancellation token for the users.db query.</param>
        /// <returns>A page of bot-wallet ledger entries and the total count available for pagination.</returns>
        /// <remarks>
        /// Direct owned-bot website-wallet payments are deliberately excluded because their balance source is the
        /// Gozargah website, not the bot wallet in <c>credentials.db</c>. Tenant card-to-card base-cost rows are
        /// included even when the provider is <c>gozargah_site_wallet</c>, because they audit the colleague owner's
        /// storefront settlement and should be visible in that owner's transaction history.
        /// </remarks>
        public async Task<(List<WalletLedgerEntry> Items, int TotalCount)> GetPageAsync(
            long telegramUserId,
            int page,
            int pageSize,
            CancellationToken cancellationToken = default)
        {
            page = Math.Max(0, page);
            pageSize = Math.Clamp(pageSize, 1, 20);
            await using var context = _userDbContextFactory.CreateDbContext();
            var query = context.WalletLedgerEntries.AsNoTracking()
                .Where(x => x.TelegramUserId == telegramUserId &&
                            (x.Provider == null ||
                             x.Provider != GozargahSiteWalletProvider ||
                             x.ReferenceType == "tenant-order" ||
                             x.ReferenceType == "tenant-renew-order"))
                .OrderByDescending(x => x.CreatedAtUtc)
                .ThenByDescending(x => x.Id);

            var total = await query.CountAsync(cancellationToken);
            var items = await query.Skip(page * pageSize).Take(pageSize).ToListAsync(cancellationToken);
            return (items, total);
        }

        /// <summary>
        /// Loads a single wallet ledger row owned by a Telegram user.
        /// </summary>
        /// <param name="telegramUserId">Telegram user id used as the ownership guard for the lookup.</param>
        /// <param name="id">Internal users.db ledger entry id selected from an inline callback.</param>
        /// <param name="cancellationToken">Cancellation token for the users.db query.</param>
        /// <returns>
        /// The matching bot-wallet ledger entry, or null when the id does not belong to the user or represents a
        /// direct website-wallet debit that should not be shown in the bot-wallet history. Tenant base-cost
        /// website-wallet rows are visible because they belong to colleague storefront settlement audit.
        /// </returns>
        public async Task<WalletLedgerEntry> GetByIdAsync(long telegramUserId, int id, CancellationToken cancellationToken = default)
        {
            await using var context = _userDbContextFactory.CreateDbContext();
            return await context.WalletLedgerEntries
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.Id == id &&
                         x.TelegramUserId == telegramUserId &&
                         (x.Provider == null ||
                          x.Provider != GozargahSiteWalletProvider ||
                          x.ReferenceType == "tenant-order" ||
                          x.ReferenceType == "tenant-renew-order"),
                    cancellationToken);
        }
    }
}
