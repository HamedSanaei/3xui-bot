using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace Adminbot.Telegram.Formatting;

/// <summary>
/// Immutable Telegram message payload produced by a presentation builder without performing any transport I/O.
/// </summary>
/// <param name="Text">
/// Ready-to-send Telegram text formatted according to <paramref name="ParseMode"/>. Dynamic fields must already be
/// HTML-escaped whenever <paramref name="ParseMode"/> is <see cref="ParseMode.Html"/>.
/// </param>
/// <param name="ReplyMarkup">Optional inline or reply keyboard attached to the message, or <c>null</c> for plain text.</param>
/// <param name="ParseMode">Telegram parse mode for <paramref name="Text"/>; defaults to <see cref="ParseMode.None"/>.</param>
/// <remarks>
/// Presenters return this record so unit and snapshot tests can inspect exact Persian wording, emoji, HTML tags, and
/// callback payloads without constructing a bot client, database, or update pipeline.
/// </remarks>
public sealed record TelegramMessageContent(
    string Text,
    ReplyMarkup? ReplyMarkup = null,
    ParseMode ParseMode = ParseMode.None);
