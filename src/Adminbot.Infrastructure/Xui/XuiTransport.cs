using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;

namespace Adminbot.Infrastructure.Xui;

/// <summary>Executes one panel operation using the host's immutable timing settings.</summary>
/// <param name="timeoutSeconds">Configured per-attempt timeout in seconds. Nonpositive values select 60 seconds.</param>
/// <param name="retryCount">Additional transient read attempts. Negative values select three.</param>
/// <param name="baseDelayMs">Initial read backoff in milliseconds. Nonpositive values select 1500 ms.</param>
/// <param name="maxDelayMs">Read backoff ceiling in milliseconds. Nonpositive values select 12000 ms.</param>
/// <param name="foregroundBudget">Positive overall interactive read duration, capped by the host at 15 seconds.</param>
/// <remarks>No bot state is shared. Each operation supplies the selected panel's private endpoint and credentials.</remarks>
/// <example><code>var transport = new XuiTransport(60, 3, 1500, 12000, TimeSpan.FromSeconds(12));</code></example>
public sealed class XuiTransport(int timeoutSeconds, int retryCount, int baseDelayMs, int maxDelayMs, TimeSpan foregroundBudget)
{
    /// <summary>Submits a cookie-authenticated legacy client change exactly once.</summary>
    /// <param name="url">Required absolute panel endpoint selected by the legacy host.</param>
    /// <param name="session">Private cached session for this panel, without a cookie name.</param>
    /// <param name="body">Authorized inbound ID and private serialized client settings.</param>
    /// <param name="token">Optional caller cancellation. Legacy callers use the HTTP timeout.</param>
    /// <returns>True only for a successful HTTP status and positive panel acknowledgement. False does not authorize replay.</returns>
    /// <remarks>Retains the legacy JSON serializer and both cookie names. No cookies survive the request.</remarks>
    /// <exception cref="XuiV3ApiException">The acknowledgement is malformed.</exception>
    /// <exception cref="HttpRequestException">The outcome is unknown after a transport failure.</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled or the request timed out.</exception>
    /// <example><code>var applied = await XuiTransport.PostLegacyClientAsync(url, session, body);</code></example>
    public static async Task<bool> PostLegacyClientAsync(string url, string session, object body, CancellationToken token = default)
    {
        var uri = new Uri(url);
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        try
        {
            // Scope both legacy cookie aliases to the selected host, never to a redirect target.
            handler.CookieContainer.Add(uri, new Cookie("session", session) { Path = "/" });
            handler.CookieContainer.Add(uri, new Cookie("3x-ui", session) { Path = "/" });
            using var client = new HttpClient(handler);
            using var response = await client.PostAsJsonAsync(uri, body, token);
            return response.IsSuccessStatusCode &&
                XuiWire.ParseEnvelope<object>(await response.Content.ReadAsStringAsync(token)).Success;
        }
        catch (Exception ex) when (ex is HttpRequestException or CookieException)
        {
            throw new HttpRequestException("Legacy XUI client request failed.");
        }
    }

    /// <summary>Classifies endpoint semantics for both retry authorization and host latency accounting.</summary>
    /// <param name="method">Required verb of the actual outbound request.</param>
    /// <param name="path">Exact adapter route before adding a panel root or query. Never log it.</param>
    /// <returns>True for GET, HEAD and known read-only POSTs. Unknown commands are single-attempt writes.</returns>
    /// <remarks>Match complete paths so user-controlled suffixes cannot turn a write into a lookup.</remarks>
    /// <example><code>XuiTransport.IsRead(HttpMethod.Post, "/panel/api/clients/onlines");</code></example>
    public static bool IsRead(HttpMethod method, string path)
    {
        if (method == HttpMethod.Get || method == HttpMethod.Head) return true;
        if (method != HttpMethod.Post) return false;
        return path is "/getTwoFactorEnable" or "/panel/api/clients/onlines"
            or "/panel/api/clients/onlinesByNode" or "/panel/api/clients/lastOnline"
            or "/panel/api/clients/activeInbounds" or "/panel/setting/all" or "/panel/setting/defaultSettings"
            or "/panel/xray/" or "/panel/xray/warp/data" or "/panel/xray/nord/data"
            or "/panel/xray/nord/countries" or "/panel/xray/nord/servers"
            || path.Split('/') is ["", "panel", "api", "clients", "ips", { Length: > 0 }]
                or ["", "panel", "api", "server", "logs" or "xraylogs", { Length: > 0 }];
    }

    /// <summary>Combines the panel address, optional root and escaped query once.</summary>
    /// <param name="url">Required private absolute panel base URL from the resolved server.</param>
    /// <param name="root">Optional private panel prefix with or without slashes.</param>
    /// <param name="relativePath">Endpoint including already escaped path segments, or empty for root.</param>
    /// <param name="query">Optional unescaped filter values. Null values are omitted.</param>
    /// <returns>Private request URI that must never appear in diagnostics.</returns>
    /// <remarks>Preserves the legacy case-insensitive check for an already prefixed route.</remarks>
    /// <exception cref="InvalidOperationException">No server URL is configured.</exception>
    /// <exception cref="UriFormatException">The configured address is invalid.</exception>
    /// <example><code>var uri = XuiTransport.PanelUri(url, root, "/ws", null);</code></example>
    public static Uri PanelUri(string url, string? root, string relativePath, IDictionary<string, string>? query)
    {
        if (string.IsNullOrWhiteSpace(url))
            throw new InvalidOperationException("ServerInfo.Url is required.");
        var baseUrl = url.TrimEnd('/');
        var rootPath = (root ?? "").Trim('/');
        var path = string.IsNullOrWhiteSpace(relativePath) ? "/" : relativePath;
        if (!path.StartsWith("/"))
            path = "/" + path;

        if (!string.IsNullOrWhiteSpace(rootPath) &&
            !path.StartsWith("/" + rootPath + "/", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(path, "/" + rootPath, StringComparison.OrdinalIgnoreCase))
        {
            path = "/" + rootPath + path;
        }

        var queryString = query is not { Count: > 0 } ? "" : "?" + string.Join("&", query
            .Where(kv => kv.Value != null)
            .Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
        return new Uri(baseUrl + path + queryString);
    }

    /// <summary>Sends one logical request, permitting bounded retries only for safe reads.</summary>
    /// <typeparam name="T">Buffered text or bytes. Decode JSON only after this call returns.</typeparam>
    /// <param name="url">Required private URL for the selected panel.</param>
    /// <param name="root">Optional private root path.</param>
    /// <param name="method">Actual endpoint verb.</param>
    /// <param name="path">Unprefixed panel route. Path values must already be escaped.</param>
    /// <param name="query">Optional query parameters before encoding.</param>
    /// <param name="bearer">Private server token with optional Bearer prefix, or null for anonymous calls.</param>
    /// <param name="content">Optional factory creating a new disposable body for each permitted attempt.</param>
    /// <param name="read">Required buffer reader. Must never persist, log or forward secrets.</param>
    /// <param name="retryMode">Caller restriction. A write cannot opt into retries.</param>
    /// <param name="policy">Optional foreground budget for reads. Mutation hints always disable retries.</param>
    /// <param name="diagnose">Host sink receiving retry intent and safe numeric or fixed labels only.</param>
    /// <param name="cancellationToken">Host request or shutdown token covering attempts and backoff.</param>
    /// <param name="accept">Optional subscription format, without any account data.</param>
    /// <returns>Private buffered response. HTTP success alone does not establish a committed operation.</returns>
    /// <remarks>Each attempt owns its handler. Writes never follow redirects. An uncertain write requires
    /// read-only reconciliation by its original owner. No local financial or persistence work runs here.</remarks>
    /// <exception cref="XuiV3ApiException">Panel or proxy returned a non-success status.</exception>
    /// <exception cref="HttpRequestException">Transport failure with private details removed.</exception>
    /// <exception cref="OperationCanceledException">Caller cancellation or per-attempt timeout.</exception>
    /// <exception cref="XuiV3ForegroundReadTimeoutException">The shared foreground deadline expired.</exception>
    /// <example><code>var raw = await transport.SendAsync(url, root, HttpMethod.Get, "/panel/api/clients/list",
    /// null, token, null, (c, ct) => c.ReadAsStringAsync(ct), XuiV3RequestRetryMode.ReadOnly,
    /// XuiV3RequestExecutionPolicy.BackgroundRead, diagnostic, cancellationToken);</code></example>
    public async Task<T> SendAsync<T>(string url, string? root, HttpMethod method, string path,
        IDictionary<string, string>? query, string? bearer, Func<CancellationToken, Task<HttpContent?>>? content,
        Func<HttpContent, CancellationToken, Task<T>> read, XuiV3RequestRetryMode retryMode,
        XuiV3RequestExecutionPolicy policy, Action<bool, string> diagnose, CancellationToken cancellationToken,
        string? accept = null)
    {
        var uri = PanelUri(url, root, path, query);
        var isRead = IsRead(method, path);
        var allowRetry = isRead && retryMode == XuiV3RequestRetryMode.ReadOnly &&
            policy is XuiV3RequestExecutionPolicy.BackgroundRead or XuiV3RequestExecutionPolicy.ForegroundRead;
        var attempts = allowRetry ? 1L + (retryCount < 0 ? 3 : retryCount) : 1L;
        using var budget = isRead && policy == XuiV3RequestExecutionPolicy.ForegroundRead
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
        budget?.CancelAfter(foregroundBudget);
        var token = budget?.Token ?? cancellationToken;
        try
        {
            for (long attempt = 1; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    // A 307/308 can otherwise resend a committed POST outside the logical retry loop.
                    using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = method == HttpMethod.Get })
                    {
                        Timeout = TimeSpan.FromSeconds(timeoutSeconds > 0 ? timeoutSeconds : 60)
                    };
                    using var request = new HttpRequestMessage(method, uri)
                    {
                        Version = HttpVersion.Version11,
                        VersionPolicy = HttpVersionPolicy.RequestVersionExact
                    };
                    request.Headers.ConnectionClose = true;
                    if (accept != null) request.Headers.TryAddWithoutValidation("Accept", accept);
                    if (!string.IsNullOrWhiteSpace(bearer))
                    {
                        var value = bearer.Trim();
                        if (value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) value = value[7..];
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", value);
                    }
                    if (content != null) request.Content = await content(token);
                    using var response = await client.SendAsync(request, token);
                    if (!response.IsSuccessStatusCode)
                    {
                        // Only the duplicate hint may leave the wire boundary, never the proxy body.
                        var duplicate = path == "/panel/api/clients/add" &&
                            XuiWire.CouldIndicateExistingClient(await response.Content.ReadAsStringAsync(token));
                        throw new XuiV3ApiException((int)response.StatusCode, duplicate);
                    }
                    return await read(response.Content, token);
                }
                catch (Exception ex)
                {
                    var retry = attempt < attempts && IsTransientXuiTransportException(ex, token);
                    var status = ex is XuiV3ApiException api ? api.StatusCode : 0;
                    var mode = allowRetry ? XuiV3RequestRetryMode.ReadOnly : XuiV3RequestRetryMode.NoAutomaticRetry;
                    diagnose(retry, $"attempt={attempt}/{attempts}, status={status}, {BuildTransportDiagnostic(ex, mode)}");
                    if (!retry)
                    {
                        if (ex is XuiV3ApiException) throw;
                        if (ex is OperationCanceledException)
                            throw new TaskCanceledException("XUI request cancelled or timed out.", null, token);
                        // Transport errors can include the server name or even a rejected header value.
                        throw new HttpRequestException("XUI request failed before a usable response was received.");
                    }

                    var delay = Math.Min(maxDelayMs > 0 ? maxDelayMs : 12000,
                        (baseDelayMs > 0 ? baseDelayMs : 1500) * Math.Pow(2, attempt - 1));
                    await Task.Delay(TimeSpan.FromMilliseconds(delay), token);
                }
            }
        }
        catch (OperationCanceledException) when (budget?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            throw new XuiV3ForegroundReadTimeoutException(foregroundBudget);
        }
    }

    /// <summary>
    /// Detects transient network and TLS failures that can happen while the bot talks to the XUI v3 panel.
    /// </summary>
    /// <param name="exception">Exception thrown by an XUI v3 request or by a follow-up read after account creation.</param>
    /// <param name="cancellationToken">Cancellation token for the active operation; shutdown cancellations are ignored.</param>
    /// <returns>
    /// <c>true</c> for retryable transport failures such as timeout, DNS/socket failure, TLS bad record MAC, gateway
    /// failure, or connection reset; otherwise <c>false</c>.
    /// </returns>
    /// <remarks>
    /// 3x-ui 3.4.x panels can be slow after add-client operations. Treating these failures as transient prevents one
    /// failed panel read from escaping to Telegram polling and stopping an owned or tenant bot receiver.
    /// </remarks>
    /// <example><code>var transient = XuiTransport.IsTransientXuiTransportException(error, token);</code></example>
    public static bool IsTransientXuiTransportException(Exception? exception, CancellationToken cancellationToken = default)
    {
        if (exception == null || cancellationToken.IsCancellationRequested)
            return false;

        if (exception is TimeoutException or TaskCanceledException or OperationCanceledException)
            return true;

        if (exception is XuiV3ApiException apiException)
            return IsTransientXuiStatusCode(apiException.StatusCode);

        foreach (var current in FlattenExceptionChain(exception))
        {
            if (current is HttpRequestException or IOException or SocketException ||
                ContainsTransientXuiTransportMarker(current.Message)) return true;
        }
        return false;
    }

    /// <summary>
    /// Detects the OpenSSL TLS record-integrity failure observed on XUI add/update responses.
    /// </summary>
    /// <param name="exception">Root transport exception; nested IOException/OpenSSL exceptions are inspected.</param>
    /// <returns><c>true</c> when any nested message contains bad-record-MAC or equivalent decryption markers.</returns>
    /// <remarks>
    /// This classifier is diagnostic only. It never makes a mutation retryable. The transport already uses one new
    /// handler per attempt plus <c>Connection: close</c>, so the failed connection is disposed and the next independent
    /// request gets a fresh connection without replaying the current add/update mutation.
    /// </remarks>
    /// <example><code>if (XuiTransport.IsTlsRecordIntegrityFailure(ex)) markOutcomeAmbiguous();</code></example>
    public static bool IsTlsRecordIntegrityFailure(Exception exception)
    {
        return FlattenExceptionChain(exception).Any(current =>
        {
            var message = current.Message ?? string.Empty;
            return message.Contains("decryption failed", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("bad record mac", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("SSL_ERROR_SSL", StringComparison.OrdinalIgnoreCase) &&
                   message.Contains("decrypt", StringComparison.OrdinalIgnoreCase);
        });
    }

    /// <summary>Builds a sanitized transport-policy diagnostic for private failure logs.</summary>
    /// <param name="exception">Failed HTTP attempt exception.</param>
    /// <param name="retryMode">Replay policy controlling whether another logical attempt is permitted.</param>
    /// <returns>
    /// Protocol, reuse, handler-lifetime, retry-policy, and TLS-integrity labels without URL, token, body, or identity.
    /// </returns>
    /// <remarks>
    /// A TLS record failure occurs before an HTTP response version exists; other exceptions report not-captured.
    /// </remarks>
    private static string BuildTransportDiagnostic(Exception exception, XuiV3RequestRetryMode retryMode)
    {
        var tlsRecordIntegrityFailure = IsTlsRecordIntegrityFailure(exception);
        return string.Join(", ", new[]
        {
            "requestVersion=1.1",
            "versionPolicy=exact",
            "responseVersion=" + (tlsRecordIntegrityFailure ? "unavailable-before-http" : "not-captured"),
            "connectionReuse=false",
            "connectionClose=true",
            "handlerScope=single-attempt",
            "failedHandlerDisposed=true",
            "tlsRecordIntegrityFailure=" + tlsRecordIntegrityFailure.ToString().ToLowerInvariant(),
            "retryMode=" + retryMode
        });
    }

    /// <summary>
    /// Checks whether an HTTP status code represents a temporary panel or gateway failure.
    /// </summary>
    /// <param name="statusCode">Numeric HTTP status code returned by 3x-ui or the proxy in front of it.</param>
    /// <returns>
    /// <c>true</c> for HTTP 408, 429, 502, 503, 504, and Cloudflare 520-527 gateway failures; otherwise
    /// <c>false</c>. Business 4xx errors are intentionally excluded.
    /// </returns>
    private static bool IsTransientXuiStatusCode(int statusCode)
    {
        return statusCode == 408 ||
               statusCode == 429 ||
               statusCode == 502 ||
               statusCode == 503 ||
               statusCode == 504 ||
               statusCode is >= 520 and <= 527;
    }

    /// <summary>
    /// Looks for common transport error fragments emitted by .NET, OpenSSL, proxies, and Telegram-hosted Linux builds.
    /// </summary>
    /// <param name="message">Exception message from any level of the exception chain.</param>
    /// <returns><c>true</c> when the text describes a retryable transport failure.</returns>
    private static bool ContainsTransientXuiTransportMarker(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        return message.Contains("HttpClient.Timeout", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("request timed out", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("decryption failed", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("bad record mac", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("SSL_ERROR_SSL", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("connection reset", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("forcibly closed", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("broken pipe", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("No such host", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("Name or service not known", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("Bad Gateway", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("gateway timeout", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("service unavailable", StringComparison.OrdinalIgnoreCase);
    }


    /// <summary>
    /// Enumerates an exception and all nested inner exceptions from outermost to innermost.
    /// </summary>
    /// <param name="exception">Root exception caught from an XUI v3 request or Telegram update handler.</param>
    /// <returns>An enumerable containing the root exception followed by its inner exceptions.</returns>
    private static IEnumerable<Exception> FlattenExceptionChain(Exception exception)
    {
        for (var current = exception; current != null; current = current.InnerException)
            yield return current;
    }

}
