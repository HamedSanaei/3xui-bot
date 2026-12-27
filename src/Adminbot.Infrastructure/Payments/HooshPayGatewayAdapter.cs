using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Adminbot.Domain;
using Adminbot.Domain.Payments;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Adminbot.Infrastructure.Payments
{
    /// <summary>Immutable runtime settings required by the HooshPay HTTP adapter.</summary>
    /// <param name="ApiKey">Provider API key sent in <c>X-API-KEY</c>; never logged or persisted.</param>
    /// <param name="BaseUrl">Optional HooshPay host root; defaults to <c>https://pay.hooshnet.com</c>.</param>
    /// <param name="DefaultIpnUrl">Fallback IPN callback URL when the caller omits one.</param>
    /// <param name="DefaultReturnUrl">Fallback Telegram return URL when the caller omits one.</param>
    /// <param name="RequestTimeoutSeconds">Per-attempt HTTP timeout in seconds, clamped to 5..120.</param>
    public sealed record HooshPayGatewayOptions(
        string? ApiKey,
        string? BaseUrl,
        string? DefaultIpnUrl,
        string? DefaultReturnUrl,
        int RequestTimeoutSeconds = 30);

    /// <summary>Executes HooshPay invoice creation, status lookup, and verification over HTTP.</summary>
    /// <remarks>
    /// Enforces <see cref="HooshPayAmountRules"/> before creating an invoice, sends <c>fee_mode = buyer</c>,
    /// and never retries invoice creation or verification POST calls. Credentials are never logged.
    /// </remarks>
    public sealed class HooshPayGatewayClient
    {
        private static readonly JsonSerializerSettings RequestJsonSettings = new()
        {
            NullValueHandling = NullValueHandling.Ignore,
            Culture = CultureInfo.InvariantCulture
        };

        private readonly HooshPayGatewayOptions _options;
        private readonly HttpClient _httpClient;
        private readonly Func<IDisposable?>? _measureOperation;

        /// <summary>Creates a HooshPay HTTP adapter using immutable options and optional transport injection.</summary>
        /// <param name="options">HooshPay credentials, URLs, and timeout configuration.</param>
        /// <param name="httpClient">Optional injected HTTP client; defaults to a non-redirecting client.</param>
        /// <param name="measureOperation">Optional host telemetry scope factory for logical provider awaits.</param>
        public HooshPayGatewayClient(
            HooshPayGatewayOptions options,
            HttpClient? httpClient = null,
            Func<IDisposable?>? measureOperation = null)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _httpClient = httpClient ?? PaymentGatewayHttp.CreateNonRedirectingClient();
            _measureOperation = measureOperation;
            _httpClient.BaseAddress ??= BuildBaseApiUri(_options.BaseUrl);
        }

        /// <summary>Creates one HooshPay invoice without automatic retry.</summary>
        /// <param name="amountToman">Base merchant amount in Iranian toman before buyer fee (50,000..1,000,000 inclusive).</param>
        /// <param name="orderId">Unique local order id used for IPN correlation.</param>
        /// <param name="description">Human-readable invoice description.</param>
        /// <param name="callbackUrl">Optional IPN callback URL override.</param>
        /// <param name="returnUrl">Optional customer return URL override.</param>
        /// <param name="cancellationToken">Cancellation token for the single POST request.</param>
        /// <returns>Provider invoice response containing uid, payment link, fee details, and status.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown before network I/O when outside 50,000..1,000,000 toman.</exception>
        public Task<HooshPayCreateInvoiceResponse> CreateInvoiceAsync(
            long amountToman,
            string orderId,
            string description,
            string? callbackUrl = null,
            string? returnUrl = null,
            CancellationToken cancellationToken = default)
        {
            HooshPayAmountRules.EnsureValid(amountToman);
            var request = new HooshPayCreateInvoiceRequest
            {
                amount = amountToman,
                fee_mode = HooshPayFeeModes.Buyer,
                order_id = orderId,
                description = description,
                callback_url = string.IsNullOrWhiteSpace(callbackUrl) ? _options.DefaultIpnUrl : callbackUrl,
                return_url = string.IsNullOrWhiteSpace(returnUrl) ? _options.DefaultReturnUrl : returnUrl
            };
            return SendAsync<HooshPayCreateInvoiceResponse>(HttpMethod.Post, "invoices", request, cancellationToken);
        }

        /// <summary>Reads the latest HooshPay invoice snapshot by uid.</summary>
        /// <param name="invoiceUid">Persisted HooshPay invoice uid.</param>
        /// <param name="cancellationToken">Cancellation token for the HTTP call.</param>
        /// <returns>Invoice envelope returned by HooshPay.</returns>
        public Task<HooshPayInvoiceResponse> GetInvoiceAsync(string invoiceUid, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(invoiceUid);
            return SendAsync<HooshPayInvoiceResponse>(
                HttpMethod.Get,
                $"invoices/{Uri.EscapeDataString(invoiceUid)}",
                body: null,
                cancellationToken);
        }

        /// <summary>Calls HooshPay's authoritative verification endpoint once without automatic retry.</summary>
        /// <param name="invoiceUid">Persisted HooshPay invoice uid.</param>
        /// <param name="cancellationToken">Cancellation token for the HTTP call.</param>
        /// <returns>Verification envelope containing boolean <c>paid</c> and invoice financial fields.</returns>
        public Task<HooshPayVerifyResponse> VerifyInvoiceAsync(string invoiceUid, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(invoiceUid);
            return SendAsync<HooshPayVerifyResponse>(
                HttpMethod.Post,
                $"invoices/{Uri.EscapeDataString(invoiceUid)}/verify",
                body: null,
                cancellationToken);
        }

        /// <summary>Sends a single authenticated HooshPay JSON request without logging secrets or replaying writes.</summary>
        /// <typeparam name="T">Expected response DTO type.</typeparam>
        /// <param name="method">HTTP verb.</param>
        /// <param name="relativeUrl">API path relative to <c>/api/v1/</c>.</param>
        /// <param name="body">Optional JSON request payload.</param>
        /// <param name="cancellationToken">Cancellation token for the HTTP exchange.</param>
        /// <returns>Deserialized provider response.</returns>
        private async Task<T> SendAsync<T>(
            HttpMethod method,
            string relativeUrl,
            object? body,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(_options.ApiKey))
                throw new InvalidOperationException("HooshPay API key is not configured.");

            var requestJson = body == null ? null : JsonConvert.SerializeObject(body, RequestJsonSettings);
            var requestUri = new Uri(_httpClient.BaseAddress!, relativeUrl);
            var timeout = TimeSpan.FromSeconds(Math.Clamp(_options.RequestTimeoutSeconds, 5, 120));

            var response = await PaymentGatewayHttp.SendAsync(
                _httpClient,
                () =>
                {
                    var request = new HttpRequestMessage(method, relativeUrl);
                    request.Headers.TryAddWithoutValidation("X-API-KEY", _options.ApiKey);
                    if (!string.IsNullOrWhiteSpace(requestJson))
                        request.Content = new StringContent(requestJson, Encoding.UTF8, "application/json");
                    return request;
                },
                allowRetry: false,
                maxRetryCount: 0,
                timeout: timeout,
                isTransientStatus: _ => false,
                retryDelay: _ => TimeSpan.Zero,
                measureOperation: _measureOperation,
                cancellationToken: cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                throw new HooshPayApiException(
                    method.ToString(),
                    requestUri.ToString(),
                    response.StatusCode,
                    response.Body,
                    requestJson);
            }

            try
            {
                var result = JsonConvert.DeserializeObject<T>(response.Body);
                if (result == null)
                {
                    throw new HooshPayApiException(
                        method.ToString(),
                        requestUri.ToString(),
                        response.StatusCode,
                        "HooshPay returned an empty response.",
                        requestJson);
                }

                return result;
            }
            catch (JsonException ex)
            {
                throw new HooshPayApiException(
                    method.ToString(),
                    requestUri.ToString(),
                    response.StatusCode,
                    $"HooshPay returned malformed JSON: {ex.Message}",
                    requestJson);
            }
        }

        /// <summary>Normalizes the configured HooshPay host into the <c>/api/v1/</c> root URI.</summary>
        /// <param name="baseUrl">Configured root URL, or blank for the official host.</param>
        /// <returns>Absolute URI ending in <c>/api/v1/</c>.</returns>
        public static Uri BuildBaseApiUri(string? baseUrl)
        {
            var root = string.IsNullOrWhiteSpace(baseUrl)
                ? "https://pay.hooshnet.com"
                : baseUrl.TrimEnd('/');
            return new Uri(root + "/api/v1/");
        }
    }
}

namespace Adminbot.Domain
{
    /// <summary>HooshPay fee policy values accepted by the invoice API.</summary>
    public static class HooshPayFeeModes
    {
        /// <summary>Merchant absorbs the provider fee.</summary>
        public const string Seller = "seller";

        /// <summary>Buyer pays the provider fee in addition to the base amount.</summary>
        public const string Buyer = "buyer";

        /// <summary>Fee is split between buyer and seller.</summary>
        public const string Split = "split";
    }

    /// <summary>HooshPay status values used by invoice responses and IPN payloads.</summary>
    public static class HooshPayStatuses
    {
        /// <summary>Invoice created and awaiting payment.</summary>
        public const string Pending = "pending";

        /// <summary>Invoice confirmed paid by HooshPay.</summary>
        public const string Paid = "paid";

        /// <summary>Invoice expired without payment.</summary>
        public const string Expired = "expired";

        /// <summary>Invoice cancelled before payment.</summary>
        public const string Cancelled = "cancelled";

        /// <summary>Invoice failed.</summary>
        public const string Failed = "failed";

        /// <summary>Checks whether a HooshPay status represents a successfully paid invoice.</summary>
        /// <param name="status">Gateway status string.</param>
        /// <returns><c>true</c> only for <c>paid</c>.</returns>
        public static bool IsPaid(string? status) => HooshPayVerificationPolicy.IsPaidStatus(status);

        /// <summary>Checks whether a HooshPay status is a terminal non-paid state.</summary>
        /// <param name="status">Gateway status string.</param>
        /// <returns><c>true</c> for expired, cancelled, or failed invoices.</returns>
        public static bool IsFinalFailure(string? status) => HooshPayVerificationPolicy.IsFinalFailureStatus(status);
    }

    /// <summary>Verifies HooshPay webhook signatures by sorting JSON keys and applying HMAC-SHA256.</summary>
    public static class HooshPaySignature
    {
        /// <summary>Validates the <c>X-HooshPay-Signature</c> header for an IPN body.</summary>
        /// <param name="requestBody">Raw JSON body received by the controller.</param>
        /// <param name="receivedSignature">Signature header sent by HooshPay.</param>
        /// <param name="secret">Configured HooshPay IPN secret key.</param>
        /// <returns><c>true</c> when the computed signature matches using fixed-time comparison.</returns>
        public static bool Verify(string? requestBody, string? receivedSignature, string? secret)
        {
            if (string.IsNullOrWhiteSpace(requestBody) ||
                string.IsNullOrWhiteSpace(receivedSignature) ||
                string.IsNullOrWhiteSpace(secret))
            {
                return false;
            }

            var sortedJson = JsonConvert.SerializeObject(SortToken(JToken.Parse(requestBody)), Formatting.None);
            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret.Trim()));
            var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(sortedJson));
            var computed = Convert.ToHexString(hash).ToLowerInvariant();
            var received = receivedSignature.Trim().ToLowerInvariant();

            var computedBytes = Encoding.UTF8.GetBytes(computed);
            var receivedBytes = Encoding.UTF8.GetBytes(received);

            return computedBytes.Length == receivedBytes.Length &&
                   CryptographicOperations.FixedTimeEquals(computedBytes, receivedBytes);
        }

        /// <summary>Recursively sorts JSON object keys so signature calculation is deterministic.</summary>
        /// <param name="token">JSON token to sort.</param>
        /// <returns>Sorted clone of the supplied token.</returns>
        private static JToken SortToken(JToken token)
        {
            if (token is JObject obj)
            {
                var sorted = new JObject();
                foreach (var property in obj.Properties().OrderBy(p => p.Name, StringComparer.Ordinal))
                    sorted.Add(property.Name, SortToken(property.Value));
                return sorted;
            }

            if (token is JArray array)
                return new JArray(array.Select(SortToken));

            return token.DeepClone();
        }
    }

    /// <summary>Request DTO for <c>POST /api/v1/invoices</c>.</summary>
    public class HooshPayCreateInvoiceRequest
    {
        /// <summary>Merchant base amount in Iranian toman.</summary>
        public long amount { get; set; }

        /// <summary>Fee payer mode, normally <c>buyer</c>.</summary>
        public string? fee_mode { get; set; }

        /// <summary>Invoice description visible in HooshPay.</summary>
        public string? description { get; set; }

        /// <summary>Local order id used for IPN correlation.</summary>
        public string? order_id { get; set; }

        /// <summary>IPN callback URL.</summary>
        public string? callback_url { get; set; }

        /// <summary>Customer return URL.</summary>
        public string? return_url { get; set; }
    }

    /// <summary>Response DTO returned after creating a HooshPay invoice.</summary>
    public class HooshPayCreateInvoiceResponse
    {
        /// <summary>Whether HooshPay accepted the create request.</summary>
        public bool success { get; set; }

        /// <summary>Created invoice payload.</summary>
        public HooshPayInvoiceData? data { get; set; }
    }

    /// <summary>Response DTO returned when reading an existing HooshPay invoice.</summary>
    public class HooshPayInvoiceResponse
    {
        /// <summary>Whether the lookup succeeded.</summary>
        public bool success { get; set; }

        /// <summary>Invoice payload.</summary>
        public HooshPayInvoiceData? data { get; set; }
    }

    /// <summary>Response DTO returned by HooshPay invoice verification.</summary>
    public class HooshPayVerifyResponse
    {
        /// <summary>Whether the verify call succeeded.</summary>
        public bool success { get; set; }

        /// <summary>Explicit boolean paid confirmation flag.</summary>
        public bool paid { get; set; }

        /// <summary>Provider status text.</summary>
        public string? status { get; set; }

        /// <summary>Verified invoice payload.</summary>
        public HooshPayInvoiceData? data { get; set; }
    }

    /// <summary>Shared invoice data payload returned by HooshPay create, get, verify, and IPN operations.</summary>
    public class HooshPayInvoiceData
    {
        /// <summary>HooshPay invoice unique identifier.</summary>
        public string? uid { get; set; }

        /// <summary>Merchant base amount in Iranian toman.</summary>
        public long amount { get; set; }

        /// <summary>Fee payer mode (<c>buyer</c>, <c>seller</c>, or <c>split</c>).</summary>
        public string? fee_mode { get; set; }

        /// <summary>Applied gateway fee percentage.</summary>
        public decimal fee_percent { get; set; }

        /// <summary>Applied gateway fee in Iranian toman.</summary>
        public long fee_amount { get; set; }

        /// <summary>Total payable amount charged to the buyer in Iranian toman.</summary>
        public long payable_amount { get; set; }

        /// <summary>Net merchant credit in Iranian toman.</summary>
        public long merchant_credit { get; set; }

        /// <summary>Provider invoice status.</summary>
        public string? status { get; set; }

        /// <summary>Hosted HooshPay payment URL.</summary>
        public string? payment_url { get; set; }

        /// <summary>Optional invoice expiration timestamp.</summary>
        public DateTime? expires_at { get; set; }

        /// <summary>Bank/provider tracking code when paid.</summary>
        public string? tracking_code { get; set; }

        /// <summary>Optional UTC payment confirmation timestamp.</summary>
        public DateTime? paid_at { get; set; }

        /// <summary>Additional unknown JSON fields retained for diagnostics.</summary>
        [JsonExtensionData]
        public IDictionary<string, JToken>? Data { get; set; }
    }

    /// <summary>Webhook payload sent by HooshPay to the <c>/hooshpay-ipn</c> endpoint.</summary>
    public class HooshPayIpn
    {
        /// <summary>Webhook event name.</summary>
        public string? @event { get; set; }

        /// <summary>HooshPay invoice uid.</summary>
        public string? invoice { get; set; }

        /// <summary>Local order id echoed by HooshPay.</summary>
        public string? order_id { get; set; }

        /// <summary>Provider invoice status.</summary>
        public string? status { get; set; }

        /// <summary>Merchant base amount in Iranian toman.</summary>
        public long amount { get; set; }

        /// <summary>Buyer payable amount in Iranian toman.</summary>
        public long payable_amount { get; set; }

        /// <summary>Net merchant credit in Iranian toman.</summary>
        public long merchant_credit { get; set; }

        /// <summary>Gateway fee amount in Iranian toman.</summary>
        public long fee_amount { get; set; }

        /// <summary>Fee payer mode.</summary>
        public string? fee_mode { get; set; }

        /// <summary>Provider tracking code.</summary>
        public string? tracking_code { get; set; }

        /// <summary>Optional payment confirmation timestamp.</summary>
        public DateTime? paid_at { get; set; }

        /// <summary>Additional unknown JSON fields retained for diagnostics.</summary>
        [JsonExtensionData]
        public IDictionary<string, JToken>? Data { get; set; }
    }

    /// <summary>Exception thrown when HooshPay returns an unsuccessful or unusable API response.</summary>
    public class HooshPayApiException : Exception
    {
        /// <summary>HTTP verb of the failed request.</summary>
        public string RequestMethod { get; }

        /// <summary>Target request URI without secrets.</summary>
        public string RequestUri { get; }

        /// <summary>HTTP status code returned by HooshPay.</summary>
        public int StatusCode { get; }

        /// <summary>Raw provider response body for protected logs.</summary>
        public string ResponseBody { get; }

        /// <summary>Optional raw JSON request body without API keys.</summary>
        public string? RequestBody { get; }

        /// <summary>Creates an exception that preserves the request and response details needed for diagnostics.</summary>
        /// <param name="requestMethod">HTTP method used for the failed request.</param>
        /// <param name="requestUri">Absolute request URL.</param>
        /// <param name="statusCode">HTTP status code returned by HooshPay.</param>
        /// <param name="responseBody">Raw response body returned by HooshPay.</param>
        /// <param name="requestBody">Optional raw request body sent to HooshPay.</param>
        public HooshPayApiException(string requestMethod, string requestUri, int statusCode, string responseBody, string? requestBody = null)
            : base($"HooshPay API request failed with status {statusCode} for {requestMethod} {requestUri}: {responseBody}")
        {
            RequestMethod = requestMethod;
            RequestUri = requestUri;
            StatusCode = statusCode;
            ResponseBody = responseBody;
            RequestBody = requestBody;
        }

        /// <summary>Returns a diagnostic string that includes HTTP metadata and the raw HooshPay payloads.</summary>
        /// <returns>Detailed exception text without API keys.</returns>
        public override string ToString()
        {
            return $"{base.ToString()}\nRequestMethod: {RequestMethod}\nRequestUri: {RequestUri}\nStatusCode: {StatusCode}\nRequestBody: {RequestBody}\nResponseBody: {ResponseBody}";
        }
    }
}
