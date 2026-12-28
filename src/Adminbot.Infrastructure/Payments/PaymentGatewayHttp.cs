using System.Net;

namespace Adminbot.Infrastructure.Payments;

/// <summary>Result of a single payment-gateway HTTP exchange after bounded policy enforcement.</summary>
/// <param name="StatusCode">Numeric HTTP status code returned by the provider.</param>
/// <param name="ReasonPhrase">Optional HTTP reason phrase.</param>
/// <param name="IsSuccessStatusCode">Whether the provider returned HTTP 2xx.</param>
/// <param name="Body">Buffered response body text, never logged with credentials.</param>
public readonly record struct PaymentHttpResponse(
    int StatusCode,
    string? ReasonPhrase,
    bool IsSuccessStatusCode,
    string Body);

/// <summary>Shared payment-gateway HTTP execution engine that separates non-retried writes from retryable reads.</summary>
/// <remarks>
/// Invoice-creation and verification POST requests must pass <c>allowRetry: false</c> so an ambiguous network error,
/// timeout, 5xx, or redirect can never silently submit a second invoice. Internally created HTTP clients disable
/// automatic redirect following to prevent redirect-induced POST replays.
/// </remarks>
public static class PaymentGatewayHttp
{
    /// <summary>Creates a production <see cref="HttpClient"/> that does not automatically follow redirects.</summary>
    /// <returns>An owned client safe against redirect-induced replay of non-idempotent payment POSTs.</returns>
    public static HttpClient CreateNonRedirectingClient() =>
        new(new HttpClientHandler { AllowAutoRedirect = false });

    /// <summary>Identifies HTTP status codes safe to retry for read-only payment inquiries.</summary>
    /// <param name="statusCode">Provider HTTP status.</param>
    /// <param name="includeRequestTimeout">Whether HTTP 408 is considered retryable for this provider.</param>
    /// <returns><c>true</c> for transient rate-limit, timeout, and server statuses; otherwise <c>false</c>.</returns>
    public static bool IsTransientStatus(HttpStatusCode statusCode, bool includeRequestTimeout = true) =>
        (includeRequestTimeout && statusCode == HttpStatusCode.RequestTimeout) ||
        statusCode == HttpStatusCode.TooManyRequests ||
        (int)statusCode >= 500;

    /// <summary>Identifies transport failures safe to retry for read-only inquiries while respecting caller cancellation.</summary>
    /// <param name="exception">Exception raised by <see cref="HttpClient.SendAsync(HttpRequestMessage, HttpCompletionOption, CancellationToken)"/>.</param>
    /// <param name="callerToken">Original caller cancellation token.</param>
    /// <returns><c>true</c> for <see cref="HttpRequestException"/> or per-attempt timeout; <c>false</c> on caller cancellation.</returns>
    public static bool IsTransientTransportException(Exception exception, CancellationToken callerToken) =>
        exception is HttpRequestException ||
        (exception is OperationCanceledException && !callerToken.IsCancellationRequested);

    /// <summary>Executes one logical gateway request with bounded retries strictly restricted to read-only inquiries.</summary>
    /// <param name="httpClient">Caller-owned HTTP transport; injected test handlers remain honored.</param>
    /// <param name="buildRequest">Factory that creates a fresh disposable <see cref="HttpRequestMessage"/> per attempt.</param>
    /// <param name="allowRetry">Must be <c>false</c> for all invoice-creation and mutating calls; <c>true</c> only for read-only inquiries.</param>
    /// <param name="maxRetryCount">Additional attempts allowed when <paramref name="allowRetry"/> is true.</param>
    /// <param name="timeout">Per-attempt timeout duration, or null to rely on the client/caller token.</param>
    /// <param name="isTransientStatus">Predicate determining whether a non-2xx status may trigger a read-only retry.</param>
    /// <param name="retryDelay">Backoff delay function receiving the 1-based failed attempt number.</param>
    /// <param name="measureOperation">Optional host latency instrumentation hook spanning the logical gateway await.</param>
    /// <param name="cancellationToken">Caller cancellation token covering requests and retry delays.</param>
    /// <returns>The buffered response from the winning attempt, or the final non-success response once attempts exhaust.</returns>
    /// <remarks>
    /// Never logs request headers, API keys, bearer tokens, or response payloads. Transport exceptions propagate after
    /// exhausting permitted attempts so each provider adapter can preserve its exact typed exception contract.
    /// </remarks>
    public static async Task<PaymentHttpResponse> SendAsync(
        HttpClient httpClient,
        Func<HttpRequestMessage> buildRequest,
        bool allowRetry,
        int maxRetryCount,
        TimeSpan? timeout,
        Func<HttpStatusCode, bool> isTransientStatus,
        Func<int, TimeSpan> retryDelay,
        Func<IDisposable?>? measureOperation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(buildRequest);
        ArgumentNullException.ThrowIfNull(isTransientStatus);
        ArgumentNullException.ThrowIfNull(retryDelay);

        using var measurement = measureOperation?.Invoke();
        var maxAttempts = allowRetry ? Math.Max(1, maxRetryCount + 1) : 1;

        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var request = buildRequest();
            using var timeoutCts = timeout.HasValue
                ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
                : null;
            if (timeout.HasValue)
                timeoutCts!.CancelAfter(timeout.Value);
            var effectiveToken = timeoutCts?.Token ?? cancellationToken;

            try
            {
                using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, effectiveToken);
                var body = await response.Content.ReadAsStringAsync(effectiveToken);
                if (response.IsSuccessStatusCode || !allowRetry || !isTransientStatus(response.StatusCode) || attempt >= maxAttempts)
                {
                    return new PaymentHttpResponse(
                        (int)response.StatusCode,
                        response.ReasonPhrase,
                        response.IsSuccessStatusCode,
                        body);
                }
            }
            catch (Exception ex) when (allowRetry && IsTransientTransportException(ex, cancellationToken) && attempt < maxAttempts)
            {
                // Bounded retry for read-only inquiries only; non-idempotent create calls never enter this catch.
            }

            await Task.Delay(retryDelay(attempt), cancellationToken);
        }
    }
}
