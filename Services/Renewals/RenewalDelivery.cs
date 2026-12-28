using System.Globalization;
using Adminbot.Domain;
using Adminbot.Domain.Access;
using Adminbot.Domain.Accounts;
using Adminbot.Domain.Conversations;
using Adminbot.Utils;
using Newtonsoft.Json;
using static System.Net.WebUtility;

namespace Adminbot.Services.Renewals;

/// <summary>Builds customer-safe delivery snapshots and receipts without inferring account access from payment.</summary>
/// <remarks>Shared by initial notifications and explicit resends. Old purchase snapshots retain their fallback;
/// old renewal snapshots without a disclosure decision are receipt-only, even if they contain a subscription URL.</remarks>
internal static class RenewalDelivery
{
    /// <summary>Renders the management card only for an authorized owner in a private chat.</summary>
    /// <param name="privateOwner">True only for existing management authority and the same private chat.</param>
    /// <param name="email">Public renewal target label from the locked operation.</param>
    /// <param name="renderPrivateCard">Deferred owned-bot card renderer including private subscription and comment.</param>
    /// <returns>HTML for the account owner or an escaped identifier without private data for another payer.</returns>
    /// <remarks>Never construct a subscription URL for a receipt-only payer.</remarks>
    /// <example><code>var text = OwnedDetails(isPrivateOwner, account.Email, RenderCard);</code></example>
    internal static string OwnedDetails(bool privateOwner, string email, Func<string> renderPrivateCard) =>
        privateOwner ? renderPrivateCard() : $"اکانت: <code>{HtmlEncode(email)}</code>";

    /// <summary>Recognizes a renewal on both current and historical notification paths.</summary>
    /// <param name="order">Stored storefront order, not callback input.</param>
    /// <returns>True for renewals, false for purchases.</returns>
    /// <remarks>Check the stored order kind, not the presence of a subscription link: valid third-party renewals carry none.</remarks>
    /// <example><code>if (RenewalDelivery.IsRenewal(order)) ShowReceiptOnly();</code></example>
    internal static bool IsRenewal(TenantBotOrder order) =>
        string.Equals(order.OrderKind, TenantBotOrderKinds.Renew, StringComparison.OrdinalIgnoreCase);

    /// <summary>Authorized recipient embedded only in new order JSON, not mapped as a database entity.</summary>
    private sealed class DeliverySnapshot : XuiV3AccountCreationResult
    {
        /// <summary>Originating internal storefront; blank when no subscription may be delivered.</summary>
        public string AuthorizedBotId { get; set; }

        /// <summary>Original account owner's Telegram user id; zero for receipt-only delivery.</summary>
        public long AuthorizedCustomerId { get; set; }
    }

    /// <summary>Checks original account ownership separately from the right to pay for a tenant renewal.</summary>
    /// <param name="order">Storefront and authenticated payer captured at order creation.</param>
    /// <param name="client">Panel client with original owner evidence, never an identity constructed from the payer.</param>
    /// <returns>True only for non-conflicting original ownership in this storefront. No management action is performed.</returns>
    /// <remarks>Use the order's identity rather than ambient context when recovering after restart.</remarks>
    /// <example><code>if (RenewalDelivery.IsTenantOwner(order, client)) QueueOwnerMirror();</code></example>
    internal static bool IsTenantOwner(TenantBotOrder order, XuiV3Client client) =>
        new AccountAccess(new ConversationKey(order.TenantBotId, order.CustomerTelegramUserId),
            BotOwnershipKind.Tenant).CanManage(XuiV3BotFlowService.ReadAccountOwnership(client));

    /// <summary>Stages a minimal, owner-bound renewal receipt on the original tenant order.</summary>
    /// <param name="order">Tracked paid renewal order; the caller commits it with ledger and notification intents.</param>
    /// <param name="client">Exact renewed account, including original contact metadata.</param>
    /// <param name="renewal">Frozen grant in whole GB, bytes and signed expiry milliseconds.</param>
    /// <param name="server">Original panel used only for local subscription formatting. Never log its credentials.</param>
    /// <returns>True if this customer also owns the account, allowing the ordinary storefront website mirror.</returns>
    /// <remarks>No network access. External renewals never put a subscription or private comment in delivery JSON.</remarks>
    /// <example><code>var owned = RenewalDelivery.Stage(order, client, grant, server);</code></example>
    internal static bool Stage(TenantBotOrder order, XuiV3Client client, XuiV3RenewalCalculation renewal, ServerInfo server)
    {
        var owned = IsTenantOwner(order, client);
        order.CreatedAccountEmail = client.Email;
        order.CreatedSubLink = owned ? ApiServicev3.BuildSubscriptionLink(server, client.SubId ?? client.Email) : null;
        order.CreatedAccountJson = JsonConvert.SerializeObject(new DeliverySnapshot
        {
            Success = true, Email = client.Email,
            AuthorizedBotId = owned ? order.TenantBotId : null,
            AuthorizedCustomerId = owned ? order.CustomerTelegramUserId : 0,
            SubLink = order.CreatedSubLink, TrafficGb = renewal.RenewedTrafficGb,
            TrafficBytes = renewal.TotalBytesAfterRenew, ExpiryTime = renewal.UpdatedExpiryTime,
            DurationDays = renewal.FinalDurationDays
        });
        return owned;
    }

    /// <summary>Reconstructs customer delivery without trusting a historical renewal URL by itself.</summary>
    /// <param name="order">Original tenant order; null or missing identity yields no delivery.</param>
    /// <returns>A detached customer snapshot or null. A renewal URL is for the verified private customer chat only.</returns>
    /// <remarks>Do not pass this result to a store operator. Purchases retain the original column fallback.</remarks>
    /// <example><code>var stored = RenewalDelivery.Read(order);</code></example>
    internal static XuiV3AccountCreationResult Read(TenantBotOrder order)
    {
        if (order == null)
            return null;
        DeliverySnapshot stored = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(order.CreatedAccountJson))
                stored = JsonConvert.DeserializeObject<DeliverySnapshot>(order.CreatedAccountJson);
        }
        catch (JsonException)
        {
            // Malformed legacy JSON may still have a valid order and email, never an authorization.
        }
        stored ??= new DeliverySnapshot();
        stored.Success = true;
        if (string.IsNullOrWhiteSpace(stored.Email))
            stored.Email = order.CreatedAccountEmail;
        if (IsRenewal(order))
        {
            var authorized = !string.IsNullOrWhiteSpace(order.TenantBotId) && stored.AuthorizedBotId == order.TenantBotId &&
                stored.AuthorizedCustomerId > 0 && stored.AuthorizedCustomerId == order.CustomerTelegramUserId &&
                (order.CustomerChatId == 0 || order.CustomerChatId == order.CustomerTelegramUserId) &&
                string.Equals(order.TargetAccountEmail, stored.Email, StringComparison.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(stored.Email))
                return null;
            // Whitelist receipt fields: legacy JSON may also contain a raw config, UUID, or private comment.
            return new XuiV3AccountCreationResult
            {
                Email = stored.Email, Success = true, SubLink = authorized ? stored.SubLink : null,
                TrafficGb = stored.TrafficGb, TrafficBytes = stored.TrafficBytes, DurationDays = stored.DurationDays,
                ExpiryTime = stored.ExpiryTime
            };
        }
        if (string.IsNullOrWhiteSpace(stored.SubLink))
            stored.SubLink = order.CreatedSubLink;
        return string.IsNullOrWhiteSpace(stored.Email) && string.IsNullOrWhiteSpace(stored.SubLink) ? null : stored;
    }

    /// <summary>Formats a renewal receipt, exposing a subscription only to an authorized customer.</summary>
    /// <param name="order">Original fulfilled tenant order with sale amount in whole toman.</param>
    /// <param name="created">Customer-safe snapshot from <see cref="Read"/> for this order.</param>
    /// <param name="customer">True only for private customer delivery, never for staff or owner receipts.</param>
    /// <returns>HTML-safe Telegram receipt with the confirmed term and no links for other payers or staff.</returns>
    /// <remarks>The customer flag controls presentation only. Never pass an unfiltered panel result in place of the recipient-bound snapshot.</remarks>
    /// <example><code>var text = RenewalDelivery.Receipt(order, stored, customer: true);</code></example>
    internal static string Receipt(TenantBotOrder order, XuiV3AccountCreationResult created, bool customer)
    {
        var duration = created.DurationDays <= 0 ? "نامحدود" : created.DurationDays + " روز";
        return "✅ <b>اکانت شما با موفقیت تمدید شد.</b>\n\n" +
               $"اکانت: <code>{HtmlEncode(created.Email)}</code>\n" +
               $"شماره سفارش: <code>{HtmlEncode(order.OrderId)}</code>\n" +
               $"مبلغ پرداختی: <code>{HtmlEncode(order.SalePriceToman.FormatCurrency())}</code>\n" +
               (created.TrafficGb > 0 ? $"حجم تمدید: <code>{created.TrafficGb.ToString(CultureInfo.InvariantCulture)} GB</code>\n" : string.Empty) +
               $"مدت نهایی: <code>{HtmlEncode(duration)}</code>" +
               (customer && !string.IsNullOrWhiteSpace(created.SubLink)
                   ? $"\nساب‌لینک: <code>{HtmlEncode(created.SubLink)}</code>" : string.Empty);
    }
}
