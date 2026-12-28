using System.Text;
using Adminbot.Application.Payments;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

/// <summary>Translates the published gateway routes into typed inputs; no HTTP field is proof of payment.</summary>
/// <param name="tetra">Required inquiry handler for canonical and historical Tetraminator order hints.</param>
/// <param name="unique">Required shared UniquePay return and provider trigger coordinator.</param>
/// <param name="atlas">Required byte-exact AtlasPay receipt coordinator.</param>
/// <param name="now">Required signed NOWPayments invoice coordinator.</param>
/// <param name="hoosh">Required signed HooshPay invoice coordinator.</param>
/// <remarks>Both storefronts use these routes. Only saved payment identities determine effect ownership.</remarks>
[ApiController]
[Route("nowpayments-ipn")]
public sealed class PaymentController(
    IPaymentCallback<TetraminatorTrigger> tetra,
    IPaymentCallback<UniquePayTrigger> unique,
    IPaymentCallback<AtlasPayEvidence> atlas,
    IPaymentCallback<NowPaymentsEvidence> now,
    IPaymentCallback<HooshPayEvidence> hoosh) : ControllerBase
{
    /// <summary>
    /// Receives Tetraminator's unsigned GET callback and settles only after an authoritative provider inquiry.
    /// </summary>
    /// <param name="orderId">Canonical <c>order_id</c> lookup hint embedded in the invoice-specific callback URL.</param>
    /// <param name="cancellationToken">Cancellation token for users.db, provider inquiry, and settlement.</param>
    /// <param name="legacyOrderId">Optional in-flight <c>orderId</c> lookup hint preserved for historical tenant wallet invoices.</param>
    /// <returns>
    /// HTTP 200 for verified or already-settled payments, 202 while the provider is not paid, 400 for missing/conflicting
    /// order hints, 404 for an unknown local order, 409 for identity/amount/purpose mismatch, or 503 for a transient provider failure.
    /// </returns>
    /// <remarks>
    /// The callback itself contains no trusted payment data. Global gateway disablement does not block this endpoint,
    /// because invoices created before disablement must remain settleable.
    /// </remarks>
    /// <example><code>GET /tetraminator-callback?order_id=local-reference</code></example>
    [HttpGet("/tetraminator-callback")]
    public async Task<IActionResult> ReceiveTetraminator(
        [FromQuery(Name = "order_id")] string? orderId,
        CancellationToken cancellationToken = default,
        [FromQuery(Name = "orderId")] string? legacyOrderId = null)
        => Reply(await tetra.HandleAsync(new(orderId, legacyOrderId), cancellationToken));

    /// <summary>
    /// Uses UniquePay's browser return as a safe inquiry trigger and never settles from query-string data.
    /// </summary>
    /// <param name="hashId">Merchant hash returned in the configured redirect URL.</param>
    /// <param name="cancellationToken">Cancellation token for local lookup, provider inquiry, and settlement.</param>
    /// <returns>
    /// HTTP 200 for paid/already-settled or pending invoices, 404 for an unknown hash, and 503 for a transient
    /// provider or local inquiry failure. Existing invoices remain processable even when global creation is disabled.
    /// </returns>
    /// <remarks>
    /// The bot-compatible provider route also sends a separate server callback. Both endpoints call the same
    /// reconciliation coordinator, which performs <c>/api/check-invoice</c> and applies all financial guards.
    /// </remarks>
    /// <example><code>GET /uniquepay-return?hashId=merchant-reference</code></example>
    [HttpGet("/uniquepay-return")]
    public async Task<IActionResult> ReceiveUniquePayReturn(
        [FromQuery(Name = "hashId")] string? hashId,
        CancellationToken cancellationToken)
        => Reply(await unique.HandleAsync(new(hashId, providerCallback: false), cancellationToken));

    /// <summary>
    /// Receives UniquePay's bot-gateway notification and treats it only as an authoritative-inquiry trigger.
    /// </summary>
    /// <param name="hashId">
    /// Merchant hash embedded in the invoice-specific configured callback URL. It locates a local payment but does not
    /// prove identity, paid state, amount, currency, fee, or fee payer.
    /// </param>
    /// <param name="cancellationToken">Cancellation token for users.db lookup, provider inquiry, and settlement.</param>
    /// <returns>
    /// HTTP 200 after a paid/already-settled or still-pending authoritative inquiry, 404 for an unknown merchant hash,
    /// and 503 when the official provider inquiry is temporarily unavailable.
    /// </returns>
    /// <remarks>
    /// Callback form/body fields are deliberately ignored because the documentation provides no signature contract.
    /// Duplicate or forged requests cannot credit a wallet or fulfill a tenant order: each request must pass a fresh
    /// <c>/api/check-invoice</c> response and the durable idempotent settlement boundary.
    /// </remarks>
    /// <example>
    /// UniquePay calls <c>POST /uniquepay-callback?hashId=merchant-hash</c>; the action ignores any claimed paid status
    /// in the body and checks the saved hash through the provider API.
    /// </example>
    [HttpPost("/uniquepay-callback")]
    public async Task<IActionResult> ReceiveUniquePayCallback(
        [FromQuery(Name = "hashId")] string? hashId,
        CancellationToken cancellationToken)
        => Reply(await unique.HandleAsync(new(hashId, providerCallback: true), cancellationToken));

    /// <summary>
    /// Receives AtlasPay's optional signed webhook and queues an authoritative provider inquiry.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for reading the request and locating the local payment row.</param>
    /// <returns>
    /// HTTP 200 after a valid notification is accepted, 401 for an invalid HMAC, 400 for malformed payloads, 404 when
    /// the provider order is unknown locally, 409 for immutable order-identity mismatches, or 503 when no webhook secret
    /// has been configured. Bodies over 16 KiB are rejected with 413.
    /// </returns>
    /// <remarks>
    /// The HMAC-SHA256 signature is verified over the exact request bytes before JSON is parsed. A rejected callback
    /// logs only whether the signature header was present, never its value or the payload, so an absent header can be
    /// distinguished from a mismatched secret/body without weakening verification. Even a valid signed body is only a
    /// low-latency hint: amount/status fields never directly credit a wallet or fulfill a tenant order. The existing
    /// reconciliation worker performs <c>GET /orders/{id}</c> and all established amount, manual-delivery, idempotency,
    /// tenant, wallet, and XUI guards. The action returns quickly within AtlasPay's five-second webhook timeout;
    /// periodic polling remains the fallback if the bounded hint queue is temporarily full.
    /// </remarks>
    /// <example><code>POST /atlaspay-webhook (X-Webhook-Signature over unmodified bytes)</code></example>
    [HttpPost("/atlaspay-webhook")]
    [RequestSizeLimit(16 * 1024)]
    public async Task<IActionResult> ReceiveAtlasPayWebhook(CancellationToken cancellationToken)
    {
        // Keep the application limit even when a reverse proxy or test server does not enforce RequestSizeLimit.
        var bytes = new byte[16 * 1024 + 1];
        var count = await Request.Body.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken);
        if (count == bytes.Length)
            return StatusCode(StatusCodes.Status413PayloadTooLarge);

        return Reply(await atlas.HandleAsync(new(bytes.AsMemory(0, count), Signature("X-Webhook-Signature")), cancellationToken));
    }

    /// <summary>
    /// Health-check endpoint for the NOWPayments IPN route.
    /// </summary>
    /// <returns>HTTP 200 with endpoint diagnostics.</returns>
    /// <remarks>Always a static liveness response, never an inquiry or financial health assertion.</remarks>
    /// <example><code>GET /nowpayments-ipn</code></example>
    [HttpGet]
    public IActionResult Probe()
    {
        return Ok(new
        {
            status = "online",
            endpoint = "nowpayments-ipn",
            expectedMethod = "POST",
            message = "NOWPayments IPN endpoint is online. Send POST callbacks to this URL."
        });
    }

    /// <summary>
    /// Receives, verifies, stores, and settles NOWPayments IPN callbacks.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for body reading, database work, and settlement.</param>
    /// <returns>
    /// HTTP 200 when the callback is accepted, 401 for invalid signatures, 400 for invalid JSON,
    /// or 404 when no local payment row can be matched.
    /// </returns>
    /// <remarks>Lookups own factory contexts and return detached data. Callback writes reload payment rows under invoice-specific gates; provider and Telegram calls remain outside write transactions.</remarks>
    /// <example><code>POST /nowpayments-ipn (x-nowpayments-sig)</code></example>
    [HttpPost]
    public async Task<IActionResult> Receive(CancellationToken cancellationToken)
        => Reply(await now.HandleAsync(new(await ReadInvoiceAsync(cancellationToken), Signature("x-nowpayments-sig")), cancellationToken));

    /// <summary>
    /// Health-check endpoint for the HooshPay IPN route.
    /// </summary>
    /// <returns>HTTP 200 with endpoint diagnostics.</returns>
    /// <remarks>Does not authenticate an invoice or mutate any payment.</remarks>
    /// <example><code>GET /hooshpay-ipn</code></example>
    [HttpGet("/hooshpay-ipn")]
    public IActionResult ProbeHooshPay()
    {
        return Ok(new
        {
            status = "online",
            endpoint = "hooshpay-ipn",
            expectedMethod = "POST",
            message = "HooshPay IPN endpoint is online. Send POST callbacks to this URL."
        });
    }

    /// <summary>
    /// Receives, verifies, stores, and settles HooshPay IPN callbacks.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for body reading, database work, and settlement.</param>
    /// <returns>
    /// HTTP 200 when the callback is accepted, 401 for invalid signatures, 400 for invalid JSON,
    /// or 404 when no local payment row can be matched.
    /// </returns>
    /// <remarks>Lookups own factory contexts and return detached data. Callback writes reload payment rows under invoice-specific gates; provider and Telegram calls remain outside write transactions.</remarks>
    /// <example><code>POST /hooshpay-ipn (X-HooshPay-Signature)</code></example>
    [HttpPost("/hooshpay-ipn")]
    public async Task<IActionResult> ReceiveHooshPay(CancellationToken cancellationToken)
        => Reply(await hoosh.HandleAsync(new(await ReadInvoiceAsync(cancellationToken), Signature("X-HooshPay-Signature")), cancellationToken));

    /// <summary>Reads a text IPN using the original UTF-8 and BOM rules without closing the server's stream.</summary>
    /// <param name="cancellationToken">HTTP request lifetime, cancelled on disconnect.</param>
    /// <returns>Untrusted body for verification only, possibly empty; never log this value.</returns>
    /// <remarks>AtlasPay instead requires the original bytes. This read performs no settlement.</remarks>
    /// <example><code>var payload = await ReadInvoiceAsync(cancellationToken);</code></example>
    private async Task<string> ReadInvoiceAsync(CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(Request.Body, Encoding.UTF8, leaveOpen: true);
        return await reader.ReadToEndAsync(cancellationToken);
    }

    /// <summary>Extracts only unambiguous single-valued signature headers.</summary>
    /// <param name="header">Fixed provider header name, never taken from query parameters.</param>
    /// <returns>Secret signature evidence or null on absent or repeated values. The handler verifies it.</returns>
    /// <remarks>Multiple values cannot override one another.</remarks>
    /// <example><code>var proof = Signature("X-Webhook-Signature");</code></example>
    private string? Signature(string header)
    {
        var values = Request.Headers[header];
        return values.Count == 1 ? values[0] : null;
    }

    /// <summary>Preserves the public HTTP contract without exposing exceptions or coupling use cases to MVC.</summary>
    /// <param name="reply">Provider verdict with a response payload safe for the current caller.</param>
    /// <returns>The matching HTTP result; unknown dispositions fail closed with 503.</returns>
    /// <remarks>Never re-dispatches financial work. A pending reply is not proof of settlement.</remarks>
    /// <example><code>return Reply(await unique.HandleAsync(new(hashId, true), cancellationToken));</code></example>
    private IActionResult Reply(CallbackReply reply) => reply.Disposition switch
    {
        CallbackDisposition.Received => Ok(reply.Body),
        CallbackDisposition.Pending => Accepted(reply.Body),
        CallbackDisposition.Invalid => BadRequest(reply.Body),
        CallbackDisposition.Unauthenticated => Unauthorized(reply.Body),
        CallbackDisposition.Unknown => NotFound(reply.Body),
        CallbackDisposition.Conflict => Conflict(reply.Body),
        _ => StatusCode(StatusCodes.Status503ServiceUnavailable, reply.Body)
    };
}
