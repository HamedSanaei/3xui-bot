using AppRouting = Adminbot.Application.Routing;

/// <summary>
/// Identifies the high-priority Telegram commands that abandon a bot-scoped conversation and return to a home menu.
/// </summary>
internal enum TelegramNavigationCommandKind
{
    /// <summary>
    /// Telegram's standard start command. It may carry a deep-link payload such as a payment return or referral code.
    /// </summary>
    Start,

    /// <summary>
    /// Owned-bot-only alias that performs the same plain home reset as <c>/start</c> and never accepts a payload.
    /// </summary>
    Refresh
}

/// <summary>
/// Represents one validated navigation command addressed to the currently active Telegram bot.
/// </summary>
internal readonly struct TelegramNavigationCommand
{
    private readonly AppRouting.TelegramNavigationCommand _inner;

    /// <summary>
    /// Creates a parsed navigation command.
    /// </summary>
    /// <param name="kind">The validated <c>start</c> or <c>refresh</c> command kind.</param>
    /// <param name="payload">
    /// Optional Telegram deep-link payload without the command token. This value is empty for plain start and every
    /// valid refresh command.
    /// </param>
    public TelegramNavigationCommand(TelegramNavigationCommandKind kind, string payload)
    {
        var appKind = kind == TelegramNavigationCommandKind.Refresh
            ? AppRouting.TelegramNavigationCommandKind.Refresh
            : AppRouting.TelegramNavigationCommandKind.Start;
        _inner = new AppRouting.TelegramNavigationCommand(appKind, payload);
    }

    /// <summary>Wraps a parsed application command for existing Telegram handlers.</summary>
    /// <param name="inner">Command kind and payload already parsed by the application router; do not log the payload.</param>
    /// <remarks>Does not parse untrusted text again or change conversation state.</remarks>
    /// <example><code>var command = new TelegramNavigationCommand(parsed);</code></example>
    internal TelegramNavigationCommand(AppRouting.TelegramNavigationCommand inner)
    {
        _inner = inner;
    }

    /// <summary>
    /// Gets the parsed start or refresh command kind.
    /// </summary>
    public TelegramNavigationCommandKind Kind =>
        _inner.Kind == AppRouting.TelegramNavigationCommandKind.Refresh
            ? TelegramNavigationCommandKind.Refresh
            : TelegramNavigationCommandKind.Start;

    /// <summary>
    /// Gets the optional start payload after whitespace or the legacy equals separator; never <c>null</c>.
    /// </summary>
    public string Payload => _inner.Payload;

    /// <summary>
    /// Checks whether the start payload begins with one complete routing token.
    /// </summary>
    /// <param name="token">
    /// Non-empty routing token such as <c>payment_success</c>. Matching is case-insensitive and requires either the
    /// complete payload or a Unicode whitespace boundary after the token.
    /// </param>
    /// <returns>
    /// <c>true</c> when <see cref="Payload"/> begins with the complete token; otherwise <c>false</c>. Refresh commands
    /// always return <c>false</c> because their payload is empty.
    /// </returns>
    /// <remarks>
    /// Delegates to <see cref="AppRouting.TelegramNavigationCommand.HasPayloadToken"/>.
    /// </remarks>
    /// <example><code>command.HasPayloadToken("payment_success");</code></example>
    public bool HasPayloadToken(string token) => _inner.HasPayloadToken(token);
}

/// <summary>
/// Parses bot-addressed <c>/start</c> and <c>/refresh</c> messages without accepting commands meant for another bot.
/// </summary>
internal static class TelegramNavigationCommandParser
{
    /// <summary>
    /// Parses a Telegram navigation command and validates an optional <c>@BotUsername</c> mention.
    /// </summary>
    /// <param name="text">
    /// Raw Telegram message text. Leading and trailing whitespace is allowed; null, empty, and non-command text are
    /// rejected.
    /// </param>
    /// <param name="currentBotUsername">
    /// Username of the bot handling the update, with or without a leading <c>@</c>. A mentioned command is accepted
    /// only when this value is non-empty and matches case-insensitively.
    /// </param>
    /// <param name="allowRefresh">
    /// <c>true</c> for owned bots that expose <c>/refresh</c>; <c>false</c> for tenant and other bot types.
    /// </param>
    /// <param name="command">
    /// Validated command kind and normalized payload when parsing succeeds; otherwise the default value.
    /// </param>
    /// <returns>
    /// <c>true</c> only when the complete command token is <c>/start</c> or an allowed payload-free
    /// <c>/refresh</c>, and any bot mention targets the current bot; otherwise <c>false</c>.
    /// </returns>
    /// <remarks>
    /// Delegates parsing to <see cref="AppRouting.TelegramNavigationCommandParser.TryParse"/> with zero side effects.
    /// </remarks>
    /// <example>
    /// <code>
    /// TelegramNavigationCommandParser.TryParse(" /start@ShopBot ref_ab12 ", "ShopBot", true, out var command);
    /// </code>
    /// </example>
    public static bool TryParse(
        string text,
        string currentBotUsername,
        bool allowRefresh,
        out TelegramNavigationCommand command)
    {
        if (!AppRouting.TelegramNavigationCommandParser.TryParse(
                text,
                currentBotUsername,
                allowRefresh,
                out var parsed))
        {
            command = default;
            return false;
        }

        command = new TelegramNavigationCommand(parsed);
        return true;
    }
}
