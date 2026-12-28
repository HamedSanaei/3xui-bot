using Adminbot.Application.Orders;
using Adminbot.Domain;
using Adminbot.Domain.Orders;
using Adminbot.Domain.Pricing;

namespace Adminbot.Services.Orders;

/// <summary>Coordinates accepted owned orders without importing Telegram, handling catalog selection, or authorizing another POST on recovery.</summary>
/// <param name="journal">Users database for immutable orders and single-use delivery claims.</param>
/// <param name="operations">Existing per-slot XUI identity and creation receipt store.</param>
/// <param name="purchases">Panel provisioning adapter used only for the insertion winner.</param>
/// <param name="configuration">Live panel transport settings, not a source of recovery prices.</param>
/// <param name="logger">Operational failure sink. Log only slot positions and exception types, never panel data.</param>
/// <remarks>Validate the caller and quota at admission. After admission only matching bot, payer, chat, panel and wallet may resume.</remarks>
public sealed class OwnedPurchaseExecution(OwnedPurchaseJournal journal, XuiV3CreationOperationStore operations,
    XuiV3PurchaseService purchases, IConfiguration configuration, ILogger<OwnedPurchaseExecution> logger)
{
    /// <summary>Snapshots the resolved catalog fields relevant to a customer's approval.</summary>
    /// <param name="plan">Authorized owned plan resolved once for the current request.</param>
    /// <param name="selection">Validated selection with duration or unlimited-plan key and requested quantity.</param>
    /// <param name="colleague">Live colleague role used for audience and price selection.</param>
    /// <returns>Non-secret terms for preview and final validation, in bytes, days and whole toman.</returns>
    /// <remarks>Use the live authorized selection only at admission. Previously accepted items retain the stored price and role on recovery.</remarks>
    /// <example><code>var stamp = OwnedPurchaseExecution.Quote(plan, selection, profile.IsColleague).Issue();</code></example>
    public static PurchaseQuote Quote(XuiV3ResolvedPurchase plan, XuiV3PurchaseSelection selection, bool colleague) =>
        new(plan.Service.Key, plan.IsUnlimited ? selection.UnlimitedPlanKey : selection.DurationKey,
            XuiV3PurchaseService.NormalizeAccountCount(selection.AccountCount), plan.TrafficBytes,
            plan.DurationDays, plan.LimitIp, plan.IsUnlimited, colleague, plan.PriceToman);

    /// <summary>Registers every slot and funds none; only the insertion winner may run the first provisioning pass.</summary>
    /// <param name="buyer">Positive authenticated owned customer, payer and account recipient.</param>
    /// <param name="state">Current bot's persisted confirmation with a nonempty session ID.</param>
    /// <param name="chatId">Numeric private Telegram chat of this confirmation.</param>
    /// <param name="server">Current authorized XUI endpoint and private transport settings.</param>
    /// <param name="selection">Validated selection including comment; the comment never enters order tables.</param>
    /// <param name="resolved">Final accepted owned catalog snapshot; never re-resolved per slot.</param>
    /// <param name="siteWallet">True for an admitted site-wallet payment, false for the global bot balance.</param>
    /// <param name="token">Cancellation before or during creation; already-started operations remain read-only on resume.</param>
    /// <returns>The sealed order and private delivery data, or null if a competing order, legacy reservation or stale
    /// conversation prevented admission. A null result never authorizes a second provisioning attempt.</returns>
    /// <remarks>A refused admission has no funding route proof. Keep all existing reservations for operator review.</remarks>
    /// <exception cref="InvalidOperationException">The recorded panel evidence conflicts with the accepted order.</exception>
    /// <example><code>var started = await execution.TryStartAsync(buyer, state, chat, server, selection, plan, false, token);</code></example>
    public async Task<(OwnedPurchaseOrder Order, XuiV3BulkCreationResult Batch)?> TryStartAsync(
        CredUser buyer, User state, long chatId, ServerInfo server, XuiV3PurchaseSelection selection,
        XuiV3ResolvedPurchase resolved, bool siteWallet, CancellationToken token)
    {
        var botId = BotContextAccessor.CurrentBotId;
        var terms = Quote(resolved, selection, buyer.IsColleague);
        var order = new OwnedPurchaseOrder
        {
            Id = $"purchase:{botId}:{state.PurchaseSessionId}", BotId = botId, BuyerId = buyer.TelegramUserId,
            ChatId = chatId, PanelKey = XuiV3LinkChangeOperationStore.BuildPanelKey(server), SiteWallet = siteWallet,
            ServiceKey = terms.Service, ServiceName = resolved.Service.DisplayName, PlanKey = terms.Plan,
            IsUnlimited = terms.FirstUse, TrafficGb = resolved.TrafficGb, TrafficBytes = terms.TrafficBytes,
            DurationDays = terms.Days, Quantity = terms.Quantity, UnitToman = terms.UnitToman, AcceptedAtUtc = DateTime.UtcNow
        };
        if (!await journal.StartAsync(order, token))
            return null;

        var batch = await purchases.CreateApprovedBatchAsync(buyer, server, selection, server.Url,
            new XuiV3BulkCreateOptions
            {
                BulkOrderId = order.Id, AccountCount = terms.Quantity, UserComment = selection.UserComment,
                CreatedByTelegramUserId = buyer.TelegramUserId, LastUpdatedByTelegramUserId = buyer.TelegramUserId,
                LastAction = "customer-create", NextAccountCounter = state.AccountCounter + 1,
                // Sealing advances the counter once. An API response must not overwrite the pending quote.
                SaveUserStatus = false
            }, resolved, token);
        order = await journal.SealAsync(order, token);
        if (batch.TotalSuccessfulPriceToman != order.ProvenSubtotal() ||
            batch.SuccessfulCount != order.Items.Count(x => x.Result == PurchaseItemResult.Applied))
            throw new InvalidOperationException("Panel result requires read-only recovery.");
        return (order, batch);
    }

    /// <summary>Reconstructs a paid or interrupted order from its existing creation keys, with live GET-only ownership checks.</summary>
    /// <param name="prior">Original immutable order, already matched to the current bot, buyer, private chat and funding route.</param>
    /// <param name="server">Same panel verified by its opaque key; never redirected to another panel.</param>
    /// <param name="token">Cancellation of local reads and GET requests; it never releases a POST or delivery claim.</param>
    /// <returns>Frozen subtotal and authorized delivery data. No new panel mutation, catalog pricing or financial effect.</returns>
    /// <exception cref="InvalidOperationException">An item, reserved owner, subscription or observed UUID no longer matches.</exception>
    /// <remarks>Unattempted slots remain unattempted. A lost Telegram response leaves only that position uncertain.</remarks>
    /// <example><code>var (order, result) = await execution.ResumeAsync(prior, server, token);</code></example>
    public async Task<(OwnedPurchaseOrder Order, XuiV3BulkCreationResult Batch)> ResumeAsync(
        OwnedPurchaseOrder prior, ServerInfo server, CancellationToken token)
    {
        var order = prior.SealedAtUtc.HasValue ? prior : await journal.SealAsync(prior, token);
        var batch = new XuiV3BulkCreationResult
        {
            BulkOrderId = order.Id, RequestedCount = order.Quantity, UnitPriceToman = order.UnitToman,
            TotalRequestedPriceToman = PricePolicy.ForAccounts(order.UnitToman, order.Quantity),
            ServiceKey = order.ServiceKey, ServiceName = order.ServiceName, DurationDays = order.DurationDays,
            IsUnlimited = order.IsUnlimited, TrafficGb = order.TrafficGb, TrafficBytes = order.TrafficBytes,
            TotalSuccessfulPriceToman = order.ProvenSubtotal()
        };
        foreach (var slot in order.Items.OrderBy(x => x.Position))
        {
            if (slot.Result != PurchaseItemResult.Applied)
            {
                batch.Failures.Add(new XuiV3BulkCreationFailure
                {
                    Index = slot.Position, Message = XuiV3UserSafeError.ForAccountCreation("interrupted")
                });
                break;
            }
            batch.SuccessfulCount++;
            if (slot.SendStartedAtUtc.HasValue) continue;

            var operation = await operations.FindAsync(slot.OperationKey, token);
            if (operation?.Outcome != XuiV3CreationOutcome.Applied || operation.TelegramUserId != order.BuyerId ||
                operation.PanelKey != order.PanelKey || order.PanelKey != XuiV3LinkChangeOperationStore.BuildPanelKey(server))
                throw new InvalidOperationException("Purchase evidence is unavailable.");
            batch.CreatedAccounts.Add(await ApiServicev3.ReadPurchasedAccountAsync(
                server, configuration, operation, order.TrafficGb, order.TrafficBytes, order.DurationDays, token));
        }
        return (order, batch);
    }

    /// <summary>Compensates the proven prefix only after the website refused funding before any debit attempt.</summary>
    /// <param name="order">Original stopped owned order; the caller must have won its irreversible refusal transition.</param>
    /// <param name="server">Same authorized panel captured on admission.</param>
    /// <param name="batch">Created items from this order, with original UUID and subscription evidence.</param>
    /// <param name="token">Cancellation of the single compensation pass; interrupted deletes require review.</param>
    /// <returns>True only if every applied position was checked and deleted. False never permits automatic retries.</returns>
    /// <remarks>Called only by the foreground refusal winner. Unknown website outcomes must not enter this path.
    /// Each private identity is rechecked live. Neither incomplete proof nor a failed delete can trigger a local debit.</remarks>
    /// <exception cref="InvalidOperationException">The order is not definitively stopped or the batch is unrelated.</exception>
    /// <example><code>var cleared = await execution.CompensateRefusalAsync(order, panel, batch, token);</code></example>
    public async Task<bool> CompensateRefusalAsync(OwnedPurchaseOrder order, ServerInfo server,
        XuiV3BulkCreationResult batch, CancellationToken token)
    {
        if (!order.SiteWallet || order.StoppedAtUtc == null || order.FundedAtUtc != null || order.SettledAtUtc != null ||
            order.PanelKey != XuiV3LinkChangeOperationStore.BuildPanelKey(server) || order.Id != batch.BulkOrderId ||
            batch.CreatedAccounts.Count != order.Items.Count(x => x.Result == PurchaseItemResult.Applied))
            throw new InvalidOperationException("Invalid purchase compensation.");

        var cleared = true;
        for (var i = 0; i < batch.CreatedAccounts.Count; i++)
        {
            try
            {
                if (await ApiServicev3.TryDeleteUnfundedPurchaseAsync(server, configuration, order.BuyerId,
                        batch.CreatedAccounts[i], token))
                    continue;
                logger.LogWarning("Owned purchase compensation unconfirmed. Position={Position}", i + 1);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                logger.LogWarning("Owned purchase compensation interrupted. Position={Position} ErrorType={ErrorType}",
                    i + 1, ex.GetType().Name);
            }
            cleared = false;
        }
        return cleared;
    }
}
