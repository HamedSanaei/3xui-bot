namespace Adminbot.Application.Payments;

/// <summary>Application result mapped to the existing HTTP contract by the web adapter.</summary>
/// <remarks>Receipt or queue admission does not assert that fulfillment or a balance change completed.</remarks>
public enum CallbackDisposition
{
    /// <summary>The provider notification was handled, including already-settled payments.</summary>
    Received,
    /// <summary>An unsigned trigger was accepted, but inquiry did not yet prove payment.</summary>
    Pending,
    /// <summary>Required trigger fields or signed document structure are invalid.</summary>
    Invalid,
    /// <summary>Authentication failed. No business effect is authorized.</summary>
    Unauthenticated,
    /// <summary>The provider evidence does not match an existing local invoice.</summary>
    Unknown,
    /// <summary>Identity, amount, currency, purpose or order linkage conflicts with the saved intent.</summary>
    Conflict,
    /// <summary>Verification is temporarily unavailable. Never infer a successful settlement.</summary>
    Unavailable
}

/// <summary>One non-null application result with a provider-compatible reply, not an ORM entity or HTTP response.</summary>
/// <param name="Disposition">Closed outcome used to select the original response code.</param>
/// <param name="Body">Required public reply fields only; may include the original order reference. Never log this object.</param>
/// <remarks>Do not return secrets, raw webhook payloads or exceptions. A reply never triggers further work.</remarks>
public sealed record CallbackReply(CallbackDisposition Disposition, object Body)
{
    /// <summary>Prevents incidental interpolation of provider-specific response fields.</summary>
    /// <returns>The closed outcome only, without order identifiers or invoice metadata.</returns>
    /// <remarks>Diagnostic formatting is intentionally independent of the response payload.</remarks>
    /// <example><code>var outcomeOnly = reply.ToString();</code></example>
    public override string ToString() => Disposition.ToString();
}

/// <summary>One effect owner per provider. Treat every request as untrusted until verified against a stored intent.</summary>
/// <typeparam name="T">The gateway-specific signal type, never a mutable database row.</typeparam>
public interface IPaymentCallback<in T>
{
    /// <summary>Authenticates a signal, records evidence, and delegates eligible work to its existing effect owner.</summary>
    /// <param name="signal">Required request-scoped input. Never log headers, invoice references or bodies.</param>
    /// <param name="cancellationToken">Request cancellation. Cancellation cannot prove an external effect did not occur.</param>
    /// <returns>Non-null public response contract. Success can mean durable receipt rather than product delivery.</returns>
    /// <remarks>A trigger cannot choose its payer, store or amount. Duplicate calls reuse durable receipt keys.
    /// Neither HTTP retries nor notification errors may issue a second credit or create a new order.</remarks>
    /// <exception cref="OperationCanceledException">Cancellation interrupted processing before the result was ready.</exception>
    /// <example><code>var reply = await handler.HandleAsync(evidence, token);</code></example>
    Task<CallbackReply> HandleAsync(T signal, CancellationToken cancellationToken);
}

/// <summary>Unsigned local order reference for a Tetraminator inquiry; both accepted query spellings must agree.</summary>
/// <param name="orderId">Optional current query value, never proof of payment.</param>
/// <param name="legacyOrderId">Optional legacy query value; at least one spelling must resolve to a nonempty id.</param>
public sealed class TetraminatorTrigger(string? orderId, string? legacyOrderId)
{
    /// <summary>Current order_id as supplied by the web adapter, not safe for logs.</summary>
    public string? OrderId { get; } = orderId;
    /// <summary>Historical orderId as supplied by the web adapter, not safe for logs.</summary>
    public string? LegacyOrderId { get; } = legacyOrderId;
}

/// <summary>Unsigned return or provider callback; both paths require read-only inquiry of the original payment.</summary>
/// <param name="hashId">Optional untrusted UniquePay invoice lookup key. Reject blank input before lookup.</param>
/// <param name="providerCallback">True only for the provider POST route, false for the browser return.</param>
public sealed class UniquePayTrigger(string? hashId, bool providerCallback)
{
    /// <summary>Stored merchant hash lookup input; never a payment decision or public diagnostic.</summary>
    public string? HashId { get; } = hashId;
    /// <summary>Source chosen by the adapter, never from parameters supplied by the payer.</summary>
    public bool ProviderCallback { get; } = providerCallback;
}

/// <summary>Exact AtlasPay document bytes and the one supplied signature. Do not deserialize before verification.</summary>
/// <param name="bytes">Non-null request bytes, at most 16 KiB, owned by the request and never logged.</param>
/// <param name="signature">Untrusted header text; missing or repeated signatures are rejected.</param>
public sealed class AtlasPayEvidence(ReadOnlyMemory<byte> bytes, string? signature)
{
    /// <summary>Request bytes preserved without JSON normalization or character conversion.</summary>
    public ReadOnlyMemory<byte> Bytes { get; } = bytes;
    /// <summary>Single signature or null. Never persist this header.</summary>
    public string? Signature { get; } = signature;
}

/// <summary>Signed text callback using the gateway's existing canonical JSON verifier.</summary>
/// <param name="body">Unmodified text from the request reader; may be empty, never logged.</param>
/// <param name="signature">Untrusted single header value or null. Do not record or log.</param>
public abstract class SignedInvoiceText(string body, string? signature)
{
    /// <summary>Raw callback text restricted to verification and existing durable evidence storage.</summary>
    public string Body { get; } = body;
    /// <summary>Optional verification input, never accepted as payment proof by itself.</summary>
    public string? Signature { get; } = signature;
}

/// <summary>HooshPay rial payment notification, distinct from crypto evidence.</summary>
/// <param name="body">Original untrusted document, not safe for diagnostics.</param>
/// <param name="signature">Optional HooshPay signature header for the stored merchant.</param>
public sealed class HooshPayEvidence(string body, string? signature) : SignedInvoiceText(body, signature);

/// <summary>NOWPayments crypto payment evidence. Never infer a wallet charge from missing purpose.</summary>
/// <param name="body">Original untrusted document, not safe for diagnostics.</param>
/// <param name="signature">Optional NOWPayments signature header for the stored merchant.</param>
public sealed class NowPaymentsEvidence(string body, string? signature) : SignedInvoiceText(body, signature);
