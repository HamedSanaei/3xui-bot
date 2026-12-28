using Telegram.Bot.Exceptions;

namespace Adminbot.Telegram.Routing;

/// <summary>
/// Classifies Telegram Bot API failures into closed, payload-free diagnostic reason codes and safe UI predicates.
/// </summary>
/// <remarks>
/// Raw Telegram exception descriptions are inspected locally and never returned verbatim so operator logs and durable
/// inbox rows remain free of arbitrary API payloads or user data.
/// </remarks>
public static class TelegramDeliveryErrorClassifier
{
    /// <summary>
    /// Classifies a Telegram <see cref="ApiRequestException"/> into a closed diagnostic reason code.
    /// </summary>
    /// <param name="exception">Nullable Telegram API exception.</param>
    /// <returns>
    /// A stable snake_case reason code such as <c>telegram_api_429</c>, <c>telegram_api_5xx</c>,
    /// <c>telegram_bot_blocked_by_user</c>, <c>telegram_user_deactivated</c>, <c>telegram_chat_not_found</c>,
    /// <c>telegram_forbidden</c>, <c>telegram_api_400_other</c>, or <c>telegram_api_{code}</c>.
    /// </returns>
    /// <example>
    /// <code>
    /// var reason = TelegramDeliveryErrorClassifier.ClassifyApiFailure(apiException);
    /// </code>
    /// </example>
    public static string ClassifyApiFailure(ApiRequestException? exception)
    {
        if (exception == null)
            return "telegram_api_unknown";

        var message = exception.Message ?? string.Empty;
        if (exception.ErrorCode == 429)
            return "telegram_api_429";
        if (exception.ErrorCode >= 500)
            return "telegram_api_5xx";

        if (message.Contains("bot was blocked by the user", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("bot blocked by user", StringComparison.OrdinalIgnoreCase))
            return "telegram_bot_blocked_by_user";

        if (message.Contains("user is deactivated", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("user deactivated", StringComparison.OrdinalIgnoreCase))
            return "telegram_user_deactivated";

        if (exception.ErrorCode == 400 &&
            message.Contains("chat not found", StringComparison.OrdinalIgnoreCase))
            return "telegram_chat_not_found";

        if (exception.ErrorCode == 403)
            return "telegram_forbidden";

        if (exception.ErrorCode == 400)
            return "telegram_api_400_other";

        return $"telegram_api_{Math.Clamp(exception.ErrorCode, 0, 999)}";
    }

    /// <summary>
    /// Classifies an uncaught handler Telegram API exception for scheduler failure diagnostics.
    /// </summary>
    /// <param name="exception">Required Telegram API exception.</param>
    /// <returns>
    /// <c>telegram_message_not_modified</c> for 400 no-op edit responses; otherwise the closed output of
    /// <see cref="ClassifyApiFailure"/>.
    /// </returns>
    /// <remarks>
    /// Diagnostic-only: an uncaught exception still maps to <c>execution_failed</c> in the scheduler; semantic no-op
    /// suppression belongs to edit callers.
    /// </remarks>
    /// <example>
    /// <code>
    /// var reason = TelegramDeliveryErrorClassifier.ClassifySchedulerApiFailure(ex);
    /// </code>
    /// </example>
    public static string ClassifySchedulerApiFailure(ApiRequestException? exception)
    {
        if (exception != null && IsMessageNotModified(exception.ErrorCode, exception.Message))
            return "telegram_message_not_modified";

        return ClassifyApiFailure(exception);
    }

    /// <summary>
    /// Checks whether a Telegram 400 error indicates an edit whose rendered content was already identical.
    /// </summary>
    /// <param name="errorCode">Numeric Telegram Bot API error code; only <c>400</c> matches.</param>
    /// <param name="message">Nullable Telegram API error description.</param>
    /// <returns><c>true</c> only for HTTP 400 with Telegram's <c>message is not modified</c> reason.</returns>
    /// <example>
    /// <code>
    /// if (TelegramDeliveryErrorClassifier.IsMessageNotModified(ex.ErrorCode, ex.Message)) return;
    /// </code>
    /// </example>
    public static bool IsMessageNotModified(int errorCode, string? message) =>
        errorCode == 400 &&
        message?.Contains("message is not modified", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// Checks whether a Telegram 400 error indicates the target message no longer exists to edit.
    /// </summary>
    /// <param name="errorCode">Numeric Telegram Bot API error code; only <c>400</c> matches.</param>
    /// <param name="message">Nullable Telegram API error description.</param>
    /// <returns><c>true</c> only for HTTP 400 with Telegram's <c>message to edit not found</c> reason.</returns>
    public static bool IsEditTargetMissing(int errorCode, string? message) =>
        errorCode == 400 &&
        message?.Contains("message to edit not found", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// Checks whether a Telegram 400 callback-answer failure merely means the callback query expired or became invalid.
    /// </summary>
    /// <param name="exception">Nullable Telegram API exception returned by <c>answerCallbackQuery</c>.</param>
    /// <returns>
    /// <c>true</c> for stale or expired callback query 400 responses that can be ignored by best-effort ACK logic;
    /// otherwise <c>false</c>.
    /// </returns>
    /// <example>
    /// <code>
    /// if (TelegramDeliveryErrorClassifier.IsHarmlessStaleCallback(ex)) return false;
    /// </code>
    /// </example>
    public static bool IsHarmlessStaleCallback(ApiRequestException? exception)
    {
        if (exception?.ErrorCode != 400)
            return false;

        var message = exception.Message ?? string.Empty;
        return message.Contains("query is too old", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("query ID is invalid", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("response timeout expired", StringComparison.OrdinalIgnoreCase);
    }
}
