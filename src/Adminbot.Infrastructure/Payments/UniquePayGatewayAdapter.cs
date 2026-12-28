using System.Globalization;
using System.Net.Http.Headers;
using Adminbot.Domain;
using Adminbot.Domain.Payments;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Adminbot.Infrastructure.Payments
{
    /// <summary>Immutable runtime settings required by the UniquePay HTTP adapter.</summary>
    /// <param name="BusinessToken">Bearer token sent in the <c>Authorization</c> header; never logged or persisted.</param>
    /// <param name="BaseUrl">Absolute HTTP/HTTPS UniquePay API base URL.</param>
    /// <param name="RequestTimeoutSeconds">Per-attempt HTTP timeout in seconds, clamped to 5..120.</param>
    /// <param name="InquiryRetryCount">Additional transient retry attempts allowed for read-only <c>check-invoice</c> inquiries.</param>
    public sealed record UniquePayGatewayOptions(
        string? BusinessToken,
        string? BaseUrl,
        int RequestTimeoutSeconds,
        int InquiryRetryCount);

    /// <summary>Executes UniquePay form-encoded invoice creation and authoritative check-invoice inquiries over HTTP.</summary>
    /// <remarks>
    /// Creation is executed strictly once because ambiguous attempts must be resolved via <c>check-invoice</c> using
    /// the saved merchant hash. Only read-only inquiries retry transient HTTP/transport errors.
    /// </remarks>
    public sealed class UniquePayGatewayClient
    {
        private readonly UniquePayGatewayOptions _options;
        private readonly HttpClient _httpClient;
        private readonly Func<IDisposable?>? _measureOperation;

        /// <summary>Creates a UniquePay HTTP adapter using immutable options and optional transport injection.</summary>
        /// <param name="options">Validated UniquePay endpoint, bearer token, timeout, and inquiry retry settings.</param>
        /// <param name="httpClient">Optional injected HTTP client; defaults to a non-redirecting client.</param>
        /// <param name="measureOperation">Optional host telemetry scope factory for logical provider awaits.</param>
        public UniquePayGatewayClient(
            UniquePayGatewayOptions options,
            HttpClient? httpClient = null,
            Func<IDisposable?>? measureOperation = null)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _httpClient = httpClient ?? PaymentGatewayHttp.CreateNonRedirectingClient();
            _measureOperation = measureOperation;
            var baseUrl = (_options.BaseUrl ?? string.Empty).TrimEnd('/') + "/";
            if (_httpClient.BaseAddress == null &&
                Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseAddress) &&
                (baseAddress.Scheme == Uri.UriSchemeHttp || baseAddress.Scheme == Uri.UriSchemeHttps))
            {
                _httpClient.BaseAddress = baseAddress;
            }
        }

        /// <summary>Creates one UniquePay invoice without automatic retry.</summary>
        /// <param name="hashId">Globally unique merchant hash already persisted in users.db.</param>
        /// <param name="amountToman">Base amount in Iranian toman strictly greater than 50,000.</param>
        /// <param name="redirectUrl">Optional platform browser-return URL carrying the hash lookup hint.</param>
        /// <param name="callbackUrl">Optional unsigned callback trigger URL carrying the hash lookup hint.</param>
        /// <param name="cancellationToken">Cancellation token for the single non-retried POST.</param>
        /// <returns>A validated create response containing matching hash, provider ref id, and payment link.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown before network I/O when <paramref name="amountToman"/> is 50,000 or less.</exception>
        /// <exception cref="UniquePayApiException">Thrown on provider rejection or incomplete/mismatched create data.</exception>
        public async Task<UniquePayCreateInvoiceResponse> CreateInvoiceAsync(
            string hashId,
            long amountToman,
            string? redirectUrl,
            string? callbackUrl,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(hashId);
            UniquePayAmountRules.EnsureValid(amountToman);

            var fields = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["hashId"] = hashId,
                ["amount"] = amountToman.ToString(CultureInfo.InvariantCulture)
            };
            if (!string.IsNullOrWhiteSpace(redirectUrl))
                fields["redirectUrl"] = redirectUrl;
            if (!string.IsNullOrWhiteSpace(callbackUrl))
                fields["callbackUrl"] = callbackUrl;
            fields["orderId"] = hashId;

            var response = await SendFormAsync<UniquePayCreateInvoiceResponse>(
                "api/ddbot/create-invoice",
                fields,
                retryInquiry: false,
                cancellationToken);

            if (!response.Status ||
                response.Code != 200 ||
                !string.Equals(response.HashId?.Trim(), hashId.Trim(), StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(response.RefId) ||
                string.IsNullOrWhiteSpace(response.PaymentLink))
            {
                throw new UniquePayApiException(
                    response.Code,
                    response.RawResponseJson,
                    "UniquePay returned an incomplete or mismatched invoice response.");
            }

            return response;
        }

        /// <summary>Reads the authoritative state and financial fields for one saved merchant hash.</summary>
        /// <param name="hashId">Exact merchant hash persisted before invoice creation.</param>
        /// <param name="cancellationToken">Cancellation token for retries and HTTP calls.</param>
        /// <returns>Parsed response to pass through <see cref="UniquePayVerificationPolicy"/> before settlement.</returns>
        public Task<UniquePayCheckInvoiceResponse> CheckInvoiceAsync(
            string hashId,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(hashId);
            return SendFormAsync<UniquePayCheckInvoiceResponse>(
                "api/check-invoice",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["hashId"] = hashId },
                retryInquiry: true,
                cancellationToken);
        }

        /// <summary>Determines whether a failed create attempt definitively produced no provider invoice.</summary>
        /// <param name="exception">Exception raised by the single permitted create attempt.</param>
        /// <returns>True only for a known local configuration rejection or a non-transient client error.</returns>
        /// <remarks>Malformed successes, redirects, unknown errors and transient failures retain the existing inquiry-only reservation.</remarks>
        /// <example><code>var rejected = UniquePayGatewayClient.IsDefinitiveCreateFailure(error);</code></example>
        public static bool IsDefinitiveCreateFailure(Exception? exception)
        {
            return exception is MissingConfigurationException
                or UniquePayApiException { StatusCode: >= 400 and < 500 and not 408 and not 429 };
        }

        /// <summary>Signals rejection before dispatch, distinct from an invalid operation after sending a POST.</summary>
        /// <param name="message">Fixed description of the missing setting without its value.</param>
        private sealed class MissingConfigurationException(string message) : InvalidOperationException(message);

        /// <summary>Sends one authenticated form request through the shared non-replaying HTTP engine.</summary>
        /// <typeparam name="T">Expected response DTO type.</typeparam>
        /// <param name="relativePath">Provider-relative path without secrets.</param>
        /// <param name="fields">Form fields without the bearer token.</param>
        /// <param name="retryInquiry">True only for read-only <c>check-invoice</c> inquiries; false for invoice creation.</param>
        /// <param name="cancellationToken">Caller cancellation token.</param>
        /// <returns>Deserialized provider response with raw JSON retained for protected diagnostics.</returns>
        /// <remarks>Only an explicit configuration failure is known to precede HTTP dispatch. A response with
        /// malformed invoice references is not proof of creation or settlement. Never replay a create POST.</remarks>
        /// <exception cref="MissingConfigurationException">Missing merchant token or API URL before any request.</exception>
        /// <exception cref="UniquePayApiException">The request failed or the response could not be parsed.</exception>
        /// <example><code>await SendFormAsync&lt;UniquePayCheckInvoiceResponse&gt;("api/check-invoice", fields, true, token);</code></example>
        private async Task<T> SendFormAsync<T>(
            string relativePath,
            IReadOnlyDictionary<string, string> fields,
            bool retryInquiry,
            CancellationToken cancellationToken)
            where T : UniquePayResponseBase
        {
            if (string.IsNullOrWhiteSpace(_options.BusinessToken))
                throw new MissingConfigurationException("UniquePay business token is not configured.");
            if (_httpClient.BaseAddress == null)
                throw new MissingConfigurationException("UniquePay API base URL is not configured.");

            var timeout = TimeSpan.FromSeconds(Math.Clamp(_options.RequestTimeoutSeconds, 5, 120));
            PaymentHttpResponse response;
            try
            {
                response = await PaymentGatewayHttp.SendAsync(
                    _httpClient,
                    () =>
                    {
                        var request = new HttpRequestMessage(HttpMethod.Post, relativePath);
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.BusinessToken);
                        request.Content = new FormUrlEncodedContent(fields);
                        return request;
                    },
                    allowRetry: retryInquiry,
                    maxRetryCount: Math.Max(0, _options.InquiryRetryCount),
                    timeout: timeout,
                    isTransientStatus: status => PaymentGatewayHttp.IsTransientStatus(status, includeRequestTimeout: true),
                    retryDelay: attempt => TimeSpan.FromMilliseconds(Math.Min(500 * attempt, 2000)),
                    measureOperation: _measureOperation,
                    cancellationToken: cancellationToken);
            }
            catch (Exception ex) when (retryInquiry && PaymentGatewayHttp.IsTransientTransportException(ex, cancellationToken))
            {
                throw new UniquePayApiException(0, null, "UniquePay inquiry failed after transient retries.", ex);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new UniquePayApiException(
                    response.StatusCode,
                    response.Body,
                    $"UniquePay returned HTTP {response.StatusCode}.");
            }

            T? parsed;
            try
            {
                parsed = JsonConvert.DeserializeObject<T>(response.Body, new JsonSerializerSettings
                {
                    DateParseHandling = DateParseHandling.None
                });
                // A container must never become a "reference" by being serialized back into JSON.
                if (parsed?.RefIdValue?.Type is not (null or JTokenType.Null or JTokenType.String or JTokenType.Integer) ||
                    (parsed is UniquePayCheckInvoiceResponse check &&
                     check.Invoice?.IdValue?.Type is not (null or JTokenType.Null or JTokenType.String or JTokenType.Integer)))
                    throw new JsonSerializationException("Invalid UniquePay reference type.");
            }
            catch (JsonException ex)
            {
                throw new UniquePayApiException(
                    response.StatusCode,
                    response.Body,
                    "UniquePay returned malformed JSON.",
                    ex);
            }

            if (parsed == null)
                throw new UniquePayApiException(response.StatusCode, response.Body, "UniquePay returned empty JSON.");
            parsed.RawResponseJson = response.Body;
            return parsed;
        }
    }
}

namespace Adminbot.Domain
{
    /// <summary>Common fields returned by UniquePay API operations.</summary>
    public abstract class UniquePayResponseBase
    {
        /// <summary>Whether UniquePay completed the requested API operation.</summary>
        [JsonProperty("status")]
        public bool Status { get; set; }

        /// <summary>Provider result/error code.</summary>
        [JsonProperty("code")]
        public int Code { get; set; }

        /// <summary>Optional merchant hash echo returned by the provider; production inquiry responses may omit this field.</summary>
        [JsonProperty("hashId")]
        public string? HashId { get; set; }

        /// <summary>Raw numeric or string provider reference token.</summary>
        [JsonProperty("refId")]
        public JToken? RefIdValue { get; set; }

        /// <summary>Provider reference normalized to invariant text for storage and comparison.</summary>
        [JsonIgnore]
        public string? RefId => RefIdValue?.Type == JTokenType.Null ? null : RefIdValue?.ToString();

        /// <summary>Raw provider JSON retained for protected diagnostics; never includes the request bearer token.</summary>
        [JsonIgnore]
        public string? RawResponseJson { get; set; }
    }

    /// <summary>Successful or rejected UniquePay invoice-creation response.</summary>
    public sealed class UniquePayCreateInvoiceResponse : UniquePayResponseBase
    {
        /// <summary>Provider-hosted payment page URL.</summary>
        [JsonProperty("paymentLink")]
        public string? PaymentLink { get; set; }

        /// <summary>Optional provider diagnostic text.</summary>
        [JsonProperty("message")]
        public string? Message { get; set; }
    }

    /// <summary>Authoritative UniquePay invoice inquiry response.</summary>
    public sealed class UniquePayCheckInvoiceResponse : UniquePayResponseBase
    {
        /// <summary>Authoritative invoice financial and payment fields.</summary>
        [JsonProperty("invoice")]
        public UniquePayInvoiceData? Invoice { get; set; }

        /// <summary>Optional provider diagnostic text.</summary>
        [JsonProperty("message")]
        public string? Message { get; set; }
    }

    /// <summary>Financial fields returned inside a UniquePay <c>check-invoice</c> result.</summary>
    public sealed class UniquePayInvoiceData
    {
        /// <summary>Optional nested provider invoice identity; must match every supplied or already pinned reference.</summary>
        [JsonProperty("id")]
        public JToken? IdValue { get; set; }

        /// <summary>Provider invoice identifier normalized to invariant text for comparison with the create response reference.</summary>
        [JsonIgnore]
        public string? InvoiceId => IdValue?.Type == JTokenType.Null ? null : IdValue?.ToString();

        /// <summary>Optional provider lifecycle value when exposed as <c>status</c>; it is never accepted as proof of payment.</summary>
        [JsonProperty("status")]
        public string? ProviderStatus { get; set; }

        /// <summary>Optional provider lifecycle value when exposed as <c>paymentStatus</c>; only explicit terminal values are mapped.</summary>
        [JsonProperty("paymentStatus")]
        public string? PaymentStatus { get; set; }

        /// <summary>Optional provider expiry flag; absent values remain pending.</summary>
        [JsonProperty("isExpired")]
        public bool? IsExpired { get; set; }

        /// <summary>Optional British-spelling provider cancellation flag; absent values remain pending.</summary>
        [JsonProperty("isCancelled")]
        public bool? IsCancelled { get; set; }

        /// <summary>Optional American-spelling provider cancellation flag; absent values remain pending.</summary>
        [JsonProperty("isCanceled")]
        public bool? IsCanceled { get; set; }

        /// <summary>Provider invoice amount in IRT/toman.</summary>
        [JsonProperty("amount")]
        public long Amount { get; set; }

        /// <summary>Final card-transfer amount in IRT/toman after the applicable buyer fee and provider unique amount are added.</summary>
        [JsonProperty("payableAmount")]
        public long? PayableAmount { get; set; }

        /// <summary>Non-negative provider-selected amount in IRT/toman added to make the card transfer uniquely identifiable.</summary>
        [JsonProperty("uniqueAmount")]
        public long? UniqueAmount { get; set; }

        /// <summary>Provider currency code; settlement accepts only case-insensitive <c>IRT</c> or <c>toman</c>.</summary>
        [JsonProperty("currency")]
        public string? Currency { get; set; }

        /// <summary>Provider-reported fee in Iranian toman.</summary>
        [JsonProperty("fee")]
        public long Fee { get; set; }

        /// <summary>Party paying the fee; settlement accepts <c>user</c>/<c>buyer</c> as buyer aliases or <c>owner</c>.</summary>
        [JsonProperty("feePayer")]
        public string? FeePayer { get; set; }

        /// <summary>Authoritative provider paid flag required for settlement.</summary>
        [JsonProperty("isPaid")]
        public bool IsPaid { get; set; }

        /// <summary>Future/optional provider verification flag retained for audit but not used as a paid condition.</summary>
        [JsonProperty("isVerified")]
        public bool IsVerified { get; set; }

        /// <summary>Return URL stored by UniquePay for the invoice.</summary>
        [JsonProperty("redirectUrl")]
        public string? RedirectUrl { get; set; }
    }

    /// <summary>Sanitized UniquePay provider exception.</summary>
    /// <remarks>The bearer token and request headers are never retained on this exception.</remarks>
    public sealed class UniquePayApiException : Exception
    {
        /// <summary>HTTP or provider result code; zero represents local transport/validation failure.</summary>
        public int StatusCode { get; }

        /// <summary>Provider response body retained for protected diagnostics and never shown verbatim to customers.</summary>
        public string? ResponseBody { get; }

        /// <summary>Creates an exception that contains only non-credential provider diagnostics.</summary>
        /// <param name="statusCode">HTTP/provider code, or zero for local validation and transport failures.</param>
        /// <param name="responseBody">Provider response body; it must not contain request headers or bearer token.</param>
        /// <param name="message">Safe local explanation.</param>
        /// <param name="innerException">Optional underlying transport or JSON exception.</param>
        public UniquePayApiException(
            int statusCode,
            string? responseBody,
            string message,
            Exception? innerException = null)
            : base(message, innerException)
        {
            StatusCode = statusCode;
            ResponseBody = responseBody;
        }
    }
}
