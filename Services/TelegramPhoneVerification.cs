using Adminbot.Telegram.Access;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

/// <summary>Applies the same sender-owned Iranian mobile verification to owned and tenant bots.</summary>
internal static class TelegramPhoneVerification
{
    /// <summary>Validates a contact and sends rejection feedback through the receiving bot.</summary>
    /// <param name="botClient">Client of the bot receiving the contact.</param>
    /// <param name="message">Required Telegram contact message; contact user id must equal its sender id.</param>
    /// <param name="supportHtml">Optional HTML-escaped support link from this bot's configuration.</param>
    /// <param name="mainKeyboard">This bot's menu to restore after an invalid mobile number.</param>
    /// <param name="cancellationToken">Cancellation for Telegram feedback.</param>
    /// <returns>Canonical Iranian mobile number, or null after rejection; never log the returned phone.</returns>
    /// <remarks>Delegates validation and rejection message construction to <see cref="TelegramPhoneContactValidator"/>. Does not persist profiles or change trial quotas. Callers save a valid number to the shared profile.</remarks>
    /// <example><code>var phone = await TelegramPhoneVerification.ValidateAsync(client, message, support, menu, token);</code></example>
    internal static async Task<string> ValidateAsync(ITelegramBotClient botClient, Message message,
        string supportHtml, ReplyMarkup mainKeyboard, CancellationToken cancellationToken)
    {
        var result = TelegramPhoneContactValidator.Validate(message, supportHtml, mainKeyboard);
        if (result.Status == PhoneContactValidationStatus.Valid)
            return result.NormalizedPhoneNumber;

        var rejection = result.RejectionMessage!;
        if (rejection.ParseMode == ParseMode.None)
        {
            await botClient.SendMessage(
                message.Chat.Id,
                rejection.Text,
                replyMarkup: rejection.ReplyMarkup,
                cancellationToken: cancellationToken);
        }
        else
        {
            await botClient.SendMessage(
                message.Chat.Id,
                rejection.Text,
                parseMode: rejection.ParseMode,
                replyMarkup: rejection.ReplyMarkup,
                cancellationToken: cancellationToken);
        }

        return null;
    }
}
