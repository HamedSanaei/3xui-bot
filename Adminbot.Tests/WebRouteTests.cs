using System.Net;
using System.Text;
using Adminbot.Application.Payments;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

/// <summary>Exercises the published payment routes through a real loopback server with no providers or stores.</summary>
/// <remarks>Complements signed settlement tests. Never runs Telegram, calls a gateway or opens a production layout.</remarks>
public sealed class WebRouteTests
{
    /// <summary>Existing invoice callbacks must survive the host move, including exact AtlasPay bytes and both order spellings.</summary>
    /// <returns>Completion after all HTTP status mappings and the absence of extra dispatches are verified.</returns>
    /// <remarks>Use an ephemeral loopback port and disable redirects and proxies so no request can leave this machine.</remarks>
    [Fact]
    public async Task Legacy_routes_dispatch_once_preserving_query_evidence_and_public_status_codes()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddControllers().AddApplicationPart(typeof(PaymentController).Assembly);
        var recorder = new Recorder();
        builder.Services.AddSingleton<IPaymentCallback<TetraminatorTrigger>>(recorder);
        builder.Services.AddSingleton<IPaymentCallback<UniquePayTrigger>>(recorder);
        builder.Services.AddSingleton<IPaymentCallback<AtlasPayEvidence>>(recorder);
        builder.Services.AddSingleton<IPaymentCallback<HooshPayEvidence>>(recorder);
        builder.Services.AddSingleton<IPaymentCallback<NowPaymentsEvidence>>(recorder);
        await using var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        {
            BaseAddress = new Uri(Assert.Single(app.Urls)),
            Timeout = TimeSpan.FromSeconds(15)
        };
        foreach (var route in new[] { "/nowpayments-ipn", "/hooshpay-ipn" })
        {
            using var probe = await client.GetAsync(route);
            Assert.Equal(HttpStatusCode.OK, probe.StatusCode);
            Assert.Contains("online", await probe.Content.ReadAsStringAsync());
        }
        Assert.Empty(recorder.History);

        recorder.Next = CallbackDisposition.Pending;
        using var pending = await client.GetAsync("/tetraminator-callback?order_id=one&orderId=two");
        Assert.Equal(HttpStatusCode.Accepted, pending.StatusCode);
        var tetra = Assert.IsType<TetraminatorTrigger>(Assert.Single(recorder.History));
        Assert.Equal("one", tetra.OrderId);
        Assert.Equal("two", tetra.LegacyOrderId);

        recorder.Next = CallbackDisposition.Unknown;
        using var unknown = await client.GetAsync("/uniquepay-return?hashId=saved");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.False(Assert.IsType<UniquePayTrigger>(recorder.History.Last()).ProviderCallback);

        recorder.Next = CallbackDisposition.Conflict;
        using var conflict = await client.PostAsync("/uniquepay-callback?hashId=saved", new StringContent("forged=true"));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var unique = Assert.IsType<UniquePayTrigger>(recorder.History.Last());
        Assert.True(unique.ProviderCallback);
        Assert.Equal("saved", unique.HashId);

        // The byte-based verifier must observe the original BOM, whitespace and encoding at the limit.
        var bytes = new byte[16 * 1024];
        Encoding.UTF8.GetPreamble().CopyTo(bytes, 0);
        bytes[^1] = 32;
        recorder.Next = CallbackDisposition.Received;
        using var payload = new ByteArrayContent(bytes);
        payload.Headers.Add("X-Webhook-Signature", "opaque");
        using var accepted = await client.PostAsync("/atlaspay-webhook", payload);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var atlas = Assert.IsType<AtlasPayEvidence>(recorder.History.Last());
        Assert.Equal(bytes, atlas.Bytes.ToArray());
        Assert.Equal("opaque", atlas.Signature);
        using var oversized = await client.PostAsync("/atlaspay-webhook", new ByteArrayContent(new byte[bytes.Length + 1]));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
        Assert.Equal(4, recorder.History.Count);

        recorder.Next = CallbackDisposition.Invalid;
        using var invoice = new StringContent("  {} ");
        invoice.Headers.Add("X-HooshPay-Signature", "private");
        using var invalid = await client.PostAsync("/hooshpay-ipn", invoice);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var signed = Assert.IsType<HooshPayEvidence>(recorder.History.Last());
        Assert.Equal("  {} ", signed.Body);
        Assert.Equal("private", signed.Signature);
        Assert.DoesNotContain("private", signed.ToString());

        recorder.Next = CallbackDisposition.Unauthenticated;
        using var rejected = await client.PostAsync("/nowpayments-ipn", new StringContent("bad"));
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.Null(Assert.IsType<NowPaymentsEvidence>(recorder.History.Last()).Signature);
        recorder.Next = CallbackDisposition.Unavailable;
        using var retry = await client.GetAsync("/tetraminator-callback?orderId=legacy");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, retry.StatusCode);
        Assert.Equal(7, recorder.History.Count);
        await app.StopAsync();
    }

    /// <summary>Records synthetic inputs instead of performing any financial effects.</summary>
    private sealed class Recorder : IPaymentCallback<object>
    {
        /// <summary>Desired result of the next sequential request.</summary>
        public CallbackDisposition Next { get; set; }

        /// <summary>Evidence for this isolated test, never serialized into the response or logs.</summary>
        public List<object> History { get; } = [];

        /// <summary>Records exactly one invocation and returns the requested disposition.</summary>
        /// <param name="signal">Synthetic provider signal bound by the real Web adapter.</param>
        /// <param name="cancellationToken">Loopback request lifetime; the response is immediate.</param>
        /// <returns>Completed public result without any payment detail.</returns>
        /// <remarks>Requests here are deliberately sequential; no shared store is involved.</remarks>
        public Task<CallbackReply> HandleAsync(object signal, CancellationToken cancellationToken)
        {
            History.Add(signal);
            return Task.FromResult(new CallbackReply(Next, new { status = true }));
        }
    }
}
