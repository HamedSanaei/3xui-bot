using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace Adminbot.Telegram.Routing;

/// <summary>
/// Restricts receiver subscriptions and durable inbox admission to Telegram update shapes actually handled by owned,
/// tenant, and assistant bots.
/// </summary>
/// <remarks>
/// Channel publication is outbound-only; incoming channel posts, boost notifications, and membership bookkeeping have
/// no business dispatcher and must not generate durable inbox receipts or operator log churn (ADR-007).
/// </remarks>
public static class TelegramUpdateAdmission
{
    /// <summary>
    /// Gets a fresh Telegram SDK subscription array so one receiver cannot mutate another receiver's options.
    /// </summary>
    public static UpdateType[] AllowedUpdates => [UpdateType.Message, UpdateType.CallbackQuery];

    /// <summary>
    /// Checks whether an incoming Telegram update requires routing through the emergency control path or durable inbox.
    /// </summary>
    /// <param name="update">
    /// Nullable Telegram SDK update. Only top-level message and callback-query presence is inspected; no text,
    /// identifiers, or credentials are read.
    /// </param>
    /// <returns>
    /// <c>true</c> for message and callback-query updates; <c>false</c> for deliberately ignored shapes before any
    /// durable inbox write occurs.
    /// </returns>
    /// <remarks>
    /// Older Telegram long-polling batches can still deliver excluded update types immediately after a deployment.
    /// Filtering here prevents unsupported updates from consuming durable queue capacity.
    /// </remarks>
    /// <example>
    /// <code>
    /// if (!TelegramUpdateAdmission.RequiresHandling(update)) return;
    /// </code>
    /// </example>
    public static bool RequiresHandling(Update? update) =>
        update?.Message != null || update?.CallbackQuery != null;
}
