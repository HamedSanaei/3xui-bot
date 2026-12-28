using Adminbot.Application.Conversations;
using Adminbot.Domain;
using Adminbot.Domain.Conversations;
using Microsoft.EntityFrameworkCore;

/// <summary>Reads and writes detached conversation snapshots using a fresh users.db context per operation.</summary>
/// <remarks>State belongs to BotId plus TelegramUserId; one Telegram user can hold independent state in every bot.</remarks>
public sealed class UserStateStore : IConversationTransientResetPort
{
    private readonly UserDbContextFactory _factory;
    /// <summary>Creates a singleton-safe conversation store.</summary>
    /// <param name="factory">Required users.db factory; no live tracker is retained.</param>
    /// <remarks>The active bot context scopes all state reads and writes. Returned snapshots cannot be attached to another context or reused as another bot's state.</remarks>
    public UserStateStore(UserDbContextFactory factory) => _factory = factory;

    /// <summary>Creates the store used by static legacy transport helpers after startup configures the database path.</summary>
    /// <returns>A factory-backed store using the configured users.db path and the standard five-second busy timeout.</returns>
    /// <remarks>Production dependency-injected services should use their injected store. This compatibility entry point
    /// owns no database context and must be called only after Program sets UserDbContext.DatabasePath.</remarks>
    public static UserStateStore ForConfiguredDatabase() => new(new UserDbContextFactory(
        new DbContextOptionsBuilder<UserDbContext>().UseSqlite(SqliteOperation.ConnectionString(UserDbContext.DatabasePath)).Options));

    /// <summary>Loads an owned or tenant bot's conversation as a detached legacy snapshot.</summary>
    /// <param name="userId">Telegram sender id; the owning bot comes from the active execution context.</param>
    /// <returns>A detached state or an empty User with the requested id; no implicit row is inserted.</returns>
    /// <remarks>The active bot context scopes all state reads and writes. Returned snapshots cannot be attached to another context or reused as another bot's state.</remarks>
    public async Task<User> GetUserStatus(long userId)
    {
        var botId = BotContextAccessor.CurrentBotId;
        await using var db = _factory.CreateDbContext();
        var row = await db.BotUserStates.AsNoTracking().SingleOrDefaultAsync(x => x.BotId == botId && x.TelegramUserId == userId);
        return row?.ToUser() ?? new User { Id = userId };
    }

    /// <summary>Applies partial conversation fields for the active bot, preserving omitted null fields.</summary>
    /// <param name="user">Required detached state; Id is the Telegram sender, never a chat or database id.</param>
    /// <returns>A task completing when the bot-scoped partial update commits.</returns>
    /// <remarks>Uses BotUserState.ApplyPartial: null preserves an existing field and an empty string clears it.</remarks>
    /// <example><code>await store.SaveUserStatus(new User { Id = senderId, LastStep = "select-duration" });</code></example>
    public Task SaveUserStatus(User user) => WriteAsync(user, clear: false, replace: true);

    /// <summary>Clears transient state while preserving the bot/user's long-lived counters.</summary>
    /// <param name="user">Required snapshot identifying the Telegram sender; other fields are ignored.</param>
    /// <returns>A task completing after the single local clear commits.</returns>
    /// <remarks>Never removes wallets, payments, orders, accounts, or another bot's state.</remarks>
    public Task ClearUserStatus(User user) => WriteAsync(user, clear: true, replace: false);

    /// <summary>
    /// Clears transient conversation fields for an explicitly addressed <see cref="ConversationKey"/> without relying
    /// on ambient bot context.
    /// </summary>
    /// <param name="key">Exact internal bot id and Telegram user id whose transient conversation should be cleared.</param>
    /// <param name="cancellationToken">Cancellation token for the short local SQLite write transaction.</param>
    /// <returns>A task completing after the scoped clear commits.</returns>
    /// <remarks>
    /// Implements <see cref="IConversationTransientResetPort"/> for <see cref="ConversationResetCoordinator"/>.
    /// Long-lived counters, trial cooldowns, <c>PendingReceiptOrderDbId</c>, wallets, orders, receipts, and sibling
    /// bots' rows remain untouched.
    /// </remarks>
    public Task ClearTransientAsync(ConversationKey key, CancellationToken cancellationToken) =>
        WriteForBotAsync(key.BotId, new User { Id = key.TelegramUserId }, clear: true, replace: false, cancellationToken);

    /// <summary>Atomically clears stale transient fields and installs an explicit replacement state.</summary>
    /// <param name="user">Required replacement snapshot keyed by the Telegram sender id.</param>
    /// <returns>A task completing after clear and replacement commit together.</returns>
    /// <remarks>Long-lived counters are preserved. No caller can observe an intermediate committed empty state.</remarks>
    public Task ResetUserStatus(User user) => WriteAsync(user, clear: true, replace: true);

    /// <summary>Evaluates the legacy creation prerequisites without inserting or tracking state.</summary>
    /// <param name="teluserid">Telegram sender id in the active bot.</param>
    /// <returns>True when all required legacy create fields are present; false for a missing state.</returns>
    /// <remarks>The active bot context scopes all state reads and writes. Returned snapshots cannot be attached to another context or reused as another bot's state.</remarks>
    public async Task<bool> IsUserReadyToCreate(long teluserid)
    {
        var row = await GetUserStatus(teluserid);
        return ConversationStateTransition.IsReadyToCreate(ToSnapshot(row));
    }

    /// <summary>Evaluates the legacy renewal prerequisites without changing conversation state.</summary>
    /// <param name="teluserid">Telegram sender id in the active bot.</param>
    /// <returns>True when the last step, period, and traffic fields are present; false otherwise.</returns>
    /// <remarks>The active bot context scopes all state reads and writes. Returned snapshots cannot be attached to another context or reused as another bot's state.</remarks>
    public async Task<bool> IsUserReadyToUpdate(long teluserid)
    {
        var row = await GetUserStatus(teluserid);
        return ConversationStateTransition.IsReadyToUpdate(ToSnapshot(row));
    }

    /// <summary>Projects the selection fields required for conversation routing.</summary>
    /// <param name="row">Required user view of the already resolved bot and Telegram sender.</param>
    /// <returns>Detached routing values only; not a quote, authorization or writable state row.</returns>
    /// <remarks>The snapshot contains no recipient identifier. Keep it within the same conversation.</remarks>
    /// <example><code>var selection = ToSnapshot(user);</code></example>
    private static ConversationStateSnapshot ToSnapshot(User row) => new()
    {
        LastStep = row.LastStep,
        SelectedCountry = row.SelectedCountry,
        SelectedPeriod = row.SelectedPeriod,
        Type = row.Type,
        TotalGb = row.TotoalGB
    };

    /// <summary>
    /// Durably records the exact tenant card-to-card order whose receipt image the customer is about to send.
    /// </summary>
    /// <param name="userId">Telegram sender id of the customer; the owning bot comes from the active execution context.</param>
    /// <param name="orderDbId">
    /// Internal <c>users.db</c> id of the tenant order the customer selected with <c>TN:receipt:{orderDbId}</c>. Never a
    /// public order id and never a Telegram or panel identifier.
    /// </param>
    /// <param name="cancellationToken">Cancellation token for the short write transaction.</param>
    /// <returns>A task completing after the bot-scoped target commits.</returns>
    /// <remarks>
    /// The row is keyed by the composite BotId plus TelegramUserId pair, so recording a target in one storefront never
    /// affects the same customer's state in another bot. The value is an intent pointer only and grants no authority:
    /// the receipt handler revalidates the order's bot, customer, provider, and fulfillment state before persisting.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="orderDbId" /> is not positive.</exception>
    public async Task SetPendingReceiptTargetAsync(long userId, int orderDbId, CancellationToken cancellationToken = default)
    {
        if (orderDbId <= 0)
            throw new ArgumentOutOfRangeException(nameof(orderDbId), orderDbId, "A pending receipt target must be a real order id.");

        var botId = BotContextAccessor.CurrentBotId;
        await SqliteOperation.RunAsync(async token =>
        {
            await using var db = _factory.CreateDbContext();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var row = await db.BotUserStates.SingleOrDefaultAsync(x => x.BotId == botId && x.TelegramUserId == userId, token);
            if (row == null)
            {
                row = BotUserState.FromUser(botId, new User { Id = userId });
                db.BotUserStates.Add(row);
            }

            row.PendingReceiptOrderDbId = orderDbId;
            row.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// Reads the durable receipt-upload target recorded for one bot and Telegram user.
    /// </summary>
    /// <param name="userId">Telegram sender id of the customer; the owning bot comes from the active execution context.</param>
    /// <param name="cancellationToken">Cancellation token for the short read.</param>
    /// <returns>
    /// The recorded internal order id, or <c>null</c> when the customer never pressed a receipt button in this bot or the
    /// target was already consumed or cleared.
    /// </returns>
    /// <remarks>
    /// A <c>null</c> result is the only case where the receipt handler may fall back to its legacy newest-eligible order
    /// lookup, which keeps receipts for orders created before this column existed working during rollout.
    /// </remarks>
    public async Task<int?> GetPendingReceiptTargetAsync(long userId, CancellationToken cancellationToken = default)
    {
        var botId = BotContextAccessor.CurrentBotId;
        await using var db = _factory.CreateDbContext();
        return await db.BotUserStates.AsNoTracking()
            .Where(x => x.BotId == botId && x.TelegramUserId == userId)
            .Select(x => x.PendingReceiptOrderDbId)
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// Clears the durable receipt-upload target after it was consumed, or after it was proven no longer eligible.
    /// </summary>
    /// <param name="userId">Telegram sender id of the customer; the owning bot comes from the active execution context.</param>
    /// <param name="cancellationToken">Cancellation token for the short write.</param>
    /// <returns>A task completing after the target is cleared. Clearing a missing row is a no-op.</returns>
    /// <remarks>
    /// Deliberately does not touch any other conversation field, so a purchase or renewal in progress is never disturbed
    /// by consuming a receipt target.
    /// </remarks>
    public async Task ClearPendingReceiptTargetAsync(long userId, CancellationToken cancellationToken = default)
    {
        var botId = BotContextAccessor.CurrentBotId;
        await SqliteOperation.RunAsync(async token =>
        {
            await using var db = _factory.CreateDbContext();
            await db.BotUserStates
                .Where(x => x.BotId == botId && x.TelegramUserId == userId && x.PendingReceiptOrderDbId != null)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.PendingReceiptOrderDbId, (int?)null)
                    .SetProperty(x => x.UpdatedAtUtc, DateTime.UtcNow), token);
            return true;
        }, cancellationToken);
    }

    /// <summary>Reloads and modifies one bot/user row inside a short conflict-safe transaction.</summary>
    /// <param name="user">Required detached replacement or partial snapshot.</param>
    /// <param name="clear">Whether to clear transient fields first.</param>
    /// <param name="replace">Whether to apply supplied partial fields after clearing.</param>
    /// <returns>A task completing after the transaction commits; failures never hold a live context.</returns>
    /// <remarks>The writer transaction serializes only local SQLite work. No external call is permitted in this delegate.</remarks>
    private Task WriteAsync(User user, bool clear, bool replace) =>
        WriteForBotAsync(BotContextAccessor.CurrentBotId, user, clear, replace, CancellationToken.None);

    /// <summary>Commits a reset, partial update or reset followed by an update for one conversation.</summary>
    /// <param name="botId">Logical bot ID resolved by the host. Empty uses the legacy default bot.</param>
    /// <param name="user">Required state input whose Id is the Telegram sender ID, not a tenant or chat ID.</param>
    /// <param name="clear">Clear transient state before applying any supplied fields when true.</param>
    /// <param name="replace">When true, apply supplied fields; null values preserve the state left by the clear step.</param>
    /// <param name="cancellationToken">Cancellation from the owning update, including SQLite admission and commit.</param>
    /// <returns>Completion after the transaction commits. No caller save is required.</returns>
    /// <remarks>Both keys participate in the lookup. A missing row starts empty. SQLite retry encloses the entire local transaction, never a provider call.</remarks>
    /// <exception cref="ArgumentNullException">The user input was null.</exception>
    /// <exception cref="OperationCanceledException">Cancellation was observed during the database operation.</exception>
    /// <example><code>await WriteForBotAsync(botId, user, clear: true, replace: false, cancellationToken: token);</code></example>
    private async Task WriteForBotAsync(string botId, User user, bool clear, bool replace, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        var resolvedBotId = string.IsNullOrWhiteSpace(botId) ? BotContextAccessor.DefaultBotId : botId;
        await SqliteOperation.RunAsync(async token =>
        {
            await using var db = _factory.CreateDbContext();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var row = await db.BotUserStates.SingleOrDefaultAsync(x => x.BotId == resolvedBotId && x.TelegramUserId == user.Id, token);
            if (row == null)
            {
                row = BotUserState.FromUser(resolvedBotId, new User { Id = user.Id });
                db.BotUserStates.Add(row);
            }
            if (clear) row.Clear();
            if (replace) row.ApplyPartial(user);
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return true;
        }, cancellationToken);
    }
}
