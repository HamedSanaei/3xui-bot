using Adminbot.Domain;
using Adminbot.Telegram.Payments;
using Telegram.Bot.Types.ReplyMarkups;

/// <summary>Root-host adapter delegating AtlasPay customer payment instructions to <see cref="AtlasPayPresentation"/> without persisting card details.</summary>
public static class AtlasPayCustomerPaymentUi
{
    /// <summary>Ephemeral direct-payment values returned only by AtlasPay order creation.</summary>
    /// <param name="CardNumber">Exact 16-digit destination card number.</param>
    /// <param name="CardHolderName">Optional card holder display name.</param>
    /// <param name="BankName">Optional destination bank name.</param>
    /// <param name="TotalAmountToman">Exact provider payable total in whole Iranian toman.</param>
    /// <param name="PaymentDeadlineAt">Provider payment deadline timestamp.</param>
    /// <param name="TrackingCode">Optional provider tracking code.</param>
    public sealed record DirectPayment(
        string CardNumber,
        string CardHolderName,
        string BankName,
        long TotalAmountToman,
        DateTimeOffset PaymentDeadlineAt,
        string TrackingCode);

    /// <summary>Extracts direct card details only when AtlasPay supplied a full 16-digit card number.</summary>
    /// <param name="response">Provider create-order response; <c>null</c> or incomplete card numbers return <c>null</c>.</param>
    /// <returns>Ephemeral direct-card model, or <c>null</c> when link-only fallback should be displayed.</returns>
    public static DirectPayment TryCreateDirectPayment(AtlasPayCreateOrderResponse response)
    {
        if (response == null || string.IsNullOrWhiteSpace(response.CardNumber))
            return null;

        var digits = new string(response.CardNumber.Where(char.IsDigit).ToArray());
        if (digits.Length != 16)
            return null;

        return new DirectPayment(
            digits,
            response.CardHolderName?.Trim(),
            response.BankName?.Trim(),
            response.TotalAmountToman,
            response.PaymentDeadlineAt,
            response.TrackingCode?.Trim());
    }

    /// <summary>Builds the direct card-to-card message using the exact provider total, never the requested base amount.</summary>
    /// <param name="payment">Ephemeral direct-card details from <see cref="TryCreateDirectPayment"/>.</param>
    /// <returns>HTML-formatted Persian instructions ready for <c>ParseMode.Html</c>.</returns>
    public static string BuildDirectPaymentText(DirectPayment payment)
    {
        ArgumentNullException.ThrowIfNull(payment);
        return AtlasPayPresentation.BuildDirectPaymentText(new AtlasPayPresentation.DirectPaymentView(
            payment.CardNumber,
            payment.CardHolderName,
            payment.BankName,
            payment.TotalAmountToman,
            payment.PaymentDeadlineAt,
            payment.TrackingCode));
    }

    /// <summary>Builds the complete link-only fallback message when direct card display is not enabled for the merchant.</summary>
    /// <param name="totalAmountToman">Exact provider payable total in Iranian toman.</param>
    /// <param name="paymentDeadlineAtUtc">Optional UTC payment deadline.</param>
    /// <param name="trackingCode">Optional provider tracking code.</param>
    /// <returns>HTML-formatted fallback guidance ready for <c>ParseMode.Html</c>.</returns>
    public static string BuildLinkFallbackText(long totalAmountToman, DateTime? paymentDeadlineAtUtc, string trackingCode) =>
        AtlasPayPresentation.BuildLinkFallbackText(totalAmountToman, paymentDeadlineAtUtc, trackingCode);

    /// <summary>Builds the exact provider-total warning for link-only fallback flows.</summary>
    /// <param name="totalAmountToman">Exact provider payable total in Iranian toman.</param>
    /// <returns>HTML warning block showing exact toman and rial figures.</returns>
    public static string BuildExactAmountWarning(long totalAmountToman) =>
        AtlasPayPresentation.BuildExactAmountWarning(totalAmountToman);

    /// <summary>Builds AtlasPay controls; direct-card mode demotes the mini-app link to receipt/recovery fallback.</summary>
    /// <param name="customerStartLink">Optional provider payment/receipt URL.</param>
    /// <param name="checkCallback">Optional payment-status inquiry callback.</param>
    /// <param name="directCard"><c>true</c> for direct-card mode; <c>false</c> for link-payment mode.</param>
    /// <returns>Inline keyboard preserving existing labels and callback routing.</returns>
    public static InlineKeyboardMarkup BuildKeyboard(string customerStartLink, string checkCallback, bool directCard) =>
        AtlasPayPresentation.BuildKeyboard(customerStartLink, checkCallback, directCard);

    /// <summary>Formats an AtlasPay UTC deadline as a Solar Hijri date in Tehran local time.</summary>
    /// <param name="deadline">Provider payment deadline timestamp.</param>
    /// <returns>Formatted <c>yyyy/MM/dd - HH:mm (ساعت تهران)</c> deadline string.</returns>
    public static string FormatTehranShamsiDeadline(DateTimeOffset deadline) =>
        AtlasPayPresentation.FormatTehranShamsiDeadline(deadline);
}
