using Adminbot.Application.Payments;
using Newtonsoft.Json;

/// <summary>Shares signature-first parsing for text IPNs without exposing arbitrary provider fields in diagnostics.</summary>
internal static class SignedInvoiceVerifier
{
    /// <summary>Authenticates the original text with the provider's verifier before binding a signed DTO.</summary>
    /// <typeparam name="T">Reference type of the expected HooshPay or NOWPayments payload.</typeparam>
    /// <param name="signal">Original request body and optional single signature header. Both are private.</param>
    /// <param name="key">Configured provider-specific key; a missing key must never authenticate an invoice.</param>
    /// <param name="provider">Constant gateway label for the existing public rejection message.</param>
    /// <param name="verify">Provider implementation that validates the original payload, signature and configured key.</param>
    /// <param name="payload">Authenticated DTO on success. A caller must still match the stored invoice, amount and status.</param>
    /// <returns>Null when the DTO may be verified against saved terms, otherwise the immediate rejection to return.</returns>
    /// <remarks>Does not query a provider or save any data. Never surface parse exceptions, payloads or secrets.</remarks>
    /// <example><code>var rejection = Verify&lt;HooshPayIpn&gt;(input, key, "HooshPay", HooshPaySignature.Verify, out var ipn);</code></example>
    internal static CallbackReply Verify<T>(SignedInvoiceText signal, string key, string provider,
        Func<string, string, string, bool> verify, out T payload) where T : class
    {
        payload = null;
        try
        {
            if (string.IsNullOrWhiteSpace(key) || !verify(signal.Body, signal.Signature, key))
                return new(CallbackDisposition.Unauthenticated, new { message = $"Invalid {provider} signature." });

            payload = JsonConvert.DeserializeObject<T>(signal.Body);
            return payload == null
                ? new(CallbackDisposition.Invalid, new { message = "Empty IPN payload." })
                : null;
        }
        catch (JsonException)
        {
            return new(CallbackDisposition.Invalid, new { message = "Invalid IPN payload." });
        }
    }
}
