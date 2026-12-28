using Adminbot.Domain.Access;

/// <summary>
/// Normalizes Iranian mobile numbers submitted through Telegram contacts without accepting foreign numbers.
/// </summary>
/// <remarks>
/// Compatibility wrapper delegating to <see cref="IranianPhoneNumber"/>. The separate super-admin manual verification
/// flow intentionally accepts international and virtual numbers and must not call this helper.
/// </remarks>
public static class IranianPhoneNumberNormalizer
{
    /// <summary>
    /// Tries to normalize an Iranian mobile number to the canonical <c>+989xxxxxxxxx</c> representation.
    /// </summary>
    /// <param name="phoneNumber">
    /// Raw phone number received from a Telegram <c>Contact</c>. Persian and Arabic digits plus common visual
    /// separators are accepted. The value must represent an Iranian mobile prefix beginning with <c>09</c>.
    /// </param>
    /// <param name="normalizedPhoneNumber">
    /// Canonical <c>+989xxxxxxxxx</c> value when validation succeeds; otherwise an empty string.
    /// </param>
    /// <returns>
    /// <c>true</c> only for valid Iranian mobile forms such as <c>09...</c>, <c>98...</c>, <c>+98...</c>, or
    /// <c>0098...</c>; otherwise <c>false</c>.
    /// </returns>
    /// <remarks>
    /// Delegates normalization to <see cref="IranianPhoneNumber.TryNormalize"/>. Callers must separately verify that
    /// Telegram's contact <c>UserId</c> equals the sender's Telegram user id before persisting the result.
    /// </remarks>
    /// <example>
    /// <code>
    /// if (IranianPhoneNumberNormalizer.TryNormalize("0098 912 345 6789", out var phone))
    /// {
    ///     // phone == "+989123456789"
    /// }
    /// </code>
    /// </example>
    public static bool TryNormalize(string phoneNumber, out string normalizedPhoneNumber) =>
        IranianPhoneNumber.TryNormalize(phoneNumber, out normalizedPhoneNumber);
}
