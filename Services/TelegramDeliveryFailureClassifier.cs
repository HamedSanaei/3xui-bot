using Adminbot.Telegram.Routing;
using Telegram.Bot.Exceptions;

/// <summary>
/// Compatibility adapter classifying Telegram API failures through <see cref="TelegramDeliveryErrorClassifier"/>.
/// </summary>
public static class TelegramDeliveryFailureClassifier
{
    /// <summary>
    /// Classifies a Telegram <see cref="ApiRequestException"/> into a closed diagnostic reason code.
    /// </summary>
    /// <param name="ex">Nullable Telegram API exception.</param>
    /// <returns>Closed payload-free reason code safe for logs and failure telemetry.</returns>
    public static string Classify(ApiRequestException ex) =>
        TelegramDeliveryErrorClassifier.ClassifyApiFailure(ex);
}
