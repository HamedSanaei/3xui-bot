using Adminbot.Infrastructure.Xui;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using Xunit;

/// <summary>Exercises the real XUI adapter against a private, disposable loopback panel.</summary>
/// <remarks>Each test owns its server, request count and log. No production credentials or durable claims are used.</remarks>
public sealed class XuiPanelContractTests : IAsyncLifetime
{
    private readonly WebApplication panel;
    private readonly string log = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly IConfiguration configuration;
    private readonly ServerInfo server = new() { RootPath = "private-marker", ApiToken = "Bearer token-marker" };
    private RequestDelegate respond = context => context.Response.WriteAsync("{}");
    private int requests;

    /// <summary>Configures two additional read attempts so a silent write replay is observable.</summary>
    /// <remarks>Records every request, including redirects, before running the scenario response.</remarks>
    public XuiPanelContractTests()
    {
        configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["xuiV3TransientRetryCount"] = "2",
            ["xuiV3TransientRetryBaseDelayMs"] = "1",
            ["errorFileLogEnabled"] = "true",
            ["errorFileLogMinimumLevel"] = "Warning",
            ["errorFileLogFilePath"] = log
        }).Build();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        panel = builder.Build();
        panel.Run(context =>
        {
            Interlocked.Increment(ref requests);
            return respond(context);
        });
    }

    /// <summary>Starts the synthetic server on an OS-assigned port.</summary>
    /// <returns>Completes when the panel descriptor is ready for this test.</returns>
    public async Task InitializeAsync()
    {
        await panel.StartAsync();
        server.Url = panel.Urls.Single();
    }

    /// <summary>Releases the listener and removes only the per-test log.</summary>
    /// <returns>Completes after the local resources are released.</returns>
    public async Task DisposeAsync()
    {
        await panel.DisposeAsync();
        File.Delete(log);
    }

    /// <summary>Preserves the identity, memberships and optional traffic of both deployed detail formats.</summary>
    /// <param name="nested">True for wrapper-level traffic and membership, false for the original flat format.</param>
    /// <returns>Completes after verifying the authenticated, escaped request and detached client.</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Detail_reads_both_shapes(bool nested)
    {
        string? path = null, auth = null;
        respond = context =>
        {
            path = context.Request.Path;
            auth = context.Request.Headers.Authorization;
            var client = new { email = "a b", id = 12, uuid = "sample" };
            var traffic = new { up = 34 };
            object obj = nested
                ? new { client, inboundIds = new[] { 7, 7, -1 }, traffic }
                : new { client.email, client.id, client.uuid, inboundIds = new[] { 7 }, traffic };
            return context.Response.WriteAsJsonAsync(new { success = true, obj });
        };
        var result = await ApiServicev3.GetClientAsync(server, configuration, "a b");
        Assert.True(result.Success);
        Assert.NotNull(result.Obj);
        Assert.NotNull(result.Obj.Traffic);
        Assert.Equal("a b", result.Obj.Email);
        Assert.Equal(12, result.Obj.Id);
        Assert.Equal("sample", result.Obj.Uuid);
        Assert.Equal(7, Assert.Single(result.Obj.InboundIds));
        Assert.Equal(34, result.Obj.Traffic.Up);
        Assert.Equal("/private-marker/panel/api/clients/get/a%20b", path);
        Assert.Equal("Bearer token-marker", auth);
        Assert.Equal(1, requests);
    }

    /// <summary>Never treats missing identity or a broken nested client as a valid management target.</summary>
    /// <param name="payload">Synthetic detail object without a trustworthy identity.</param>
    /// <returns>Completes after confirming the read yielded no usable client.</returns>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"client\":null,\"email\":\"outer\"}")]
    [InlineData("{\"client\":{\"email\":\"x\"},\"inboundIds\":\"bad\"}")]
    [InlineData("{\"client\":{\"email\":\"x\"},\"inboundIds\":[{}]}")]
    public async Task Invalid_detail_fails_closed(string payload)
    {
        respond = context => context.Response.WriteAsync("{\"success\":true,\"obj\":" + payload + "}");
        var result = await ApiServicev3.GetClientAsync(server, configuration, "x");
        Assert.False(result.Success);
        Assert.Null(result.Obj);
        Assert.Equal(1, requests);
    }

    /// <summary>Distinguishes safe POST lookups from writes even with a generous retry budget.</summary>
    /// <param name="operation">Synthetic operation selector covering JSON, form and unknown writes.</param>
    /// <returns>Completes after verifying the number of wire requests and redacted diagnostic output.</returns>
    [Theory]
    [InlineData("adjust")]
    [InlineData("update")]
    [InlineData("form")]
    [InlineData("unknown")]
    [InlineData("lookup")]
    [InlineData("add")]
    [InlineData("redirect")]
    public async Task Only_reads_retry(string operation)
    {
        respond = context =>
        {
            if (operation == "lookup" && requests > 1)
                return context.Response.WriteAsync("{\"success\":true,\"obj\":[]}");
            if (operation == "redirect")
                context.Response.Redirect("/other", permanent: false, preserveMethod: true);
            else
                context.Response.StatusCode = 503;
            return context.Response.WriteAsync("response-marker");
        };
        if (operation == "lookup")
        {
            Assert.True((await ApiServicev3.GetOnlineClientsAsync(server, configuration)).Success);
            Assert.Equal(2, requests);
        }
        else
        {
            var failure = await Assert.ThrowsAsync<XuiV3ApiException>(() => operation switch
            {
                "adjust" => ApiServicev3.BulkAdjustClientsAsync(server, configuration, new { value = "body-marker" }),
                "update" => ApiServicev3.UpdateClientAsync(server, configuration, "email-marker", new() { Password = "body-marker" }),
                "form" => ApiServicev3.UpdateXrayConfigAsync(server, configuration, "body-marker"),
                "unknown" => ApiServicev3.SendAsync<JToken>(server, configuration, HttpMethod.Post, "/unknown",
                    executionPolicy: XuiV3RequestExecutionPolicy.ForegroundRead),
                _ => ApiServicev3.AddClientAsync(server, configuration, new() { Client = new() { Email = "email-marker" } })
            });
            Assert.Equal(operation == "redirect" ? 307 : 503, failure.StatusCode);
            Assert.Equal(1, requests);
            Assert.DoesNotContain("-marker", failure.ToString());
        }
        var diagnostic = await File.ReadAllTextAsync(log);
        Assert.Contains("attempt=", diagnostic);
        Assert.DoesNotContain("-marker", diagnostic);
        Assert.DoesNotContain("127.0.0.1", diagnostic);
    }

    /// <summary>A dropped connection or broken acknowledgement cannot authorize a second traffic reset.</summary>
    /// <param name="reply">A partial or invalid JSON response, or null to close the connection without a reply.</param>
    /// <returns>Completes after verifying a single write with no provider data in exception chains.</returns>
    [Theory]
    [InlineData(null)]
    [InlineData("{\"success\":true,\"obj\":\"private-marker")]
    [InlineData("{\"msg\":\"private-marker\"}")]
    [InlineData("{\"success\":false,\"success\":true}")]
    [InlineData("{\"success\":false,\"Success\":true}")]
    public async Task Ambiguous_reset_is_never_replayed(string? reply)
    {
        respond = context =>
        {
            if (reply != null) return context.Response.WriteAsync(reply);
            context.Abort();
            return Task.CompletedTask;
        };
        var error = await Record.ExceptionAsync(() => ApiServicev3.ResetClientTrafficAsync(server, configuration, "email-marker"));
        Assert.Equal(1, requests);
        if (reply == null) Assert.IsAssignableFrom<HttpRequestException>(error);
        else Assert.Equal(0, Assert.IsType<XuiV3ApiException>(error).StatusCode);
        Assert.DoesNotContain("-marker", error!.ToString());
    }

    /// <summary>Preserves the distinction between validation, duplicate hints, unknown failures and exact absence.</summary>
    /// <param name="message">Synthetic panel diagnostic, possibly including a private prefix.</param>
    /// <param name="expected">Only the fixed classification allowed outside the adapter.</param>
    /// <returns>Completes after one response with no leaked provider identifiers or automatic retry.</returns>
    [Theory]
    [InlineData("private-marker: empty payload", "empty payload")]
    [InlineData("timeout private-marker", "temporary failure")]
    [InlineData("Obtain (record not found)", "Obtain (record not found)")]
    [InlineData("private-marker: Obtain (record not found)", null)]
    public async Task Provider_messages_are_classified(string message, string? expected)
    {
        respond = context => context.Response.WriteAsJsonAsync(new { success = false, msg = message });
        var result = await ApiServicev3.GetClientAsync(server, configuration, "sample");
        Assert.False(result.Success);
        Assert.Equal(expected, result.Msg);
        Assert.Equal(1, requests);
    }

    /// <summary>Only a duplicate hint survives HTTP or JSON conflicts, never the body or a second create.</summary>
    /// <param name="status">Synthetic success, validation failure or conflict HTTP status.</param>
    /// <returns>Completes after one write and verification of the hint for read-only recovery.</returns>
    [Theory]
    [InlineData(200)]
    [InlineData(400)]
    [InlineData(409)]
    public async Task Duplicate_creation_preserves_only_the_probe_hint(int status)
    {
        respond = context =>
        {
            context.Response.StatusCode = status;
            return context.Response.WriteAsJsonAsync(new { success = false, msg = status == 409 ? "private-marker" : "already exists private-marker" });
        };
        var pending = ApiServicev3.AddClientAsync(server, configuration, new() { Client = new() { Email = "sample" } });
        if (status == 200)
        {
            var result = await pending;
            Assert.False(result.Success);
            Assert.True(result.PossibleDuplicate);
            Assert.Null(result.Msg);
        }
        else
        {
            var failure = await Assert.ThrowsAsync<XuiV3ApiException>(() => pending);
            Assert.True(failure.PossibleDuplicate);
            Assert.DoesNotContain("private-marker", failure.ToString());
        }
        Assert.Equal(1, requests);
    }

    /// <summary>Both legacy cookie names reach the selected panel, and a redirect cannot repeat a write.</summary>
    /// <param name="redirect">True to simulate a redirect after an accepted body.</param>
    /// <returns>Completes after the single legacy POST and the acknowledgement check.</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Legacy_writes_keep_cookie_scope(bool redirect)
    {
        var authenticated = false;
        respond = context =>
        {
            authenticated = context.Request.Cookies["session"] == "sample" && context.Request.Cookies["3x-ui"] == "sample";
            if (redirect) context.Response.Redirect("/other", false, true);
            return context.Response.WriteAsync("{\"success\":true}");
        };
        var result = await XuiTransport.PostLegacyClientAsync(server.Url + "/legacy", "sample", new { id = 1 });
        Assert.True(authenticated);
        Assert.Equal(!redirect, result);
        Assert.Equal(1, requests);
    }

    /// <summary>Links preserve order and casing without retaining malformed private JSON in exception chains.</summary>
    /// <remarks>Both supported envelopes describe the same owner-only configuration.</remarks>
    [Fact]
    public void Link_formats_and_errors_are_private()
    {
        const string array = "[\"sample://AbC\",\"sample://abc\"]";
        Assert.Equal(new[] { "sample://AbC", "sample://abc" }, XuiWire.ParseLinks(array).Obj);
        Assert.Equal(XuiWire.ParseLinks(array).Obj, XuiWire.ParseLinks("{\"success\":true,\"obj\":" + array + "}").Obj);
        var failure = Assert.Throws<InvalidDataException>(() => XuiWire.ParseLinks("[{\"private-marker\":1}]"));
        Assert.DoesNotContain("private-marker", failure.ToString());
    }
}
