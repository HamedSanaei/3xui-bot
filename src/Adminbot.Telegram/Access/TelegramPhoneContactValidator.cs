using Adminbot.Domain.Access;
using Adminbot.Telegram.Formatting;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace Adminbot.Telegram.Access;

/// <summary>
/// Outcome of validating a Telegram shared contact for automatic Iranian mobile verification.
/// </summary>
public enum PhoneContactValidationStatus
{
    /// <summary>Contact belongs to the message sender and normalized to a valid <c>+989xxxxxxxxx</c> mobile number.</summary>
    Valid = 0,

    /// <summary>Contact was forwarded or owned by a different Telegram account than the sender.</summary>
    OwnerMismatch = 1,

    /// <summary>Contact belongs to the sender but is not an Iranian mobile number.</summary>
    NonIranianNumber = 2
}

/// <summary>
/// Pure result of evaluating a Telegram contact message, carrying either the canonical mobile number or the exact
/// Persian rejection message to render through the receiving bot.
/// </summary>
/// <param name="Status">Validation outcome.</param>
/// <param name="NormalizedPhoneNumber">
/// Canonical <c>+989xxxxxxxxx</c> mobile number when <see cref="Status"/> is <see cref="PhoneContactValidationStatus.Valid"/>;
/// otherwise <c>null</c>. Never log this value.
/// </param>
/// <param name="RejectionMessage">
/// Customer-facing Persian rejection message and reply markup when validation failed; <c>null</c> on success.
/// </param>
public sealed record PhoneContactValidationResult(
    PhoneContactValidationStatus Status,
    string? NormalizedPhoneNumber,
    TelegramMessageContent? RejectionMessage);

/// <summary>
/// Validates sender ownership and Iranian mobile formatting for Telegram contact messages shared by owned and tenant
/// bots without performing network or database I/O.
/// </summary>
public static class TelegramPhoneContactValidator
{
    /// <summary>
    /// Validates a Telegram contact message and builds the exact rejection feedback when verification fails.
    /// </summary>
    /// <param name="message">Incoming Telegram message containing the shared <see cref="Message.Contact"/>.</param>
    /// <param name="supportHtml">
    /// Optional HTML-escaped support link configured for the receiving bot. Used when rejecting non-Iranian numbers.
    /// </param>
    /// <param name="mainKeyboard">
    /// Receiving bot's reply keyboard to restore after rejecting a non-Iranian number.
    /// </param>
    /// <returns>
    /// A <see cref="PhoneContactValidationResult"/> containing either the normalized <c>+989xxxxxxxxx</c> phone number
    /// or the exact Persian rejection prompt and markup.
    /// </returns>
    /// <remarks>
    /// Preserves exact sender-ownership enforcement (<c>message.From.Id == message.Contact.UserId</c>) and exact
    /// Persian UI strings shared by owned and tenant automatic phone verification. Does not persist profiles or change
    /// trial cooldowns.
    /// </remarks>
    /// <example>
    /// <code>
    /// var result = TelegramPhoneContactValidator.Validate(message, supportHtml, mainKeyboard);
    /// </code>
    /// </example>
    public static PhoneContactValidationResult Validate(
        Message? message,
        string? supportHtml,
        ReplyMarkup? mainKeyboard)
    {
        if (message?.From?.Id == null ||
            message.Contact?.UserId == null ||
            message.From.Id != message.Contact.UserId)
        {
            var retryKeyboard = new ReplyKeyboardMarkup(new[]
            {
                new[] { KeyboardButton.WithRequestContact("ارسال شماره تلفن") },
                new KeyboardButton[] { "لغو" }
            })
            {
                ResizeKeyboard = true,
                OneTimeKeyboard = true
            };

            return new PhoneContactValidationResult(
                PhoneContactValidationStatus.OwnerMismatch,
                null,
                new TelegramMessageContent(
                    "شماره ارسالی باید متعلق به همین حساب تلگرام باشد. لطفاً دوباره از دکمه «ارسال شماره تلفن» استفاده کنید.",
                    retryKeyboard,
                    ParseMode.None));
        }

        if (IranianPhoneNumber.TryNormalize(message.Contact.PhoneNumber, out var normalizedPhone))
        {
            return new PhoneContactValidationResult(
                PhoneContactValidationStatus.Valid,
                normalizedPhone,
                null);
        }

        var supportText = string.IsNullOrWhiteSpace(supportHtml)
            ? "پشتیبانی این ربات هنوز تنظیم نشده است."
            : $"برای بررسی دستی به پشتیبانی همین ربات پیام بدهید: {supportHtml}";

        return new PhoneContactValidationResult(
            PhoneContactValidationStatus.NonIranianNumber,
            null,
            new TelegramMessageContent(
                "شماره‌های غیرایرانی به‌صورت خودکار تأیید نمی‌شوند. فقط شماره موبایل ایران قابل تأیید خودکار است.\n\n" + supportText,
                mainKeyboard,
                ParseMode.Html));
    }
}
