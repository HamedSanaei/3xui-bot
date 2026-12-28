using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Adminbot.Application.Payments;
using Adminbot.Domain;
using Adminbot.Domain.Payments;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Adminbot.Infrastructure.Payments
{
    /// <summary>Immutable runtime settings required by the AtlasPay HTTP adapter.</summary>
    /// <param name="ApiKey">Provider API key sent in <c>X-API-Key</c>; never logged or persisted.</param>
    /// <param name="BaseUrl">Required absolute HTTPS provider API root URL.</param>
    /// <param name="WebhookUrl">Optional absolute HTTPS callback override ending in <c>/atlaspay-webhook</c>.</param>
    /// <param name="WebhookSecret">Merchant HMAC-SHA256 signing secret required whenever <paramref name="WebhookUrl"/> is set.</param>
    /// <param name="RequestTimeoutSeconds">Per-attempt HTTP timeout in seconds, clamped to 1..120.</param>
    /// <param name="InquiryRetryCount">Additional transient retry attempts allowed for read-only <c>GET /orders/{id}</c> only.</param>
    public sealed record AtlasPayGatewayOptions(
        string? ApiKey,
        string? BaseUrl,
        string? WebhookUrl,
        string? WebhookSecret,
        int RequestTimeoutSeconds = 30,
        int InquiryRetryCount = 2);

    /// <summary>Executes AtlasPay order creation, read-only status inquiry, and verification over HTTPS.</summary>
    /// <remarks>
    /// Order creation (<c>POST /orders</c>) and verification (<c>POST /orders/{id}/verify</c>) are never retried.
    /// Only read-only <c>GET /orders/{id}</c> retries documented temporary HTTP/transport failures (408/429/5xx).
    /// Credentials and raw webhook secrets never appear in exceptions or logs.
    /// </remarks>
    public sealed class AtlasPayGatewayClient
    {
        private readonly AtlasPayGatewayOptions _options;
        private readonly HttpClient _httpClient;
        private readonly Uri _baseUri;
        private readonly Func<IDisposable?>? _measureOperation;

        /// <summary>Creates an AtlasPay adapter using immutable validated options and optional transport injection.</summary>
        /// <param name="options">AtlasPay base URL, credentials, webhook settings, timeout, and inquiry retry settings.</param>
        /// <param name="httpClient">Optional injected HTTP client; defaults to a non-redirecting client.</param>
        /// <param name="measureOperation">Optional host telemetry scope factory for logical provider awaits.</param>
        /// <exception cref="InvalidOperationException">Thrown when <see cref="AtlasPayGatewayOptions.BaseUrl"/> is not absolute HTTPS.</exception>
        public AtlasPayGatewayClient(
            AtlasPayGatewayOptions options,
            HttpClient? httpClient = null,
            Func<IDisposable?>? measureOperation = null)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _httpClient = httpClient ?? PaymentGatewayHttp.CreateNonRedirectingClient();
            _measureOperation = measureOperation;
            _baseUri = ValidateBaseUrl(_options.BaseUrl);
        }

        /// <summary>Validates the configured AtlasPay API root before sending requests.</summary>
        /// <param name="value">Required absolute HTTPS provider API root from application configuration.</param>
        /// <returns>The normalized provider URI ready to resolve relative order endpoints.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the configured URL is not absolute HTTPS with a host.</exception>
        public static Uri ValidateBaseUrl(string? value)
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(uri.Host))
            {
                throw new InvalidOperationException("AtlasPay base URL must be an absolute HTTPS URL.");
            }
            return new Uri(uri.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
        }

        /// <summary>Validates the public endpoint used as AtlasPay's per-order callback override.</summary>
        /// <param name="value">Required externally reachable HTTPS callback URL without credentials, query, or fragment.</param>
        /// <returns>Validated URI pointing exactly to <c>/atlaspay-webhook</c>.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the callback URL is unsafe or has an unexpected path.</exception>
        public static Uri ValidateWebhookUrl(string? value)
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(uri.Host) ||
                !string.IsNullOrEmpty(uri.UserInfo) ||
                !string.IsNullOrEmpty(uri.Query) ||
                !string.IsNullOrEmpty(uri.Fragment) ||
                !string.Equals(uri.AbsolutePath, "/atlaspay-webhook", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "AtlasPay webhook URL must be an absolute HTTPS URL ending in /atlaspay-webhook without credentials, query, or fragment.");
            }
            return uri;
        }

        /// <summary>Determines whether a create exception definitively proves no usable order was created.</summary>
        /// <param name="exception">Exception thrown by <see cref="CreateOrderAsync"/>.</param>
        /// <returns><c>true</c> for local validation or HTTP 400/401; <c>false</c> for ambiguous outcomes.</returns>
        public static bool IsDefinitiveCreateFailure(Exception? exception) =>
            exception is AtlasPayCreateValidationException ||
            (exception is AtlasPayApiException api && AtlasPayFailureClassification.IsDefinitiveCreateHttpStatus(api.StatusCode));

        /// <summary>Extracts a safe, bounded error message from an AtlasPay create exception.</summary>
        /// <param name="exception">Create exception raised by the provider or local validation.</param>
        /// <returns>Bounded plain text without raw JSON framing, or null when unavailable.</returns>
        public static string? SafeCreateErrorMessage(Exception? exception) => exception switch
        {
            AtlasPayApiException api => SafeProviderErrorMessage(api),
            AtlasPayCreateValidationException validation => validation.Message,
            _ => null
        };

        /// <summary>Extracts a single sanitized error string from an AtlasPay JSON error response.</summary>
        /// <param name="exception">Provider API exception carrying an optional JSON body.</param>
        /// <returns>Whitespace-normalized message capped at 500 characters, or null when unreadable.</returns>
        public static string? SafeProviderErrorMessage(AtlasPayApiException? exception)
        {
            var body = exception?.ResponseBody;
            if (string.IsNullOrWhiteSpace(body)) return null;

            string? value;
            try
            {
                var token = JToken.Parse(body);
                var message = token["message"];
                value = message?.Type == JTokenType.String ? message.ToString() : null;
                var error = token["error"];
                if (string.IsNullOrWhiteSpace(value) && error != null)
                {
                    if (error.Type == JTokenType.String)
                    {
                        value = error.ToString();
                    }
                    else
                    {
                        var nestedMessage = error["message"];
                        var nestedError = error["error"];
                        value = nestedMessage?.Type == JTokenType.String
                            ? nestedMessage.ToString()
                            : nestedError?.Type == JTokenType.String
                                ? nestedError.ToString()
                                : null;
                    }
                }
            }
            catch (JsonException)
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(value)) return null;
            value = string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return value.Length <= 500 ? value : value[..500];
        }

        /// <summary>Validates that a customer payment link is an absolute HTTPS URL with a non-empty host.</summary>
        /// <param name="value">Provider-returned customer start link.</param>
        /// <returns><c>true</c> only for absolute HTTPS URLs with a host.</returns>
        public static bool IsSafeCustomerLink(string? value) =>
            Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(uri.Host);

        /// <summary>Creates one AtlasPay order without automatic retry.</summary>
        /// <param name="merchantOrderRef">Unique merchant order reference already persisted in users.db.</param>
        /// <param name="baseAmountToman">Base amount in Iranian toman within 50,000..2,000,000 inclusive.</param>
        /// <param name="customerTelegramId">Positive Telegram user id of the paying customer.</param>
        /// <param name="unsupportedAmountMessage">Optional localized message for out-of-range amounts supplied by the host.</param>
        /// <param name="cancellationToken">Cancellation token for the single create POST.</param>
        /// <returns>Validated provider order response; never proof of payment.</returns>
        public async Task<AtlasPayCreateOrderResponse> CreateOrderAsync(
            string merchantOrderRef,
            long baseAmountToman,
            long customerTelegramId,
            string? unsupportedAmountMessage = null,
            CancellationToken cancellationToken = default)
        {
            EnsureConfigured();
            if (string.IsNullOrWhiteSpace(merchantOrderRef))
                throw new AtlasPayCreateValidationException("AtlasPay merchant order reference is required.");
            if (customerTelegramId <= 0)
                throw new AtlasPayCreateValidationException("AtlasPay customer Telegram id must be a positive integer.");
            if (!AtlasPayAmountRules.IsValid(baseAmountToman))
            {
                throw new AtlasPayCreateValidationException(
                    string.IsNullOrWhiteSpace(unsupportedAmountMessage)
                        ? $"AtlasPay base amount must be between {AtlasPayAmountRules.MinimumBaseAmountToman.ToString(CultureInfo.InvariantCulture)} and {AtlasPayAmountRules.MaximumBaseAmountToman.ToString(CultureInfo.InvariantCulture)} toman inclusive."
                        : unsupportedAmountMessage);
            }

            string? webhookUrl = null;
            if (!string.IsNullOrWhiteSpace(_options.WebhookUrl))
            {
                if (string.IsNullOrWhiteSpace(_options.WebhookSecret))
                    throw new InvalidOperationException("AtlasPay per-order webhook requires a configured signing secret.");
                webhookUrl = ValidateWebhookUrl(_options.WebhookUrl).AbsoluteUri;
            }

            var request = new AtlasPayCreateOrderRequest
            {
                MerchantOrderRef = merchantOrderRef,
                BaseAmountToman = baseAmountToman,
                CustomerTelegramId = customerTelegramId,
                WebhookUrl = webhookUrl
            };
            var response = await SendAsync(HttpMethod.Post, "orders", request, retryReadOnly: false, cancellationToken);
            AtlasPayCreateOrderResponse? result;
            try { result = JsonConvert.DeserializeObject<AtlasPayCreateOrderResponse>(response); }
            catch (JsonException ex) { throw new AtlasPayApiException(0, "AtlasPay create response was malformed.", false, ex); }
            ValidateCreateResponse(result);
            return result!;
        }

        /// <summary>Reads the authoritative AtlasPay order status with bounded transient-only retries.</summary>
        /// <param name="providerOrderId">Positive provider order id persisted at creation.</param>
        /// <param name="cancellationToken">Cancellation token for retries and HTTP requests.</param>
        /// <returns>Structurally validated order status payload.</returns>
        public async Task<AtlasPayOrderStatusResponse> GetOrderAsync(int providerOrderId, CancellationToken cancellationToken = default)
        {
            EnsureConfigured();
            if (providerOrderId <= 0) throw new ArgumentOutOfRangeException(nameof(providerOrderId));
            var json = await SendAsync(HttpMethod.Get, $"orders/{providerOrderId}", null, retryReadOnly: true, cancellationToken);
            return ParseStatusResponse(json, "inquiry");
        }

        /// <summary>Calls AtlasPay's explicit verification endpoint once without automatic retry.</summary>
        /// <param name="providerOrderId">Positive provider order id persisted at creation.</param>
        /// <param name="cancellationToken">Cancellation token for the single verify POST.</param>
        /// <returns>Structurally validated verify payload containing the mandatory boolean <c>paid</c> field.</returns>
        public async Task<AtlasPayOrderStatusResponse> VerifyOrderAsync(int providerOrderId, CancellationToken cancellationToken = default)
        {
            EnsureConfigured();
            if (providerOrderId <= 0) throw new ArgumentOutOfRangeException(nameof(providerOrderId));
            var json = await SendAsync(HttpMethod.Post, $"orders/{providerOrderId}/verify", null, retryReadOnly: false, cancellationToken);
            return ParseStatusResponse(json, "verify", requirePaidField: true);
        }

        /// <summary>Sends one logical AtlasPay operation through the shared non-replaying HTTP engine.</summary>
        /// <param name="method">HTTP verb.</param>
        /// <param name="relativePath">Provider-relative path without secrets.</param>
        /// <param name="body">Optional JSON request payload.</param>
        /// <param name="retryReadOnly">True only for read-only <c>GET /orders/{id}</c>; false for create and verify POSTs.</param>
        /// <param name="cancellationToken">Caller cancellation token.</param>
        /// <returns>Buffered response JSON string.</returns>
        private async Task<string> SendAsync(
            HttpMethod method,
            string relativePath,
            object? body,
            bool retryReadOnly,
            CancellationToken cancellationToken)
        {
            var retryCount = retryReadOnly ? Math.Clamp(_options.InquiryRetryCount, 0, 10) : 0;
            var timeout = TimeSpan.FromSeconds(Math.Clamp(_options.RequestTimeoutSeconds, 1, 120));
            var requestJson = body == null ? null : JsonConvert.SerializeObject(body);
            var targetUri = new Uri(_baseUri, relativePath);

            PaymentHttpResponse response;
            try
            {
                response = await PaymentGatewayHttp.SendAsync(
                    _httpClient,
                    () =>
                    {
                        var request = new HttpRequestMessage(method, targetUri);
                        request.Headers.TryAddWithoutValidation("X-API-Key", _options.ApiKey);
                        if (requestJson != null)
                            request.Content = new StringContent(requestJson, Encoding.UTF8, "application/json");
                        return request;
                    },
                    allowRetry: retryReadOnly,
                    maxRetryCount: retryCount,
                    timeout: timeout,
                    isTransientStatus: status => AtlasPayFailureClassification.IsTransientHttpStatus((int)status),
                    retryDelay: attempt => TimeSpan.FromMilliseconds(100 * attempt),
                    measureOperation: _measureOperation,
                    cancellationToken: cancellationToken);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new AtlasPayApiException(0, "AtlasPay request timed out.", true, ex);
            }
            catch (HttpRequestException ex)
            {
                throw new AtlasPayApiException(0, "AtlasPay transport failed.", true, ex);
            }

            if (response.IsSuccessStatusCode)
                return response.Body;

            var transient = AtlasPayFailureClassification.IsTransientHttpStatus(response.StatusCode);
            throw new AtlasPayApiException(
                response.StatusCode,
                $"AtlasPay request failed with HTTP {response.StatusCode}.",
                transient,
                responseBody: response.Body);
        }

        /// <summary>Parses and structurally validates an AtlasPay inquiry or verify JSON response.</summary>
        /// <param name="json">Raw JSON body returned by AtlasPay.</param>
        /// <param name="operation">Operation name used for secret-free error messages.</param>
        /// <param name="requirePaidField">True on <c>/verify</c> responses where <c>paid</c> is mandatory.</param>
        /// <returns>Validated status payload.</returns>
        private static AtlasPayOrderStatusResponse ParseStatusResponse(string json, string operation, bool requirePaidField = false)
        {
            AtlasPayOrderStatusResponse? result;
            try { result = JsonConvert.DeserializeObject<AtlasPayOrderStatusResponse>(json); }
            catch (JsonException ex) { throw new AtlasPayApiException(0, $"AtlasPay {operation} response was malformed.", false, ex); }
            if (result == null || !result.Success || result.Id <= 0 || string.IsNullOrWhiteSpace(result.Status) || result.TotalAmountToman <= 0)
                throw new AtlasPayApiException(0, $"AtlasPay {operation} response was structurally invalid.");
            if (requirePaidField && !result.Paid.HasValue)
                throw new AtlasPayApiException(0, $"AtlasPay {operation} response omitted the documented paid field.");
            return result;
        }

        /// <summary>Validates that a create response contains all required order identity and HTTPS link fields.</summary>
        /// <param name="response">Deserialized create response.</param>
        private static void ValidateCreateResponse(AtlasPayCreateOrderResponse? response)
        {
            if (response == null || response.OrderId <= 0 || string.IsNullOrWhiteSpace(response.TrackingCode) ||
                response.TotalAmountToman <= 0 || response.PaymentDeadlineAt == default || !IsSafeCustomerLink(response.CustomerStartLink))
            {
                throw new AtlasPayApiException(0, "AtlasPay create response was structurally invalid.");
            }
        }

        /// <summary>Rejects requests when the API key has not been configured.</summary>
        private void EnsureConfigured()
        {
            if (string.IsNullOrWhiteSpace(_options.ApiKey))
                throw new InvalidOperationException("AtlasPay is not configured.");
        }
    }
}

namespace Adminbot.Domain
{
    /// <summary>Creation payload for a wallet or tenant AtlasPay order, including its optional callback override.</summary>
    /// <remarks>The callback URL routes signed events to this application; the signing secret is never sent in this payload.</remarks>
    public sealed class AtlasPayCreateOrderRequest
    {
        /// <summary>Merchant-generated unique order reference.</summary>
        [JsonProperty("merchantOrderRef")] public string? MerchantOrderRef { get; set; }

        /// <summary>Customer base amount in Iranian toman.</summary>
        [JsonProperty("baseAmountToman")] public long BaseAmountToman { get; set; }

        /// <summary>Positive Telegram user id of the paying customer.</summary>
        [JsonProperty("customerTelegramId")] public long CustomerTelegramId { get; set; }

        /// <summary>Optional HTTPS callback endpoint for this order, overriding the merchant account's webhook URL.</summary>
        /// <remarks>Null is omitted so AtlasPay can use the account-wide setting or the normal polling fallback.</remarks>
        [JsonProperty("webhookUrl", NullValueHandling = NullValueHandling.Ignore)] public string? WebhookUrl { get; set; }
    }

    /// <summary>Response DTO returned after creating an AtlasPay order.</summary>
    public sealed class AtlasPayCreateOrderResponse
    {
        /// <summary>Provider-assigned numeric order id.</summary>
        [JsonProperty("orderId")] public int OrderId { get; set; }

        /// <summary>Provider tracking code.</summary>
        [JsonProperty("trackingCode")] public string? TrackingCode { get; set; }

        /// <summary>Final card transfer amount in Iranian toman.</summary>
        [JsonProperty("totalAmountToman")] public long TotalAmountToman { get; set; }

        /// <summary>Masked card number safe to persist for diagnostics.</summary>
        [JsonProperty("cardNumberMasked")] public string? CardNumberMasked { get; set; }

        /// <summary>Optional direct card number kept strictly in memory for immediate display and never persisted.</summary>
        [JsonProperty("cardNumber")] public string? CardNumber { get; set; }

        /// <summary>Optional card holder name kept strictly in memory for immediate display.</summary>
        [JsonProperty("cardHolderName")] public string? CardHolderName { get; set; }

        /// <summary>Optional bank name kept strictly in memory for immediate display.</summary>
        [JsonProperty("bankName")] public string? BankName { get; set; }

        /// <summary>Payment expiration deadline reported by AtlasPay.</summary>
        [JsonProperty("paymentDeadlineAt")] public DateTimeOffset PaymentDeadlineAt { get; set; }

        /// <summary>HTTPS customer start link returned by AtlasPay.</summary>
        [JsonProperty("customerStartLink")] public string? CustomerStartLink { get; set; }
    }

    /// <summary>Response DTO returned by AtlasPay <c>GET /orders/{id}</c> and <c>POST /orders/{id}/verify</c>.</summary>
    public sealed class AtlasPayOrderStatusResponse
    {
        /// <summary>Whether the provider request succeeded.</summary>
        [JsonProperty("success")] public bool Success { get; set; }

        /// <summary>Provider order id.</summary>
        [JsonProperty("id")] public int Id { get; set; }

        /// <summary>Provider tracking code.</summary>
        [JsonProperty("trackingCode")] public string? TrackingCode { get; set; }

        /// <summary>Merchant order reference echoed by AtlasPay.</summary>
        [JsonProperty("merchantOrderRef")] public string? MerchantOrderRef { get; set; }

        /// <summary>Provider order status.</summary>
        [JsonProperty("status")] public string? Status { get; set; }

        /// <summary>Explicit boolean paid confirmation returned by verify.</summary>
        [JsonProperty("paid")] public bool? Paid { get; set; }

        /// <summary>Expected total transfer amount in Iranian toman.</summary>
        [JsonProperty("totalAmountToman")] public long TotalAmountToman { get; set; }

        /// <summary>Actual amount received by AtlasPay in Iranian toman, when available.</summary>
        [JsonProperty("actualReceivedAmountToman")] public long? ActualReceivedAmountToman { get; set; }

        /// <summary>Whether the provider requires manual delivery review.</summary>
        [JsonProperty("requiresManualDelivery")] public bool RequiresManualDelivery { get; set; }

        /// <summary>Optional order creation timestamp reported by AtlasPay.</summary>
        [JsonProperty("createdAt")] public DateTimeOffset? CreatedAt { get; set; }
    }

    /// <summary>
    /// Signed AtlasPay webhook notification. The payload is only a low-latency trigger; authoritative payment state is
    /// always re-read through <c>GET /orders/{id}</c> before any wallet credit or tenant fulfillment.
    /// </summary>
    public sealed class AtlasPayWebhookPayload
    {
        /// <summary>Documented event name (<c>order.confirmed</c> or <c>order.rejected</c>).</summary>
        [JsonProperty("event")] public string? Event { get; set; }

        /// <summary>Provider numeric order id.</summary>
        [JsonProperty("orderId")] public int OrderId { get; set; }

        /// <summary>Merchant order reference.</summary>
        [JsonProperty("merchantOrderRef")] public string? MerchantOrderRef { get; set; }

        /// <summary>Expected total amount in Iranian toman.</summary>
        [JsonProperty("totalAmountToman")] public long TotalAmountToman { get; set; }

        /// <summary>Provider status text.</summary>
        [JsonProperty("status")] public string? Status { get; set; }

        /// <summary>Provider event timestamp.</summary>
        [JsonProperty("timestamp")] public DateTimeOffset Timestamp { get; set; }

        /// <summary>Optional rejection reason; untrusted payment data.</summary>
        [JsonProperty("reason")] public string? Reason { get; set; }

        /// <summary>Returns whether the notification has the documented event shape.</summary>
        /// <returns><c>true</c> only for confirmed/rejected order notifications with stable order identity and amount.</returns>
        public bool IsStructurallyValid()
            => AtlasPayWebhookPolicy.IsStructurallyValid(Event, OrderId, MerchantOrderRef, TotalAmountToman, Status, Timestamp);
    }

    /// <summary>Verifies AtlasPay's <c>X-Webhook-Signature</c> over the exact raw HTTP request body.</summary>
    public static class AtlasPayWebhookSignature
    {
        /// <summary>Checks an HMAC-SHA256 hexadecimal signature without leaking timing information.</summary>
        /// <param name="rawBody">Exact UTF-8 webhook request body received from AtlasPay.</param>
        /// <param name="signature">Hexadecimal value from the <c>X-Webhook-Signature</c> header.</param>
        /// <param name="secret">Merchant webhook secret returned once when the webhook is registered.</param>
        /// <returns><c>true</c> only when the signature exactly matches the raw body and configured secret.</returns>
        public static bool Verify(string? rawBody, string? signature, string? secret)
            => !string.IsNullOrEmpty(rawBody) && Verify(Encoding.UTF8.GetBytes(rawBody), signature, secret);

        /// <summary>Checks an HMAC-SHA256 hexadecimal signature against the exact received request bytes.</summary>
        /// <param name="rawBody">Exact HTTP entity bytes received from AtlasPay.</param>
        /// <param name="signature">Hexadecimal value from the <c>X-Webhook-Signature</c> header.</param>
        /// <param name="secret">Merchant webhook secret returned once when the webhook is registered.</param>
        /// <returns><c>true</c> only when the signature matches the exact body bytes and configured secret.</returns>
        public static bool Verify(byte[]? rawBody, string? signature, string? secret)
        {
            if (rawBody == null || rawBody.Length == 0 || string.IsNullOrWhiteSpace(signature) || string.IsNullOrEmpty(secret))
                return false;

            byte[] provided;
            try { provided = Convert.FromHexString(signature.Trim()); }
            catch (FormatException) { return false; }

            var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), rawBody);
            return provided.Length == expected.Length && CryptographicOperations.FixedTimeEquals(provided, expected);
        }
    }

    /// <summary>Sanitized AtlasPay HTTP or protocol exception.</summary>
    public sealed class AtlasPayApiException : Exception
    {
        /// <summary>HTTP status code, or zero for transport/timeout/malformed failures.</summary>
        public int StatusCode { get; }

        /// <summary>Whether the provider failure is classified as temporary and retryable for read-only inquiries.</summary>
        public bool IsTransient { get; }

        /// <summary>Optional provider response body retained for protected diagnostics.</summary>
        public string? ResponseBody { get; }

        /// <summary>Creates an AtlasPay API exception without credentials or headers.</summary>
        /// <param name="statusCode">HTTP status code or zero.</param>
        /// <param name="message">Safe diagnostic summary.</param>
        /// <param name="isTransient">Whether temporary/retryable for read-only inquiry.</param>
        /// <param name="inner">Optional underlying exception.</param>
        /// <param name="responseBody">Optional raw response body.</param>
        public AtlasPayApiException(int statusCode, string message, bool isTransient = false, Exception? inner = null, string? responseBody = null)
            : base(message, inner)
        {
            StatusCode = statusCode;
            IsTransient = isTransient;
            ResponseBody = responseBody;
        }
    }

    /// <summary>Represents a locally rejected AtlasPay create request that must never be retried unchanged.</summary>
    public sealed class AtlasPayCreateValidationException : Exception
    {
        /// <summary>Creates a local create-validation exception with a safe message.</summary>
        /// <param name="message">Human-readable validation explanation without secrets.</param>
        public AtlasPayCreateValidationException(string message) : base(message) { }
    }
}
