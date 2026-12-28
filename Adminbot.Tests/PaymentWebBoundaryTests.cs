using Adminbot.Application.Payments;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Xunit;

/// <summary>Serializes the console observation with respect to every other test, not the production callbacks.</summary>
[CollectionDefinition("Payment console", DisableParallelization = true)]
public sealed class PaymentConsoleCollection;

/// <summary>Checks transport separation and sensitive diagnostics without a real provider or customer database.</summary>
/// <remarks>Never post a fixture to an external endpoint. Only invalid signatures reach these in-process controllers.</remarks>
[Collection("Payment console")]
public sealed class PaymentWebBoundaryTests
{
    /// <summary>Guards against moving the payment SDK, database or wallet into the public HTTP assembly.</summary>
    /// <remarks>The controller must enter through Application; its inputs cannot resolve the application host.</remarks>
    [Fact]
    public void Web_surface_does_not_reference_the_effect_owners()
    {
        var assembly = typeof(PaymentController).Assembly;
        Assert.Equal("Adminbot.Web", assembly.GetName().Name);
        Assert.Contains(assembly.GetReferencedAssemblies(), reference => reference.Name == "Adminbot.Application");
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), reference =>
            reference.Name is "Adminbot" or "Adminbot.Infrastructure" or "Adminbot.Persistence" or "Adminbot.Telegram" or
                "Adminbot.Workers" or "Telegram.Bot" or "Microsoft.EntityFrameworkCore" or "Microsoft.Data.Sqlite");
    }

    /// <summary>Rejects unauthenticated evidence without echoing raw bodies, forwarded headers or secret text.</summary>
    /// <param name="hoosh">True for the rial callback, false for the crypto callback; both used to print raw input.</param>
    /// <returns>Completes after checking the expected 401 and both diagnostic sinks.</returns>
    /// <remarks>An unmigrated in-memory database detects any unintended access before verification.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Web_surface_rejects_invalid_signature_without_printing_untrusted_evidence(bool hoosh)
    {
        const string marker = "synthetic-private-webhook";
        var users = new UserDbContextFactory(new DbContextOptionsBuilder<UserDbContext>()
            .UseSqlite("Data Source=:memory:").Options);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["IpnSecretKey"] = marker + "-secret", ["HooshPayIpnSecretKey"] = marker + "-secret"
        }).Build();
        using var output = new StringWriter();
        using var sink = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(new Writer(output)));
        var controller = PaymentControllerFixture.Create(users, config, null!, null!, null!, null!, null!, null!, null!,
            sink.CreateLogger<PaymentController>());
        var context = new DefaultHttpContext();
        context.Request.Headers.UserAgent = marker + "-agent";
        context.Request.Headers["X-Forwarded-For"] = marker + "-forwarded";
        context.Request.Headers[hoosh ? "X-HooshPay-Signature" : "x-nowpayments-sig"] = marker + "-signature";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{\"reference\":\"" + marker + "\"}"));
        controller.ControllerContext = new ControllerContext { HttpContext = context };
        var prior = Console.Out;
        try
        {
            Console.SetOut(output);
            var result = hoosh ? await controller.ReceiveHooshPay(default) : await controller.Receive(default);
            Assert.IsType<UnauthorizedObjectResult>(result);
        }
        finally { Console.SetOut(prior); }
        Assert.DoesNotContain(marker, output.ToString());
    }

    /// <summary>Enforces AtlasPay's byte limit even when the HTTP server does not supply its request-size feature.</summary>
    /// <returns>Completion after a 413 without resolving a verifier, service or payment.</returns>
    /// <remarks>The absent ports make accidental dispatch a test failure. No body is logged or retained.</remarks>
    [Fact]
    public async Task Oversized_chunked_webhook_is_refused_before_dispatch()
    {
        var controller = new PaymentController(null!, null!, null!, null!, null!);
        var context = new DefaultHttpContext();
        context.Request.Body = new MemoryStream(new byte[64 * 1024]);
        controller.ControllerContext = new ControllerContext { HttpContext = context };
        var result = Assert.IsType<StatusCodeResult>(await controller.ReceiveAtlasPayWebhook(default));
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, result.StatusCode);
        Assert.Equal(16 * 1024 + 1, context.Request.Body.Position);
    }

    /// <summary>A verified signature alone cannot turn missing or malformed text into an invoice.</summary>
    /// <param name="body">Synthetic empty DTO or malformed provider JSON, never a real payment.</param>
    /// <remarks>Simulates signature success to exercise parsing independent of each provider's canonicalization.</remarks>
    [Theory]
    [InlineData("null")]
    [InlineData("{")]
    public void Invalid_authenticated_text_stops_before_lookup(string body)
    {
        var failed = SignedInvoiceVerifier.Verify<object>(
            new NowPaymentsEvidence(body, "proof"), "synthetic", "NOWPayments", (_, _, _) => true, out var decoded);
        Assert.Null(decoded);
        Assert.Equal(CallbackDisposition.Invalid, failed.Disposition);
        Assert.Equal("Invalid", failed.ToString());
    }

    /// <summary>Both unsigned UniquePay routes must reject absent hashes without querying or creating anything.</summary>
    /// <returns>Completion after checking the two request origins.</returns>
    /// <remarks>No database or gateway is registered. A new lookup before validation would fail this regression.</remarks>
    [Fact]
    public async Task Unsigned_routes_reject_a_missing_lookup_hint()
    {
        var callback = new UniquePayCallback(null!, null!, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        foreach (var source in new[] { true, false })
            Assert.Equal(CallbackDisposition.Invalid, (await callback.HandleAsync(new(null, source), default)).Disposition);
    }

    /// <summary>Captures formatted diagnostics and exception detail in a fixture-only text sink.</summary>
    /// <param name="sink">Test-owned in-memory writer, never a file or logging channel.</param>
    private sealed class Writer(TextWriter sink) : ILoggerProvider, ILogger
    {
        /// <summary>Provides a recorder independent of the source category.</summary>
        /// <param name="categoryName">Diagnostic category supplied by the logging factory.</param>
        /// <returns>The same recorder for every fixture category.</returns>
        public ILogger CreateLogger(string categoryName) => this;

        /// <summary>Ignores scopes; the isolated test needs only the event payload.</summary>
        /// <param name="state">Optional call context supplied by the logging library.</param>
        /// <returns>Null because the fixture has no nested scopes.</returns>
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        /// <summary>Observes even local debug messages.</summary>
        /// <param name="logLevel">Severity chosen by the code under test.</param>
        /// <returns>True for every severity to prevent a false negative from filtering.</returns>
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <summary>Records both formatted values and exception details for the redaction assertion.</summary>
        /// <param name="logLevel">Diagnostic severity.</param>
        /// <param name="eventId">Framework event key.</param>
        /// <param name="state">Fields supplied by the tested callback.</param>
        /// <param name="exception">Optional diagnostic exception that could leak a raw value.</param>
        /// <param name="formatter">Formatting delegate provided by the caller.</param>
        /// <remarks>Captures synthetic data only and performs no external I/O.</remarks>
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => sink.WriteLine(formatter(state, exception) + exception);

        /// <summary>Leaves the shared writer available for assertions.</summary>
        public void Dispose() { }
    }
}
