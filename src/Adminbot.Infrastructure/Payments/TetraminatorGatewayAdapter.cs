using System.Text;
using Adminbot.Domain;
using Adminbot.Domain.Payments;
using Newtonsoft.Json;

namespace Adminbot.Infrastructure.Payments
{
    /// <summary>Immutable runtime settings required by the Tetraminator HTTP adapter.</summary>
    /// <param name="ApiKey">Provider API key sent in <c>X-API-KEY</c>; never logged or persisted.</param>
    /// <param name="ApiBaseUrl">Absolute HTTP/HTTPS provider API root URL.</param>
    /// <param name="RequestTimeoutSeconds">Per-attempt HTTP timeout in seconds, clamped to 5..120.</param>
    /// <param name="InquiryRetryCount">Additional transient retry attempts for read-only inquiries only.</param>
    /// <param name="MinimumAmountToman">Configured floor in toman, never lower than the provider minimum of 50,000.</param>
    public sealed record TetraminatorGatewayOptions(
        string? ApiKey,
        string? ApiBaseUrl,
        int RequestTimeoutSeconds,
        int InquiryRetryCount,
        long MinimumAmountToman = TetraminatorAmountRules.ProviderMinimumToman);

    /// <summary>Executes Tetraminator invoice creation and authoritative payment inquiries over HTTP.</summary>
    /// <remarks>
    /// Invoice creation is sent strictly once because the API exposes no idempotency key. Read-only inquiries retry
    /// transient 429/5xx and transport failures only. Credentials never appear in exceptions or logs.
    /// </remarks>
    public sealed class TetraminatorGatewayClient
    {
        private readonly TetraminatorGatewayOptions _options;
        private readonly HttpClient _httpClient;
        private readonly Func<IDisposable?>? _measureOperation;

        /// <summary>Creates a Tetraminator adapter using the supplied immutable options and HTTP transport.</summary>
        /// <param name="options">Validated provider endpoint, key, timeout, retry, and floor settings.</param>
        /// <param name="httpClient">Optional injected HTTP client; defaults to a non-redirecting client.</param>
        /// <param name="measureOperation">Optional host telemetry scope factory for logical provider awaits.</param>
        public TetraminatorGatewayClient(
            TetraminatorGatewayOptions options,
            HttpClient? httpClient = null,
            Func<IDisposable?>? measureOperation = null)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _httpClient = httpClient ?? PaymentGatewayHttp.CreateNonRedirectingClient();
            _measureOperation = measureOperation;
            var configuredBaseUrl = (_options.ApiBaseUrl ?? string.Empty).TrimEnd('/') + "/";
            if (_httpClient.BaseAddress == null &&
                Uri.TryCreate(configuredBaseUrl, UriKind.Absolute, out var baseAddress) &&
                (baseAddress.Scheme == Uri.UriSchemeHttp || baseAddress.Scheme == Uri.UriSchemeHttps))
            {
                _httpClient.BaseAddress = baseAddress;
            }
        }

        /// <summary>Creates one Tetraminator invoice without automatic retry.</summary>
        /// <param name="amountToman">Invoice amount in Iranian toman; validated against provider minimum before HTTP.</param>
        /// <param name="callbackUrl">Absolute callback URL containing only a non-secret order lookup hint.</param>
        /// <param name="cancellationToken">Cancellation token for the single non-idempotent POST.</param>
        /// <returns>A validated response containing a pay id and at least one payment link.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown before network I/O when <paramref name="amountToman"/> is below the minimum.</exception>
        /// <exception cref="TetraminatorApiException">Thrown on provider rejection, malformed JSON, or incomplete response.</exception>
        public async Task<TetraminatorCreateInvoiceResponse> CreateInvoiceAsync(
            long amountToman,
            string callbackUrl,
            CancellationToken cancellationToken = default)
        {
            TetraminatorAmountRules.EnsureValid(amountToman, _options.MinimumAmountToman);
            var payload = new TetraminatorCreateInvoiceRequest
            {
                Price = amountToman,
                CallbackUrl = callbackUrl
            };
            var response = await SendAsync<TetraminatorCreateInvoiceResponse>(
                HttpMethod.Post,
                "invoice/create",
                payload,
                retryInquiry: false,
                cancellationToken);
            if (response?.Status != true || string.IsNullOrWhiteSpace(response.PayId) || response.GetPrimaryPaymentLink() == null)
                throw new TetraminatorApiException(0, "Tetraminator returned an incomplete invoice response.");
            return response;
        }

        /// <summary>Reads the authoritative payment status and amount for a persisted pay id.</summary>
        /// <param name="payId">Non-empty provider pay id persisted at invoice creation.</param>
        /// <param name="cancellationToken">Cancellation token covering retries and HTTP requests.</param>
        /// <returns>The deserialized inquiry payload for domain verification.</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="payId"/> is blank.</exception>
        public Task<TetraminatorInquiryResponse> InquiryAsync(string payId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(payId))
                throw new ArgumentException("Tetraminator pay id is required.", nameof(payId));
            return SendAsync<TetraminatorInquiryResponse>(
                HttpMethod.Get,
                "payment/inquiry/" + Uri.EscapeDataString(payId.Trim()),
                body: null,
                retryInquiry: true,
                cancellationToken);
        }

        /// <summary>Sends an authenticated Tetraminator request through the shared non-replaying HTTP engine.</summary>
        /// <typeparam name="T">Expected JSON response DTO type.</typeparam>
        /// <param name="method">HTTP verb; only GET inquiries may retry transient failures.</param>
        /// <param name="relativePath">Provider-relative path without secrets.</param>
        /// <param name="body">Optional request body without credentials.</param>
        /// <param name="retryInquiry">True only for read-only inquiries; false for create POSTs.</param>
        /// <param name="cancellationToken">Caller cancellation token.</param>
        /// <returns>Deserialized non-null provider response.</returns>
        private async Task<T> SendAsync<T>(
            HttpMethod method,
            string relativePath,
            object? body,
            bool retryInquiry,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(_options.ApiKey))
                throw new InvalidOperationException("Tetraminator API key is not configured.");
            if (_httpClient.BaseAddress == null)
                throw new InvalidOperationException("Tetraminator API base URL is not configured.");

            var requestJson = body == null ? null : JsonConvert.SerializeObject(body);
            var timeout = TimeSpan.FromSeconds(Math.Clamp(_options.RequestTimeoutSeconds, 5, 120));
            PaymentHttpResponse response;
            try
            {
                response = await PaymentGatewayHttp.SendAsync(
                    _httpClient,
                    () =>
                    {
                        var request = new HttpRequestMessage(method, relativePath);
                        request.Headers.TryAddWithoutValidation("X-API-KEY", _options.ApiKey);
                        if (requestJson != null)
                            request.Content = new StringContent(requestJson, Encoding.UTF8, "application/json");
                        return request;
                    },
                    allowRetry: retryInquiry,
                    maxRetryCount: Math.Max(0, _options.InquiryRetryCount),
                    timeout: timeout,
                    isTransientStatus: status => PaymentGatewayHttp.IsTransientStatus(status, includeRequestTimeout: false),
                    retryDelay: attempt => TimeSpan.FromMilliseconds(Math.Min(1000 * attempt, 3000)),
                    measureOperation: _measureOperation,
                    cancellationToken: cancellationToken);
            }
            catch (Exception ex) when (retryInquiry && PaymentGatewayHttp.IsTransientTransportException(ex, cancellationToken))
            {
                throw new TetraminatorApiException(0, "Tetraminator inquiry failed after transient retries.", ex);
            }

            if (!response.IsSuccessStatusCode)
                throw new TetraminatorApiException(response.StatusCode, response.Body);

            try
            {
                var parsed = JsonConvert.DeserializeObject<T>(response.Body);
                return parsed ?? throw new TetraminatorApiException(response.StatusCode, "Tetraminator returned an empty JSON response.");
            }
            catch (JsonException ex)
            {
                throw new TetraminatorApiException(response.StatusCode, "Tetraminator returned malformed JSON.", ex);
            }
        }
    }
}

namespace Adminbot.Domain
{
    /// <summary>JSON request accepted by Tetraminator invoice creation.</summary>
    public sealed class TetraminatorCreateInvoiceRequest
    {
        /// <summary>Requested invoice amount in Iranian toman.</summary>
        [JsonProperty("price")]
        public long Price { get; set; }

        /// <summary>Absolute unsigned callback URL invoked after provider-side payment activity.</summary>
        [JsonProperty("callback_url")]
        public string? CallbackUrl { get; set; }
    }

    /// <summary>Tetraminator invoice-creation response with optional online gateway and legacy bot links for the same pay id.</summary>
    public sealed class TetraminatorCreateInvoiceResponse
    {
        /// <summary>Whether the provider accepted and created the invoice.</summary>
        [JsonProperty("status")]
        public bool Status { get; set; }

        /// <summary>Provider diagnostic message retained for protected operational review.</summary>
        [JsonProperty("message")]
        public string? Message { get; set; }

        /// <summary>Stable provider payment id required for all later inquiries.</summary>
        [JsonProperty("pay_id")]
        public string? PayId { get; set; }

        /// <summary>Legacy Telegram bot payment URL, displayed first without replacing the online gateway choice.</summary>
        [JsonProperty("payment_link")]
        public string? PaymentLink { get; set; }

        /// <summary>Optional online gateway URL for this invoice; only returned when the merchant's website gateway is enabled.</summary>
        /// <remarks>Response-only field, not a database column. Never log this invoice URL or treat its presence as payment confirmation.</remarks>
        [JsonProperty("gateway_link")]
        public string? GatewayLink { get; set; }

        /// <summary>Gets the first available route for response completeness validation; the UI separately displays both available routes.</summary>
        /// <returns>The first nonblank PaymentLink/GatewayLink, trimmed; null when neither exists. Intended only for the invoice's payer.</returns>
        /// <remarks>Pure selection of two routes to the same invoice, without network requests, invoice creation or financial effects.
        /// Does not change the raw response fields or infer payment success; official pay-id/amount inquiry remains mandatory.</remarks>
        /// <example><code>var paymentUrl = invoice.GetPrimaryPaymentLink();</code></example>
        public string? GetPrimaryPaymentLink()
            => !string.IsNullOrWhiteSpace(PaymentLink) ? PaymentLink.Trim()
                : !string.IsNullOrWhiteSpace(GatewayLink) ? GatewayLink.Trim() : null;
    }

    /// <summary>Authoritative Tetraminator inquiry response used before any financial or tenant settlement.</summary>
    public sealed class TetraminatorInquiryResponse
    {
        /// <summary>Whether the provider successfully resolved the requested pay id.</summary>
        [JsonProperty("status")]
        public bool Status { get; set; }

        /// <summary>Authoritative provider status; only exact <c>paid</c> permits settlement.</summary>
        [JsonProperty("payment_status")]
        public string? PaymentStatus { get; set; }

        /// <summary>Provider pay id returned for identity comparison with the local row.</summary>
        [JsonProperty("pay_id")]
        public string? PayId { get; set; }

        /// <summary>Authoritative paid or expected amount in Iranian toman used for exact comparison.</summary>
        [JsonProperty("amount")]
        public long Amount { get; set; }
    }

    /// <summary>Sanitized exception for Tetraminator HTTP or response failures.</summary>
    /// <remarks>The API key is never included; response text is retained for protected operational logs.</remarks>
    public sealed class TetraminatorApiException : Exception
    {
        /// <summary>HTTP status code, or zero for transport and local response-validation failures.</summary>
        public int StatusCode { get; }

        /// <summary>Provider response retained for protected logs; callers must not expose it directly to customers.</summary>
        public string? ResponseBody { get; }

        /// <summary>Creates a provider exception without exposing request headers or credentials.</summary>
        /// <param name="statusCode">HTTP status code, or zero for transport/validation failures.</param>
        /// <param name="responseBody">Provider response or sanitized local diagnostic.</param>
        /// <param name="innerException">Optional underlying transport exception.</param>
        public TetraminatorApiException(int statusCode, string? responseBody, Exception? innerException = null)
            : base($"Tetraminator API request failed with status {statusCode}.", innerException)
        {
            StatusCode = statusCode;
            ResponseBody = responseBody;
        }
    }
}
