using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Adminbot.Domain;
using Adminbot.Domain.Payments;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Adminbot.Infrastructure.Payments
{
    /// <summary>Canonical live exchange-rate quote supplied by the host quote provider.</summary>
    /// <param name="Price">Normalized positive price in Iranian toman per one USDT, or zero when unavailable.</param>
    /// <param name="Source">Quote origin label for diagnostics.</param>
    /// <param name="SourceUnit">Original unit emitted by the quote feed (e.g. <c>IRR</c> or <c>IRT</c>).</param>
    /// <param name="NormalizedUnit">Must equal <c>IRT</c> before conversion is allowed.</param>
    public sealed record NowPaymentsRateQuote(long Price, string? Source, string? SourceUnit, string? NormalizedUnit);

    /// <summary>Immutable runtime settings required by the NOWPayments HTTP adapter.</summary>
    /// <param name="ApiKey">Provider API key sent in <c>x-api-key</c>; never logged or persisted.</param>
    /// <param name="JwtToken">Optional configured JWT bearer token for payment list lookup.</param>
    /// <param name="Email">Optional account email used to acquire a JWT when <paramref name="JwtToken"/> is absent.</param>
    /// <param name="Password">Optional account password used to acquire a JWT; never logged.</param>
    /// <param name="DefaultIpnUrl">Configured IPN callback URL.</param>
    /// <param name="DefaultSuccessUrl">Fallback success redirect URL.</param>
    /// <param name="DefaultCancelUrl">Fallback cancel redirect URL.</param>
    /// <param name="DefaultPriceCurrency">Default pricing currency such as <c>usdtbsc</c>.</param>
    /// <param name="DefaultPayCurrency">Default payment currency for direct payment creation.</param>
    /// <param name="UsdIrtFallbackPrice">Configured fallback USDT rate, normalized strictly by <paramref name="UsdIrtFallbackPriceUnit"/>.</param>
    /// <param name="UsdIrtFallbackPriceUnit">Explicit unit (<c>rial</c>/<c>irr</c>/<c>rls</c> or <c>irt</c>/<c>toman</c>); blank defaults to legacy rial.</param>
    /// <param name="RequestTimeoutSeconds">Per-attempt HTTP timeout in seconds, clamped to 5..120.</param>
    public sealed record NowPaymentsGatewayOptions(
        string? ApiKey,
        string? JwtToken,
        string? Email,
        string? Password,
        string? DefaultIpnUrl,
        string? DefaultSuccessUrl,
        string? DefaultCancelUrl,
        string? DefaultPriceCurrency,
        string? DefaultPayCurrency,
        long UsdIrtFallbackPrice,
        string? UsdIrtFallbackPriceUnit,
        int RequestTimeoutSeconds = 30);

    /// <summary>Executes NOWPayments invoice/payment creation, rate conversion, and status lookups over HTTPS.</summary>
    /// <remarks>
    /// Invoice and payment creation execute strictly once without automatic retry. Conversion fails closed with
    /// <see cref="NowPaymentsRateUnavailableException"/> before any HTTP request when no canonical IRT rate is available.
    /// Credentials, JWT tokens, and response bodies are never written to console or exception logs.
    /// </remarks>
    public sealed class NowPaymentsGatewayClient
    {
        private static readonly Uri BaseApiUri = new("https://api.nowpayments.io/v1/");
        private static readonly JsonSerializerSettings RequestJsonSettings = new()
        {
            NullValueHandling = NullValueHandling.Ignore,
            Culture = CultureInfo.InvariantCulture
        };

        private readonly NowPaymentsGatewayOptions _options;
        private readonly HttpClient _httpClient;
        private readonly Func<CancellationToken, Task<NowPaymentsRateQuote?>> _quoteProvider;
        private readonly Func<IDisposable?>? _measureOperation;
        private string? _cachedJwtToken;

        /// <summary>Creates a NOWPayments HTTP adapter with immutable options, quote provider, and optional transport.</summary>
        /// <param name="options">Provider API key, auth credentials, fallback rate, and default URLs.</param>
        /// <param name="quoteProvider">Async delegate supplying the live canonical USDT/IRT quote.</param>
        /// <param name="httpClient">Optional injected HTTP client; defaults to a non-redirecting client targeting NOWPayments v1.</param>
        /// <param name="measureOperation">Optional host telemetry scope factory for logical provider awaits.</param>
        public NowPaymentsGatewayClient(
            NowPaymentsGatewayOptions options,
            Func<CancellationToken, Task<NowPaymentsRateQuote?>> quoteProvider,
            HttpClient? httpClient = null,
            Func<IDisposable?>? measureOperation = null)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _quoteProvider = quoteProvider ?? throw new ArgumentNullException(nameof(quoteProvider));
            _httpClient = httpClient ?? PaymentGatewayHttp.CreateNonRedirectingClient();
            _measureOperation = measureOperation;
            _httpClient.BaseAddress ??= BaseApiUri;
        }

        /// <summary>Checks NOWPayments API health.</summary>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Provider status response.</returns>
        public Task<NowPaymentsStatusResult> GetApiStatusAsync(CancellationToken cancellationToken = default) =>
            SendAsync<NowPaymentsStatusResult>(HttpMethod.Get, "status", null, cancellationToken);

        /// <summary>Lists currencies enabled on the NOWPayments merchant account.</summary>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Available currency list.</returns>
        public Task<NowPaymentsCurrenciesResult> GetAvailableCurrenciesAsync(CancellationToken cancellationToken = default) =>
            SendAsync<NowPaymentsCurrenciesResult>(HttpMethod.Get, "currencies", null, cancellationToken);

        /// <summary>Queries the provider minimum amount between two currencies.</summary>
        /// <param name="currencyFrom">Source currency code.</param>
        /// <param name="currencyTo">Target currency code.</param>
        /// <param name="fiatEquivalent">Fiat equivalent currency code.</param>
        /// <param name="isFixedRate">Whether fixed-rate minimums should be queried.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Provider minimum amount response.</returns>
        public Task<NowPaymentsMinAmountResult> GetMinimumAmountAsync(
            string currencyFrom,
            string currencyTo,
            string fiatEquivalent = "usd",
            bool isFixedRate = true,
            CancellationToken cancellationToken = default)
        {
            var url = $"min-amount?currency_from={Uri.EscapeDataString(currencyFrom)}&currency_to={Uri.EscapeDataString(currencyTo)}&fiat_equivalent={Uri.EscapeDataString(fiatEquivalent)}&is_fixed_rate={(isFixedRate ? "true" : "false")}";
            return SendAsync<NowPaymentsMinAmountResult>(HttpMethod.Get, url, null, cancellationToken);
        }

        /// <summary>Reads the normalized numeric minimum price amount for a currency pair.</summary>
        /// <param name="currencyFrom">Source currency code.</param>
        /// <param name="currencyTo">Target currency code.</param>
        /// <param name="fiatEquivalent">Fiat equivalent currency code.</param>
        /// <param name="isFixedRate">Whether fixed-rate minimums should be queried.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Minimum amount reported by NOWPayments.</returns>
        public async Task<decimal> GetMinimumPriceAmountAsync(
            string currencyFrom,
            string currencyTo,
            string fiatEquivalent = "usd",
            bool isFixedRate = false,
            CancellationToken cancellationToken = default)
        {
            var result = await GetMinimumAmountAsync(currencyFrom, currencyTo, fiatEquivalent, isFixedRate, cancellationToken);
            var minimum = result.MinAmount;
            if (minimum <= 0 && result.Data != null)
            {
                if (result.Data.TryGetValue("min_amount", out var minAmountToken) && minAmountToken != null)
                    minimum = minAmountToken.Value<decimal>();
                else if (result.Data.TryGetValue("minAmount", out var minAmountCamelToken) && minAmountCamelToken != null)
                    minimum = minAmountCamelToken.Value<decimal>();
            }
            return minimum;
        }

        /// <summary>Requests a price estimate between two currencies.</summary>
        /// <param name="amount">Positive amount in <paramref name="currencyFrom"/>.</param>
        /// <param name="currencyFrom">Source currency code.</param>
        /// <param name="currencyTo">Target currency code.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Estimated output amount.</returns>
        public Task<NowPaymentsEstimateResult> GetEstimateAsync(
            decimal amount,
            string currencyFrom,
            string currencyTo,
            CancellationToken cancellationToken = default)
        {
            var amountText = amount.ToString("0.########", CultureInfo.InvariantCulture);
            var url = $"estimate?amount={Uri.EscapeDataString(amountText)}&currency_from={Uri.EscapeDataString(currencyFrom)}&currency_to={Uri.EscapeDataString(currencyTo)}";
            return SendAsync<NowPaymentsEstimateResult>(HttpMethod.Get, url, null, cancellationToken);
        }

        /// <summary>Creates one NOWPayments hosted invoice without automatic retry after canonical IRT conversion.</summary>
        /// <param name="tomanAmount">Positive local payment amount in Iranian toman.</param>
        /// <param name="orderId">Unique local order id persisted before this call.</param>
        /// <param name="orderDescription">Non-sensitive order description.</param>
        /// <param name="payCurrency">Optional customer-selected pay currency.</param>
        /// <param name="priceCurrency">Optional pricing currency override.</param>
        /// <param name="successUrl">Optional return URL on success.</param>
        /// <param name="cancelUrl">Optional return URL on cancellation.</param>
        /// <param name="cancellationToken">Cancellation token for rate lookup and single POST.</param>
        /// <returns>Invoice response annotated with canonical local conversion metadata.</returns>
        /// <exception cref="NowPaymentsRateUnavailableException">Thrown before HTTP when no canonical IRT rate or valid fallback exists.</exception>
        public async Task<NowPaymentsInvoiceResponse> CreateInvoiceAsync(
            long tomanAmount,
            string orderId,
            string orderDescription,
            string? payCurrency = null,
            string? priceCurrency = null,
            string? successUrl = null,
            string? cancelUrl = null,
            CancellationToken cancellationToken = default)
        {
            priceCurrency ??= _options.DefaultPriceCurrency;
            var conversion = await ConvertTomanToPriceCurrencyAsync(tomanAmount, cancellationToken);
            var request = new NowPaymentsCreateInvoiceRequest
            {
                price_amount = conversion.PriceAmount,
                price_currency = priceCurrency,
                pay_currency = payCurrency,
                ipn_callback_url = _options.DefaultIpnUrl,
                order_id = orderId,
                order_description = orderDescription,
                success_url = string.IsNullOrWhiteSpace(successUrl) ? _options.DefaultSuccessUrl : successUrl,
                cancel_url = string.IsNullOrWhiteSpace(cancelUrl) ? _options.DefaultCancelUrl : cancelUrl,
                is_fixed_rate = false,
                is_fee_paid_by_user = false
            };

            var response = await SendAsync<NowPaymentsInvoiceResponse>(HttpMethod.Post, "invoice", request, cancellationToken);
            response.LocalTomanAmount = tomanAmount;
            response.LocalUsdtIrtPrice = conversion.UsdtIrtPrice;
            response.LocalPriceSource = conversion.PriceSource;
            response.LocalUsedFallbackPrice = conversion.UsedFallbackPrice;
            response.LocalPriceIsRial = conversion.PriceIsRial;
            return response;
        }

        /// <summary>Creates one NOWPayments direct payment without automatic retry after canonical IRT conversion.</summary>
        /// <param name="tomanAmount">Positive local payment amount in Iranian toman.</param>
        /// <param name="orderId">Unique local order id persisted before this call.</param>
        /// <param name="orderDescription">Non-sensitive order description.</param>
        /// <param name="payCurrency">Optional crypto pay currency override.</param>
        /// <param name="priceCurrency">Optional pricing currency override.</param>
        /// <param name="cancellationToken">Cancellation token for rate lookup and single POST.</param>
        /// <returns>Payment response annotated with canonical local conversion metadata.</returns>
        public async Task<NowPaymentsPaymentResponse> CreatePaymentAsync(
            long tomanAmount,
            string orderId,
            string orderDescription,
            string? payCurrency = null,
            string? priceCurrency = null,
            CancellationToken cancellationToken = default)
        {
            priceCurrency ??= _options.DefaultPriceCurrency;
            payCurrency ??= _options.DefaultPayCurrency;
            var conversion = await ConvertTomanToPriceCurrencyAsync(tomanAmount, cancellationToken);
            var request = new NowPaymentsCreatePaymentRequest
            {
                price_amount = conversion.PriceAmount,
                price_currency = priceCurrency,
                pay_currency = payCurrency,
                ipn_callback_url = _options.DefaultIpnUrl,
                order_id = orderId,
                order_description = orderDescription,
                is_fixed_rate = true,
                is_fee_paid_by_user = false
            };

            var response = await SendAsync<NowPaymentsPaymentResponse>(HttpMethod.Post, "payment", request, cancellationToken);
            response.LocalTomanAmount = tomanAmount;
            response.LocalUsdtIrtPrice = conversion.UsdtIrtPrice;
            response.LocalPriceSource = conversion.PriceSource;
            response.LocalUsedFallbackPrice = conversion.UsedFallbackPrice;
            response.LocalPriceIsRial = conversion.PriceIsRial;
            return response;
        }

        /// <summary>Reads the authoritative status of one NOWPayments payment id.</summary>
        /// <param name="paymentId">Provider payment id.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Current provider payment status.</returns>
        public Task<NowPaymentsPaymentStatusResult> GetPaymentStatusAsync(
            string paymentId,
            CancellationToken cancellationToken = default) =>
            SendAsync<NowPaymentsPaymentStatusResult>(
                HttpMethod.Get,
                $"payment/{Uri.EscapeDataString(paymentId)}",
                null,
                cancellationToken);

        /// <summary>Searches recent merchant payments by saved invoice or order id using JWT bearer authentication.</summary>
        /// <param name="invoiceId">Optional persisted NOWPayments invoice id.</param>
        /// <param name="orderId">Optional persisted local order id.</param>
        /// <param name="cancellationToken">Caller cancellation for authentication, discovery and the final status read.</param>
        /// <returns>Unsettled status evidence matching the persisted references and provider payment ID, or null if absent or inconsistent.</returns>
        /// <remarks>Authenticates only if necessary. The list is a hint, never evidence to credit a wallet.
        /// Callers must still verify amount, currency, purpose and paid status before settlement.</remarks>
        /// <exception cref="InvalidOperationException">Required merchant authentication is missing.</exception>
        /// <exception cref="NowPaymentsApiException">The provider rejects the request or returns an unusable payload.</exception>
        /// <example><code>var status = await client.FindPaymentStatusByInvoiceOrOrderAsync(invoiceId, orderId, token);</code></example>
        public async Task<NowPaymentsPaymentStatusResult?> FindPaymentStatusByInvoiceOrOrderAsync(
            string? invoiceId,
            string? orderId,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(invoiceId) && string.IsNullOrWhiteSpace(orderId))
                return null;

            var response = await SendAsync<JToken>(
                HttpMethod.Get,
                "payment/?limit=500&page=0&sortBy=created_at&orderBy=desc",
                null,
                cancellationToken,
                useBearerToken: true);

            var paymentId = FindPaymentToken(response, invoiceId, orderId)?["payment_id"]?.Value<string>();
            if (string.IsNullOrWhiteSpace(paymentId))
                return null;

            // The merchant list and detail read are not atomic. Never bind an unrelated row during recovery.
            var detail = await GetPaymentStatusAsync(paymentId, cancellationToken);
            return string.Equals(paymentId, detail.payment_id, StringComparison.Ordinal)
                && MatchesReferences(invoiceId, orderId, detail.invoice_id, detail.order_id) ? detail : null;
        }

        /// <summary>Converts Iranian toman to quote currency using only canonical IRT live quotes or explicit-unit fallback.</summary>
        /// <param name="tomanAmount">Positive amount in Iranian toman.</param>
        /// <param name="cancellationToken">Cancellation token for live quote fetch.</param>
        /// <returns>Conversion result with source and canonical unit diagnostics.</returns>
        private async Task<NowPaymentsPriceConversionResult> ConvertTomanToPriceCurrencyAsync(
            long tomanAmount,
            CancellationToken cancellationToken)
        {
            if (tomanAmount <= 0)
                throw new ArgumentException("Amount must be greater than zero.", nameof(tomanAmount));

            var quote = await _quoteProvider(cancellationToken);
            long priceTomanPerUsdt;
            var usedFallback = false;
            var priceSource = quote?.Source;

            if (quote?.Price > 0 && string.Equals(quote.NormalizedUnit, "IRT", StringComparison.OrdinalIgnoreCase))
            {
                priceTomanPerUsdt = quote.Price;
            }
            else
            {
                priceTomanPerUsdt = NowPaymentsRateRules.NormalizeConfiguredFallbackPriceIrt(
                    _options.UsdIrtFallbackPrice,
                    _options.UsdIrtFallbackPriceUnit);
                if (priceTomanPerUsdt <= 0)
                    throw new NowPaymentsRateUnavailableException();

                usedFallback = true;
                priceSource = "config:fallback";
            }

            var stableAmount = NowPaymentsRateRules.ConvertTomanUsingCanonicalIrtPrice(tomanAmount, priceTomanPerUsdt);
            return new NowPaymentsPriceConversionResult
            {
                PriceAmount = stableAmount,
                UsdtIrtPrice = priceTomanPerUsdt,
                PriceSource = string.IsNullOrWhiteSpace(priceSource) ? "unknown" : priceSource,
                SourceUnit = usedFallback
                    ? NowPaymentsRateRules.NormalizeFallbackUnitName(_options.UsdIrtFallbackPriceUnit)
                    : (quote?.SourceUnit ?? "unknown"),
                PriceUnit = "IRT",
                UsedFallbackPrice = usedFallback,
                PriceIsRial = false
            };
        }

        /// <summary>Sends a single authenticated NOWPayments request without replaying creates or logging secrets.</summary>
        /// <typeparam name="T">Expected response DTO type.</typeparam>
        /// <param name="method">HTTP verb.</param>
        /// <param name="relativeUrl">Provider-relative path.</param>
        /// <param name="body">Optional request payload.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <param name="useBearerToken">True when JWT bearer authentication is required.</param>
        /// <returns>Deserialized provider response.</returns>
        private async Task<T> SendAsync<T>(
            HttpMethod method,
            string relativeUrl,
            object? body,
            CancellationToken cancellationToken,
            bool useBearerToken = false)
        {
            if (string.IsNullOrWhiteSpace(_options.ApiKey))
                throw new InvalidOperationException("NOWPayments API key is not configured.");

            string? jwtToken = useBearerToken ? await GetJwtTokenAsync(cancellationToken) : null;
            var requestJson = body == null ? null : JsonConvert.SerializeObject(body, RequestJsonSettings);
            var requestUri = new Uri(_httpClient.BaseAddress!, relativeUrl);
            var timeout = TimeSpan.FromSeconds(Math.Clamp(_options.RequestTimeoutSeconds, 5, 120));

            var response = await PaymentGatewayHttp.SendAsync(
                _httpClient,
                () =>
                {
                    var request = new HttpRequestMessage(method, relativeUrl);
                    request.Headers.TryAddWithoutValidation("x-api-key", _options.ApiKey);
                    if (!string.IsNullOrWhiteSpace(jwtToken))
                        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {jwtToken}");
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
                throw new NowPaymentsApiException(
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
                    throw new NowPaymentsApiException(
                        method.ToString(),
                        requestUri.ToString(),
                        response.StatusCode,
                        "NOWPayments returned an empty response.",
                        requestJson);
                }
                return result;
            }
            catch (JsonException ex)
            {
                throw new NowPaymentsApiException(
                    method.ToString(),
                    requestUri.ToString(),
                    response.StatusCode,
                    $"NOWPayments returned malformed JSON: {ex.Message}",
                    requestJson);
            }
        }

        /// <summary>Resolves configured or cached JWT bearer token or authenticates once via <c>POST auth</c>.</summary>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Bearer token without leading <c>Bearer </c> prefix; never logged.</returns>
        private async Task<string> GetJwtTokenAsync(CancellationToken cancellationToken)
        {
            var configuredToken = NormalizeBearerToken(_options.JwtToken);
            if (!string.IsNullOrWhiteSpace(configuredToken))
                return configuredToken;
            if (!string.IsNullOrWhiteSpace(_cachedJwtToken))
                return _cachedJwtToken;

            if (string.IsNullOrWhiteSpace(_options.Email) || string.IsNullOrWhiteSpace(_options.Password))
            {
                throw new InvalidOperationException(
                    "NOWPayments manual invoice lookup requires Bearer JWT. Configure nowPaymentJwtToken, or configure nowPaymentEmail and nowPaymentPassword so the bot can request a JWT.");
            }

            var requestJson = JsonConvert.SerializeObject(new
            {
                email = _options.Email,
                password = _options.Password
            }, RequestJsonSettings);
            var requestUri = new Uri(_httpClient.BaseAddress!, "auth");
            var timeout = TimeSpan.FromSeconds(Math.Clamp(_options.RequestTimeoutSeconds, 5, 120));

            var response = await PaymentGatewayHttp.SendAsync(
                _httpClient,
                () => new HttpRequestMessage(HttpMethod.Post, "auth")
                {
                    Content = new StringContent(requestJson, Encoding.UTF8, "application/json")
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
                throw new NowPaymentsApiException(
                    "POST",
                    requestUri.ToString(),
                    response.StatusCode,
                    response.Body,
                    "{\"email\":\"configured\",\"password\":\"configured\"}");
            }

            var token = ExtractJwtToken(response.Body);
            if (string.IsNullOrWhiteSpace(token))
                throw new InvalidOperationException("NOWPayments auth response did not contain a JWT token.");

            _cachedJwtToken = NormalizeBearerToken(token);
            return _cachedJwtToken!;
        }

        /// <summary>Removes an optional bearer prefix before building the provider authentication header.</summary>
        /// <param name="token">Optional confidential token from configuration or the provider. Never log it.</param>
        /// <returns>Trimmed token, or null for blank input; the caller must still require a usable credential.</returns>
        /// <remarks>This string transformation does not validate the token or issue an HTTP request.</remarks>
        /// <example><code>var credential = NormalizeBearerToken(configuredToken);</code></example>
        private static string? NormalizeBearerToken(string? token)
        {
            if (string.IsNullOrWhiteSpace(token)) return null;
            token = token.Trim();
            const string bearerPrefix = "Bearer ";
            if (token.StartsWith(bearerPrefix, StringComparison.OrdinalIgnoreCase))
                token = token[bearerPrefix.Length..].Trim();
            return token;
        }

        /// <summary>Reads the authorization value from the provider's JSON or legacy plain-text login response.</summary>
        /// <param name="responseBody">Optional private provider reply. Do not include it in exceptions, logs or test output.</param>
        /// <returns>Normalized authorization value or null when no recognized value is present.</returns>
        /// <remarks>Only a JSON parse failure selects the legacy raw-text fallback. This does not prove payment status.</remarks>
        /// <example><code>var credential = ExtractJwtToken(reply);</code></example>
        private static string? ExtractJwtToken(string? responseBody)
        {
            if (string.IsNullOrWhiteSpace(responseBody)) return null;
            try
            {
                var token = JToken.Parse(responseBody);
                return NormalizeBearerToken(FindStringProperty(token, "token", "jwt", "access_token", "accessToken"));
            }
            catch (JsonException)
            {
                return NormalizeBearerToken(responseBody);
            }
        }

        /// <summary>Finds a nonblank field under supported provider response aliases.</summary>
        /// <param name="token">Optional parsed response subtree. Keep any values private.</param>
        /// <param name="names">Accepted field names, matched case-insensitively within each object.</param>
        /// <returns>The first nonblank match as text or compact JSON, or null when absent.</returns>
        /// <remarks>Object fields are searched before descending into child objects and arrays. Results are not safe for logs.</remarks>
        /// <example><code>var value = FindStringProperty(document, "token", "access_token");</code></example>
        private static string? FindStringProperty(JToken? token, params string[] names)
        {
            if (token == null) return null;
            if (token.Type == JTokenType.Object)
            {
                var obj = (JObject)token;
                foreach (var property in obj.Properties())
                {
                    if (names.Any(name => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)))
                    {
                        var value = property.Value.Type == JTokenType.String
                            ? property.Value.Value<string>()
                            : property.Value.ToString(Formatting.None);
                        if (!string.IsNullOrWhiteSpace(value)) return value;
                    }
                }
                foreach (var property in obj.Properties())
                {
                    var value = FindStringProperty(property.Value, names);
                    if (!string.IsNullOrWhiteSpace(value)) return value;
                }
            }
            else if (token.Type == JTokenType.Array)
            {
                foreach (var item in token.Children())
                {
                    var value = FindStringProperty(item, names);
                    if (!string.IsNullOrWhiteSpace(value)) return value;
                }
            }
            return null;
        }

        /// <summary>Finds a candidate payment in the provider's paged array or nested JSON wrapper.</summary>
        /// <param name="token">Optional untrusted provider response or subtree, never logged.</param>
        /// <param name="invoiceId">Optional stored invoice ID from the current merchant payment.</param>
        /// <param name="orderId">Optional case-sensitive local order reference for that payment.</param>
        /// <returns>The first compatible object containing a payment ID, or null when no candidate matches.</returns>
        /// <remarks>The caller must request authoritative detail. A list entry cannot authorize settlement.</remarks>
        /// <example><code>var candidate = FindPaymentToken(response, invoiceId, orderId);</code></example>
        private static JToken? FindPaymentToken(JToken? token, string? invoiceId, string? orderId)
        {
            if (token == null) return null;
            if (token.Type == JTokenType.Object)
            {
                var obj = (JObject)token;
                var tokenPaymentId = obj["payment_id"]?.Value<string>();
                if (!string.IsNullOrWhiteSpace(tokenPaymentId))
                {
                    var tokenInvoiceId = obj["invoice_id"]?.Value<string>();
                    var tokenOrderId = obj["order_id"]?.Value<string>();
                    if (MatchesReferences(invoiceId, orderId, tokenInvoiceId, tokenOrderId)) return obj;
                }
                foreach (var property in obj.Properties())
                {
                    var match = FindPaymentToken(property.Value, invoiceId, orderId);
                    if (match != null) return match;
                }
            }
            else if (token.Type == JTokenType.Array)
            {
                foreach (var item in token.Children())
                {
                    var match = FindPaymentToken(item, invoiceId, orderId);
                    if (match != null) return match;
                }
            }
            return null;
        }

        /// <summary>Matches a legacy single reference or a compatible pair without accepting a contradictory identifier.</summary>
        /// <param name="invoiceId">Optional persisted provider invoice ID, never logged.</param>
        /// <param name="orderId">Optional persisted local merchant order ID, case-sensitive.</param>
        /// <param name="observedInvoice">Optional provider invoice ID on one candidate.</param>
        /// <param name="observedOrder">Optional local order ID echoed by the same provider candidate.</param>
        /// <returns>True for at least one comparable identifier and no conflicting identifier; not proof of payment.</returns>
        /// <remarks>Uses the same invoice and merchant key casing as settlement. Missing identifiers do not match each other.</remarks>
        /// <example><code>MatchesReferences("i", "o", "i", "other"); // false</code></example>
        private static bool MatchesReferences(string? invoiceId, string? orderId, string? observedInvoice, string? observedOrder)
        {
            var checkInvoice = !string.IsNullOrWhiteSpace(invoiceId) && !string.IsNullOrWhiteSpace(observedInvoice);
            var checkOrder = !string.IsNullOrWhiteSpace(orderId) && !string.IsNullOrWhiteSpace(observedOrder);
            return (checkInvoice || checkOrder)
                && (!checkInvoice || string.Equals(invoiceId, observedInvoice, StringComparison.OrdinalIgnoreCase))
                && (!checkOrder || string.Equals(orderId, observedOrder, StringComparison.Ordinal));
        }
    }
}

namespace Adminbot.Domain
{
    /// <summary>Result of converting an Iranian toman amount into NOWPayments price currency using a canonical IRT rate.</summary>
    public class NowPaymentsPriceConversionResult
    {
        /// <summary>Converted crypto price amount rounded to six decimals.</summary>
        public decimal PriceAmount { get; set; }

        /// <summary>Canonical IRT-per-USDT exchange rate applied.</summary>
        public long UsdtIrtPrice { get; set; }

        /// <summary>Origin label of the exchange rate (live feed or <c>config:fallback</c>).</summary>
        public string? PriceSource { get; set; }

        /// <summary>Original unit reported by the source before canonical normalization.</summary>
        public string? SourceUnit { get; set; }

        /// <summary>Canonical normalized unit, always <c>IRT</c>.</summary>
        public string PriceUnit { get; set; } = "IRT";

        /// <summary>True when the configured fallback rate was used instead of a live quote.</summary>
        public bool UsedFallbackPrice { get; set; }

        /// <summary>Compatibility diagnostic only; canonical conversions are always IRT, so this is always false.</summary>
        public bool PriceIsRial { get; set; }
    }

    /// <summary>Fail-closed financial error raised before a create request when no canonical live quote or valid fallback exists.</summary>
    public sealed class NowPaymentsRateUnavailableException : InvalidOperationException
    {
        /// <summary>Creates the standard fail-closed rate-unavailable exception.</summary>
        public NowPaymentsRateUnavailableException()
            : base("The crypto exchange rate is temporarily unavailable. No payment request was created.")
        {
        }
    }

    /// <summary>NOWPayments payment status constants and settlement status predicates.</summary>
    public static class NowPaymentsStatuses
    {
        /// <summary>Waiting for customer cryptocurrency transfer.</summary>
        public const string Waiting = "waiting";

        /// <summary>Transaction seen on chain and awaiting confirmations.</summary>
        public const string Confirming = "confirming";

        /// <summary>Transaction confirmed on chain.</summary>
        public const string Confirmed = "confirmed";

        /// <summary>Funds being forwarded to merchant payout wallet.</summary>
        public const string Sending = "sending";

        /// <summary>Customer transferred less than the required amount; never full settlement.</summary>
        public const string PartiallyPaid = "partially_paid";

        /// <summary>Payment fully settled by NOWPayments.</summary>
        public const string Finished = "finished";

        /// <summary>Payment failed.</summary>
        public const string Failed = "failed";

        /// <summary>Payment refunded.</summary>
        public const string Refunded = "refunded";

        /// <summary>Payment expired before funds arrived.</summary>
        public const string Expired = "expired";

        /// <summary>Determines whether a NOWPayments status is accepted as paid for full local settlement.</summary>
        /// <param name="status">Raw provider status string returned by NOWPayments IPN or status APIs.</param>
        /// <returns><c>true</c> for <c>finished</c>, <c>confirmed</c>, or <c>sending</c>; otherwise <c>false</c>.</returns>
        public static bool IsPaid(string? status) => NowPaymentsVerificationPolicy.IsPaidStatus(status);

        /// <summary>Checks whether a NOWPayments status equals <c>partially_paid</c>.</summary>
        /// <param name="status">Raw provider status string.</param>
        /// <returns><c>true</c> only for <c>partially_paid</c>.</returns>
        public static bool IsPartiallyPaid(string? status) => NowPaymentsVerificationPolicy.IsPartiallyPaidStatus(status);

        /// <summary>Checks whether a NOWPayments status is a terminal non-paid failure.</summary>
        /// <param name="status">Raw provider status string.</param>
        /// <returns><c>true</c> for <c>failed</c>, <c>refunded</c>, or <c>expired</c>.</returns>
        public static bool IsFinalFailure(string? status) => NowPaymentsVerificationPolicy.IsFinalFailureStatus(status);
    }

    /// <summary>Verifies NOWPayments <c>x-nowpayments-sig</c> HMAC-SHA512 webhook signatures over sorted JSON keys.</summary>
    public static class NowPaymentsIpnSignature
    {
        /// <summary>Validates a NOWPayments IPN signature using recursive key sorting and constant-time comparison.</summary>
        /// <param name="requestBody">Raw JSON body received on <c>/nowpayments-ipn</c>.</param>
        /// <param name="receivedSignature">Hexadecimal HMAC-SHA512 value from <c>x-nowpayments-sig</c>.</param>
        /// <param name="secret">Configured IPN secret key; never logged.</param>
        /// <returns><c>true</c> only when the signature matches exactly.</returns>
        public static bool Verify(string? requestBody, string? receivedSignature, string? secret)
        {
            if (string.IsNullOrWhiteSpace(requestBody) ||
                string.IsNullOrWhiteSpace(receivedSignature) ||
                string.IsNullOrWhiteSpace(secret))
            {
                return false;
            }

            var sortedJson = JsonConvert.SerializeObject(SortToken(JToken.Parse(requestBody)), Formatting.None);
            using var hmac = new HMACSHA512(Encoding.UTF8.GetBytes(secret.Trim()));
            var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(sortedJson));
            var computed = Convert.ToHexString(hash).ToLowerInvariant();
            var received = receivedSignature.Trim().ToLowerInvariant();

            var computedBytes = Encoding.UTF8.GetBytes(computed);
            var receivedBytes = Encoding.UTF8.GetBytes(received);

            return computedBytes.Length == receivedBytes.Length &&
                   CryptographicOperations.FixedTimeEquals(computedBytes, receivedBytes);
        }

        /// <summary>Builds the canonical JSON tree expected by the NOWPayments signature verifier.</summary>
        /// <param name="token">Required parsed notification subtree. Do not log the payload.</param>
        /// <returns>A detached deep copy with object keys ordered ordinally and array order retained.</returns>
        /// <remarks>Does not change the parsed notification. Only the verifier determines whether the signature is valid.</remarks>
        /// <example><code>var canonical = SortToken(document).ToString(Formatting.None);</code></example>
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

    /// <summary>Legacy-compatible JSON snapshot persisted in <c>SwapinoPaymentInfo.Result</c>.</summary>
    public class NowPaymentsPaymentRecordData
    {
        /// <summary>Local order id.</summary>
        public string? OrderId { get; set; }

        /// <summary>NOWPayments invoice id.</summary>
        public string? InvoiceId { get; set; }

        /// <summary>NOWPayments hosted invoice URL.</summary>
        public string? InvoiceUrl { get; set; }

        /// <summary>NOWPayments payment id.</summary>
        public string? PaymentId { get; set; }

        /// <summary>Optional parent payment id for split/child payments.</summary>
        public string? ParentPaymentId { get; set; }

        /// <summary>Latest provider payment status.</summary>
        public string? PaymentStatus { get; set; }

        /// <summary>Crypto deposit address.</summary>
        public string? PayAddress { get; set; }

        /// <summary>Customer pay currency.</summary>
        public string? PayCurrency { get; set; }

        /// <summary>Quoted invoice price currency.</summary>
        public string? PriceCurrency { get; set; }

        /// <summary>NOWPayments purchase id.</summary>
        public string? PurchaseId { get; set; }

        /// <summary>Inbound blockchain transaction hash.</summary>
        public string? PayinHash { get; set; }

        /// <summary>Outbound merchant payout transaction hash.</summary>
        public string? PayoutHash { get; set; }

        /// <summary>Merchant settlement currency.</summary>
        public string? OutcomeCurrency { get; set; }

        /// <summary>Quoted invoice price amount.</summary>
        public decimal PriceAmount { get; set; }

        /// <summary>Required transfer amount in <see cref="PayCurrency"/>.</summary>
        public decimal PayAmount { get; set; }

        /// <summary>Amount received reported on creation/status.</summary>
        public decimal AmountReceived { get; set; }

        /// <summary>Actual crypto amount transferred by the customer.</summary>
        public decimal ActuallyPaid { get; set; }

        /// <summary>Fiat equivalent of <see cref="ActuallyPaid"/>.</summary>
        public decimal ActuallyPaidAtFiat { get; set; }

        /// <summary>Merchant outcome amount.</summary>
        public decimal OutcomeAmount { get; set; }

        /// <summary>Canonical USDT/IRT price recorded at creation.</summary>
        public long UsdtIrtPrice { get; set; }

        /// <summary>Exchange-rate source recorded at creation.</summary>
        public string? PriceSource { get; set; }

        /// <summary>Whether fallback exchange rate was used.</summary>
        public bool UsedFallbackPrice { get; set; }

        /// <summary>Compatibility diagnostic flag; false for canonical IRT conversions.</summary>
        public bool PriceIsRial { get; set; }

        /// <summary>Provider creation timestamp.</summary>
        public DateTime? CreatedAt { get; set; }

        /// <summary>Provider update timestamp.</summary>
        public DateTime? UpdatedAt { get; set; }

        /// <summary>Provider quote validity timestamp.</summary>
        public DateTime? ValidUntil { get; set; }

        /// <summary>Provider expiration estimate timestamp.</summary>
        public DateTime? ExpirationEstimateDate { get; set; }

        /// <summary>Builds a snapshot from a direct payment-creation response.</summary>
        /// <param name="response">Provider payment-creation response.</param>
        /// <returns>Initialized record data.</returns>
        public static NowPaymentsPaymentRecordData FromPaymentResponse(NowPaymentsPaymentResponse response)
        {
            var data = new NowPaymentsPaymentRecordData();
            data.Apply(response);
            return data;
        }

        /// <summary>Builds a snapshot from an invoice-creation response.</summary>
        /// <param name="response">Provider invoice-creation response.</param>
        /// <returns>Initialized record data.</returns>
        public static NowPaymentsPaymentRecordData FromInvoiceResponse(NowPaymentsInvoiceResponse response) => new()
        {
            InvoiceId = response.id,
            InvoiceUrl = response.invoice_url,
            PriceAmount = response.price_amount,
            PriceCurrency = response.price_currency,
            OrderId = response.order_id,
            CreatedAt = response.created_at,
            UsdtIrtPrice = response.LocalUsdtIrtPrice,
            PriceSource = response.LocalPriceSource,
            UsedFallbackPrice = response.LocalUsedFallbackPrice,
            PriceIsRial = response.LocalPriceIsRial
        };

        /// <summary>Safely deserializes legacy JSON metadata from <c>SwapinoPaymentInfo.Result</c>.</summary>
        /// <param name="json">Stored JSON string, possibly null or legacy format.</param>
        /// <returns>Deserialized record data or an empty instance.</returns>
        public static NowPaymentsPaymentRecordData FromJson(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return new NowPaymentsPaymentRecordData();
            try
            {
                return JsonConvert.DeserializeObject<NowPaymentsPaymentRecordData>(json) ?? new NowPaymentsPaymentRecordData();
            }
            catch
            {
                return new NowPaymentsPaymentRecordData();
            }
        }

        /// <summary>Merges fields from a direct payment response without erasing previously known non-zero data.</summary>
        /// <param name="response">Provider payment response.</param>
        public void Apply(NowPaymentsPaymentResponse response)
        {
            PaymentId = response.payment_id ?? PaymentId;
            InvoiceId = response.invoice_id ?? InvoiceId;
            PaymentStatus = response.payment_status ?? PaymentStatus;
            PayAddress = response.pay_address ?? PayAddress;
            PriceAmount = response.price_amount == 0 ? PriceAmount : response.price_amount;
            PriceCurrency = response.price_currency ?? PriceCurrency;
            PayAmount = response.pay_amount == 0 ? PayAmount : response.pay_amount;
            AmountReceived = response.amount_received == 0 ? AmountReceived : response.amount_received;
            PayCurrency = response.pay_currency ?? PayCurrency;
            OrderId = response.order_id ?? OrderId;
            PurchaseId = response.purchase_id ?? PurchaseId;
            OutcomeAmount = response.outcome_amount == 0 ? OutcomeAmount : response.outcome_amount;
            OutcomeCurrency = response.outcome_currency ?? OutcomeCurrency;
            ValidUntil = response.valid_until ?? ValidUntil;
            ExpirationEstimateDate = response.expiration_estimate_date ?? ExpirationEstimateDate;
            CreatedAt = response.created_at ?? CreatedAt;
            UpdatedAt = response.updated_at ?? UpdatedAt;
            UsdtIrtPrice = response.LocalUsdtIrtPrice == 0 ? UsdtIrtPrice : response.LocalUsdtIrtPrice;
            PriceSource = response.LocalPriceSource ?? PriceSource;
            UsedFallbackPrice = response.LocalUsedFallbackPrice;
            PriceIsRial = response.LocalPriceIsRial;
        }

        /// <summary>Merges fields from a status API response without erasing previously known non-zero data.</summary>
        /// <param name="status">Provider status response.</param>
        public void Apply(NowPaymentsPaymentStatusResult status)
        {
            PaymentId = status.payment_id ?? PaymentId;
            InvoiceId = status.invoice_id ?? InvoiceId;
            PaymentStatus = status.payment_status ?? PaymentStatus;
            PayAddress = status.pay_address ?? PayAddress;
            PriceAmount = status.price_amount == 0 ? PriceAmount : status.price_amount;
            PriceCurrency = status.price_currency ?? PriceCurrency;
            PayAmount = status.pay_amount == 0 ? PayAmount : status.pay_amount;
            AmountReceived = status.amount_received == 0 ? AmountReceived : status.amount_received;
            ActuallyPaid = status.actually_paid == 0 ? ActuallyPaid : status.actually_paid;
            ActuallyPaidAtFiat = status.actually_paid_at_fiat == 0 ? ActuallyPaidAtFiat : status.actually_paid_at_fiat;
            PayCurrency = status.pay_currency ?? PayCurrency;
            OrderId = status.order_id ?? OrderId;
            PurchaseId = status.purchase_id ?? PurchaseId;
            OutcomeAmount = status.outcome_amount == 0 ? OutcomeAmount : status.outcome_amount;
            OutcomeCurrency = status.outcome_currency ?? OutcomeCurrency;
            PayinHash = status.payin_hash ?? PayinHash;
            PayoutHash = status.payout_hash ?? PayoutHash;
            CreatedAt = status.created_at ?? CreatedAt;
            UpdatedAt = status.updated_at ?? UpdatedAt;
        }

        /// <summary>Merges fields from a verified IPN payload without erasing previously known non-zero data.</summary>
        /// <param name="ipn">Verified IPN payload.</param>
        public void Apply(NowPaymentsIpn ipn)
        {
            PaymentId = ipn.payment_id ?? PaymentId;
            ParentPaymentId = ipn.parent_payment_id ?? ParentPaymentId;
            InvoiceId = ipn.invoice_id ?? InvoiceId;
            PaymentStatus = ipn.payment_status ?? PaymentStatus;
            PayAddress = ipn.pay_address ?? PayAddress;
            PriceAmount = ipn.price_amount == 0 ? PriceAmount : ipn.price_amount;
            PriceCurrency = ipn.price_currency ?? PriceCurrency;
            PayAmount = ipn.pay_amount == 0 ? PayAmount : ipn.pay_amount;
            ActuallyPaid = ipn.actually_paid == 0 ? ActuallyPaid : ipn.actually_paid;
            ActuallyPaidAtFiat = ipn.actually_paid_at_fiat == 0 ? ActuallyPaidAtFiat : ipn.actually_paid_at_fiat;
            PayCurrency = ipn.pay_currency ?? PayCurrency;
            OrderId = ipn.order_id ?? OrderId;
            PurchaseId = ipn.purchase_id ?? PurchaseId;
            OutcomeAmount = ipn.outcome_amount == 0 ? OutcomeAmount : ipn.outcome_amount;
            OutcomeCurrency = ipn.outcome_currency ?? OutcomeCurrency;
            PayinHash = ipn.payin_hash ?? PayinHash;
            PayoutHash = ipn.payout_hash ?? PayoutHash;
            CreatedAt = ipn.created_at ?? CreatedAt;
            UpdatedAt = ipn.updated_at ?? UpdatedAt;
        }

        /// <summary>Serializes this metadata snapshot to compact JSON.</summary>
        /// <returns>Compact JSON string.</returns>
        public string ToJson() => JsonConvert.SerializeObject(this, Formatting.None);
    }

    /// <summary>Request DTO for <c>POST /v1/invoice</c>.</summary>
    public class NowPaymentsCreateInvoiceRequest
    {
        /// <summary>Quoted invoice price amount.</summary>
        public decimal price_amount { get; set; }

        /// <summary>Quoted invoice price currency.</summary>
        public string? price_currency { get; set; }

        /// <summary>Optional customer pay currency.</summary>
        public string? pay_currency { get; set; }

        /// <summary>IPN webhook callback URL.</summary>
        public string? ipn_callback_url { get; set; }

        /// <summary>Unique local order id.</summary>
        public string? order_id { get; set; }

        /// <summary>Non-sensitive order description.</summary>
        public string? order_description { get; set; }

        /// <summary>Success return URL.</summary>
        public string? success_url { get; set; }

        /// <summary>Cancel return URL.</summary>
        public string? cancel_url { get; set; }

        /// <summary>Whether rate is fixed.</summary>
        public bool is_fixed_rate { get; set; }

        /// <summary>Whether provider fee is paid by the buyer.</summary>
        public bool is_fee_paid_by_user { get; set; }
    }

    /// <summary>Response DTO for <c>POST /v1/invoice</c>.</summary>
    public class NowPaymentsInvoiceResponse
    {
        /// <summary>Provider invoice id.</summary>
        public string? id { get; set; }

        /// <summary>Hosted payment page URL.</summary>
        public string? invoice_url { get; set; }

        /// <summary>Quoted invoice price amount.</summary>
        public decimal price_amount { get; set; }

        /// <summary>Quoted invoice price currency.</summary>
        public string? price_currency { get; set; }

        /// <summary>Local order id echoed by NOWPayments.</summary>
        public string? order_id { get; set; }

        /// <summary>Order description echoed by NOWPayments.</summary>
        public string? order_description { get; set; }

        /// <summary>Provider creation timestamp.</summary>
        public DateTime? created_at { get; set; }

        /// <summary>Local toman principal captured at creation.</summary>
        public long LocalTomanAmount { get; set; }

        /// <summary>Canonical USDT/IRT rate captured at creation.</summary>
        public long LocalUsdtIrtPrice { get; set; }

        /// <summary>Exchange-rate source label.</summary>
        public string? LocalPriceSource { get; set; }

        /// <summary>Whether fallback rate was applied.</summary>
        public bool LocalUsedFallbackPrice { get; set; }

        /// <summary>Compatibility diagnostic flag; always false for canonical IRT conversions.</summary>
        public bool LocalPriceIsRial { get; set; }
    }

    /// <summary>Request DTO for <c>POST /v1/payment</c>.</summary>
    public class NowPaymentsCreatePaymentRequest
    {
        /// <summary>Quoted price amount.</summary>
        public decimal price_amount { get; set; }

        /// <summary>Quoted price currency.</summary>
        public string? price_currency { get; set; }

        /// <summary>Crypto transfer currency.</summary>
        public string? pay_currency { get; set; }

        /// <summary>IPN callback URL.</summary>
        public string? ipn_callback_url { get; set; }

        /// <summary>Unique local order id.</summary>
        public string? order_id { get; set; }

        /// <summary>Non-sensitive order description.</summary>
        public string? order_description { get; set; }

        /// <summary>Whether rate is fixed.</summary>
        public bool is_fixed_rate { get; set; }

        /// <summary>Whether provider fee is paid by the buyer.</summary>
        public bool is_fee_paid_by_user { get; set; }
    }

    /// <summary>Response DTO for <c>POST /v1/payment</c> and base type for payment status responses.</summary>
    public class NowPaymentsPaymentResponse
    {
        /// <summary>Provider payment id.</summary>
        public string? payment_id { get; set; }

        /// <summary>Optional linked provider invoice id.</summary>
        public string? invoice_id { get; set; }

        /// <summary>Provider payment status.</summary>
        public string? payment_status { get; set; }

        /// <summary>Deposit address.</summary>
        public string? pay_address { get; set; }

        /// <summary>Quoted price amount.</summary>
        public decimal price_amount { get; set; }

        /// <summary>Quoted price currency.</summary>
        public string? price_currency { get; set; }

        /// <summary>Expected transfer amount in <see cref="pay_currency"/>.</summary>
        public decimal pay_amount { get; set; }

        /// <summary>Amount received so far.</summary>
        public decimal amount_received { get; set; }

        /// <summary>Customer crypto pay currency.</summary>
        public string? pay_currency { get; set; }

        /// <summary>Local order id.</summary>
        public string? order_id { get; set; }

        /// <summary>Order description.</summary>
        public string? order_description { get; set; }

        /// <summary>Provider purchase id.</summary>
        public string? purchase_id { get; set; }

        /// <summary>Merchant settlement amount.</summary>
        public decimal outcome_amount { get; set; }

        /// <summary>Merchant settlement currency.</summary>
        public string? outcome_currency { get; set; }

        /// <summary>Provider creation time.</summary>
        public DateTime? created_at { get; set; }

        /// <summary>Provider update time.</summary>
        public DateTime? updated_at { get; set; }

        /// <summary>Quote validity deadline.</summary>
        public DateTime? valid_until { get; set; }

        /// <summary>Expiration estimate.</summary>
        public DateTime? expiration_estimate_date { get; set; }

        /// <summary>Local toman principal captured at creation.</summary>
        public long LocalTomanAmount { get; set; }

        /// <summary>Canonical USDT/IRT rate captured at creation.</summary>
        public long LocalUsdtIrtPrice { get; set; }

        /// <summary>Exchange-rate source label.</summary>
        public string? LocalPriceSource { get; set; }

        /// <summary>Whether fallback rate was applied.</summary>
        public bool LocalUsedFallbackPrice { get; set; }

        /// <summary>Compatibility diagnostic flag; always false for canonical IRT conversions.</summary>
        public bool LocalPriceIsRial { get; set; }
    }

    /// <summary>Response DTO for <c>GET /v1/payment/{id}</c>.</summary>
    public class NowPaymentsPaymentStatusResult : NowPaymentsPaymentResponse
    {
        /// <summary>Actual crypto amount transferred by the customer.</summary>
        public decimal actually_paid { get; set; }

        /// <summary>Fiat equivalent of <see cref="actually_paid"/>.</summary>
        public decimal actually_paid_at_fiat { get; set; }

        /// <summary>Inbound blockchain transaction hash.</summary>
        public string? payin_hash { get; set; }

        /// <summary>Outbound payout transaction hash.</summary>
        public string? payout_hash { get; set; }
    }

    /// <summary>Webhook payload sent by NOWPayments to <c>/nowpayments-ipn</c>.</summary>
    public class NowPaymentsIpn
    {
        /// <summary>Provider payment id.</summary>
        public string? payment_id { get; set; }

        /// <summary>Optional parent payment id.</summary>
        public string? parent_payment_id { get; set; }

        /// <summary>Provider invoice id.</summary>
        public string? invoice_id { get; set; }

        /// <summary>Provider payment status.</summary>
        public string? payment_status { get; set; }

        /// <summary>Deposit address.</summary>
        public string? pay_address { get; set; }

        /// <summary>Optional memo/tag extra id.</summary>
        public string? payin_extra_id { get; set; }

        /// <summary>Quoted invoice price amount.</summary>
        public decimal price_amount { get; set; }

        /// <summary>Quoted invoice price currency.</summary>
        public string? price_currency { get; set; }

        /// <summary>Expected crypto transfer amount.</summary>
        public decimal pay_amount { get; set; }

        /// <summary>Actual crypto amount transferred.</summary>
        public decimal actually_paid { get; set; }

        /// <summary>Fiat equivalent of <see cref="actually_paid"/>.</summary>
        public decimal actually_paid_at_fiat { get; set; }

        /// <summary>Customer crypto pay currency.</summary>
        public string? pay_currency { get; set; }

        /// <summary>Local order id.</summary>
        public string? order_id { get; set; }

        /// <summary>Order description.</summary>
        public string? order_description { get; set; }

        /// <summary>Provider purchase id.</summary>
        public string? purchase_id { get; set; }

        /// <summary>Merchant settlement amount.</summary>
        public decimal outcome_amount { get; set; }

        /// <summary>Merchant settlement currency.</summary>
        public string? outcome_currency { get; set; }

        /// <summary>Outbound payout transaction hash.</summary>
        public string? payout_hash { get; set; }

        /// <summary>Inbound blockchain transaction hash.</summary>
        public string? payin_hash { get; set; }

        /// <summary>Provider creation time.</summary>
        public DateTime? created_at { get; set; }

        /// <summary>Provider update time.</summary>
        public DateTime? updated_at { get; set; }

        /// <summary>Optional burning percentage.</summary>
        public string? burning_percent { get; set; }

        /// <summary>Optional notification type.</summary>
        public string? type { get; set; }

        /// <summary>Optional extra ids list.</summary>
        public List<string>? payment_extra_ids { get; set; }
    }

    /// <summary>Response DTO for <c>GET /v1/status</c>.</summary>
    public class NowPaymentsStatusResult
    {
        /// <summary>Provider status message.</summary>
        public string? message { get; set; }
    }

    /// <summary>Response DTO for <c>GET /v1/currencies</c>.</summary>
    public class NowPaymentsCurrenciesResult
    {
        /// <summary>Raw currency codes collection.</summary>
        public ICollection<string>? currencies { get; set; }

        /// <summary>Alias for <see cref="currencies"/>.</summary>
        [JsonIgnore]
        public ICollection<string>? Currencies => currencies;
    }

    /// <summary>Response DTO for <c>GET /v1/min-amount</c>.</summary>
    public class NowPaymentsMinAmountResult
    {
        /// <summary>Minimum source amount.</summary>
        public decimal min_amount { get; set; }

        /// <summary>Fiat equivalent of the minimum amount.</summary>
        public decimal fiat_equivalent { get; set; }

        /// <summary>Additional unknown JSON fields.</summary>
        [JsonExtensionData]
        public IDictionary<string, JToken>? Data { get; set; }

        /// <summary>Alias for <see cref="min_amount"/>.</summary>
        [JsonIgnore]
        public decimal MinAmount => min_amount;

        /// <summary>Alias for <see cref="fiat_equivalent"/>.</summary>
        [JsonIgnore]
        public decimal FiatEquivalent => fiat_equivalent;
    }

    /// <summary>Response DTO for <c>GET /v1/estimate</c>.</summary>
    public class NowPaymentsEstimateResult
    {
        /// <summary>Estimated target amount.</summary>
        public decimal estimated_amount { get; set; }

        /// <summary>Source currency code.</summary>
        public string? currency_from { get; set; }

        /// <summary>Target currency code.</summary>
        public string? currency_to { get; set; }
    }

    /// <summary>Exception raised when NOWPayments returns an unsuccessful or unusable HTTP response.</summary>
    public class NowPaymentsApiException : Exception
    {
        /// <summary>HTTP verb used for the failed request.</summary>
        public string RequestMethod { get; }

        /// <summary>Request URI without API key or JWT.</summary>
        public string RequestUri { get; }

        /// <summary>HTTP status code returned by NOWPayments.</summary>
        public int StatusCode { get; }

        /// <summary>Raw provider response body for protected diagnostics.</summary>
        public string ResponseBody { get; }

        /// <summary>Optional protected request data. Do not log; it may contain a private callback URL.</summary>
        public string? RequestBody { get; }

        /// <summary>Preserves structured diagnostics without rendering URLs, order identity or payloads in logs.</summary>
        /// <param name="requestMethod">HTTP verb.</param>
        /// <param name="requestUri">Target URI.</param>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="responseBody">Response body text.</param>
        /// <param name="requestBody">Optional protected request body, never raw authentication credentials.</param>
        /// <remarks>Only the HTTP status is safe to include in generic exception messages. Raw fields are for restricted diagnostics.</remarks>
        public NowPaymentsApiException(string requestMethod, string requestUri, int statusCode, string responseBody, string? requestBody = null)
            : base($"NOWPayments API request failed with status {statusCode}.")
        {
            RequestMethod = requestMethod;
            RequestUri = requestUri;
            StatusCode = statusCode;
            ResponseBody = responseBody;
            RequestBody = requestBody;
        }
    }
}
