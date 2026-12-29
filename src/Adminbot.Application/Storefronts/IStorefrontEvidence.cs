namespace Adminbot.Application.Storefronts;

/// <summary>Payload-free counts for one authorized bot/customer pair, never a replacement for access checks.</summary>
/// <param name="HasConversation">Whether an exact bot-scoped state exists; never inferred from the global profile.</param>
/// <param name="InboxEntries">Remaining inbound updates for this actor and route after normal retention.</param>
/// <param name="OwnedOrders">Owned purchases on this route by this payer, excluding other bots.</param>
/// <param name="Renewals">Reservations by the payer on this route, regardless of the panel account owner.</param>
public sealed record BotActivity(bool HasConversation, long InboxEntries, long OwnedOrders, long Renewals);

/// <summary>Strictly linked evidence for one tenant order. Absence is not proof that an effect failed.</summary>
/// <param name="GatewayLinks">Number of matching direct payment pointers across supported tenant adapters, not paid invoices.</param>
/// <param name="ManualReceipt">True only if the order and card receipt agree on both order identities and all parties.</param>
/// <param name="LedgerEntries">Number of matching store ledger projections; does not infer or authorize settlement.</param>
/// <param name="Notifications">Number of outbox rows for this order, independent of money movement.</param>
/// <param name="Renewals">Linked reservations by the same payer and tenant using the public order reference.</param>
public sealed record TenantEvidence(int GatewayLinks, bool ManualReceipt, long LedgerEntries, long Notifications, long Renewals);

/// <summary>Read-only verification of scoped relationships after a storage handover. Never accepts raw SQL.</summary>
/// <remarks>Internal comparison only; callers must independently authorize the route. No balances, receipt photos,
/// provider payloads, contact data, customer selections or panel details leave the store.</remarks>
public interface IStorefrontEvidence
{
    /// <summary>Checks bot-scoped conversation, ingress, purchase and renewal history in one snapshot.</summary>
    /// <param name="bot">Exact nonempty owned or tenant runtime bot key, not its token or username.</param>
    /// <param name="customer">Positive numeric Telegram actor in that bot, not an account or chat id.</param>
    /// <param name="token">Cancellation of the query only.</param>
    /// <returns>Detached private counts, possibly all zero. Never an access grant or permission to retry.</returns>
    /// <remarks>Global wallet identity is not evidence of a conversation on a different bot.</remarks>
    /// <exception cref="ArgumentException">Missing bot key or nonpositive actor.</exception>
    /// <example><code>var scope = await evidence.ActivityAsync(botId, actorId, token);</code></example>
    Task<BotActivity> ActivityAsync(string bot, long customer, CancellationToken token);

    /// <summary>Checks order relationships without treating a notification or invoice as money received.</summary>
    /// <param name="store">Exact nonempty internal tenant bot key, never inferred from a customer.</param>
    /// <param name="owner">Positive Telegram owner id recorded when the order was accepted.</param>
    /// <param name="customer">Positive Telegram buyer id within the specified store.</param>
    /// <param name="orderId">Positive local database key; not a gateway id or public order string.</param>
    /// <param name="token">Cancellation of the read only.</param>
    /// <returns>Detached private evidence, or null when the order is missing or outside the exact scope.</returns>
    /// <remarks>Legacy missing links remain missing. Never backfill or settle from this query.</remarks>
    /// <exception cref="ArgumentException">Missing store key or nonpositive identifiers.</exception>
    /// <example><code>var links = await evidence.TenantAsync(storeId, ownerId, buyerId, order.Id, token);</code></example>
    Task<TenantEvidence?> TenantAsync(string store, long owner, long customer, int orderId, CancellationToken token);
}
