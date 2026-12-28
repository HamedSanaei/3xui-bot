using System.Reflection;
using Adminbot.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Telegram.Bot;
using Telegram.Bot.Args;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Requests;
using Telegram.Bot.Requests.Abstractions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.ReplyMarkups;
using Xunit;

public sealed partial class ConcurrencyTests
{
    private const long GatewaySuperAdminId = 85758085;


    /// <summary>Trial logger controls persist explicit states, reject stale replays and remain restricted to configured super-admins.</summary>
    /// <returns>A task completing after saved state, restart restoration and unauthorized/stale rejection assertions.</returns>
    /// <remarks>Regression: disabling noisy trial audits must not be undone by replaying an old button or by a customer forging a callback. The same saved flag must survive restart.</remarks>
    [Fact]
    public async Task Trial_logger_toggle_persists_and_rejects_stale_or_unauthorized_changes()
    {
        using var databases = new Databases();
        var path = Path.Combine(databases.DirectoryPath, "configuration.json");
        const string original = "{\n  \"supportText\": \"💬 پشتیبانی\",\n  \"normalSaleEnabled\": true\n}\n";
        await File.WriteAllTextAsync(path, original, new System.Text.UTF8Encoding(false));
        var client = new GatewayTelegramClient();
        var (service, accessor, _) = BuildGatewayCallbackService(databases, new GatewayAvailabilityProbe(), client);
        var settings = (TrialAccountLoggingSettings)typeof(TelegramBotService)
            .GetField("_trialAccountLogging", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(service)!;
        Assert.False(settings.Snapshot.Enabled);

        await InvokeTrialLoggingCallbackAsync(service, accessor, client, "1", settings.Snapshot.Revision);
        Assert.True(settings.Snapshot.Enabled);
        var saved = await File.ReadAllTextAsync(path, System.Text.Encoding.UTF8);
        Assert.Contains("\"supportText\": \"💬 پشتیبانی\"", saved);
        Assert.Contains("\"normalSaleEnabled\": true", saved);
        var restoredConfig = new ConfigurationBuilder().AddJsonFile(path).Build().Get<AppConfig>()!;
        Assert.True(new TrialAccountLoggingSettings(restoredConfig, path).Snapshot.Enabled);

        // A stale off button and a fresh unauthorized off button cannot overwrite the accepted on decision.
        await InvokeTrialLoggingCallbackAsync(service, accessor, client, "0", 1);
        Assert.True(settings.Snapshot.Enabled);
        await InvokeTrialLoggingCallbackAsync(service, accessor, client, "0", settings.Snapshot.Revision, actor: 123456);
        Assert.True(settings.Snapshot.Enabled);
        Assert.Equal(saved, await File.ReadAllTextAsync(path, System.Text.Encoding.UTF8));

        await InvokeTrialLoggingCallbackAsync(service, accessor, client, "0", settings.Snapshot.Revision);
        Assert.False(settings.Snapshot.Enabled);
        restoredConfig = new ConfigurationBuilder().AddJsonFile(path).Build().Get<AppConfig>()!;
        Assert.False(new TrialAccountLoggingSettings(restoredConfig, path).Snapshot.Enabled);
        Assert.Empty(client.Documents);
    }

    /// <summary>Expired controls and failed persistence cannot publish an unsaved trial logger preference.</summary>
    /// <returns>A task completing after expiry and failed-write state invariants are checked.</returns>
    /// <remarks>The live false default stays false when an old callback is received or configuration storage is unavailable.</remarks>
    [Fact]
    public async Task Trial_logger_expiry_and_write_failure_leave_runtime_unchanged()
    {
        using var databases = new Databases();
        var client = new GatewayTelegramClient();
        var (service, accessor, _) = BuildGatewayCallbackService(databases, new GatewayAvailabilityProbe(), client);
        await InvokeTrialLoggingCallbackAsync(service, accessor, client, "1", 1,
            issued: DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 601);
        Assert.False(File.Exists(Path.Combine(databases.DirectoryPath, "configuration.json")));
        var settings = new TrialAccountLoggingSettings(new AppConfig(), Path.Combine(databases.DirectoryPath, "missing", "configuration.json"));
        var result = await settings.SetEnabledAsync(true, settings.Snapshot.Revision);
        Assert.False(result.Applied);
        Assert.False(settings.Snapshot.Enabled);
        Assert.Equal(1, settings.Snapshot.Revision);
    }

    /// <summary>Exercises the real authenticated control handler with an owned runtime context and local recording transport.</summary>
    /// <param name="service">Required production handler with isolated stores and synthetic admin configuration.</param>
    /// <param name="accessor">Required runtime accessor used to establish the owned-bot boundary.</param>
    /// <param name="client">Required recording Telegram transport; no network requests are made.</param>
    /// <param name="target">Closed target token: zero, one, or refresh.</param>
    /// <param name="revision">Positive process-local panel revision under test.</param>
    /// <param name="actor">Global Telegram sender id; defaults to the configured test super-admin.</param>
    /// <param name="issued">Optional UTC Unix timestamp in seconds; null means the current time.</param>
    /// <returns>A task completing after the real preference write, rejection and panel refresh.</returns>
    /// <remarks>No account creation or financial collaborators are invoked.</remarks>
    /// <example><code>await InvokeTrialLoggingCallbackAsync(service, accessor, client, "1", settings.Snapshot.Revision);</code></example>
    private static async Task InvokeTrialLoggingCallbackAsync(TelegramBotService service, BotContextAccessor accessor,
        ITelegramBotClient client, string target, long revision, long actor = GatewaySuperAdminId, long? issued = null)
    {
        var callback = GatewayCallback("refresh", 0, revision, actor);
        callback.Data = $"triallog:{revision}:{issued ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()}:{target}";
        using var scope = accessor.Push(new BotRuntimeContext
        {
            Config = new BotInstanceConfig { Id = "owned-trial-test", Type = BotInstanceTypes.Owned },
            Client = client
        });
        var method = typeof(TelegramBotService).GetMethod("TryHandleTrialAccountLoggingCallbackAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.True(await (Task<bool>)method.Invoke(service, new object[] { client, callback, CancellationToken.None })!);
    }
    /// <summary>Checks that an unchanged gateway panel is acknowledged without an alert or customer menu.</summary>
    /// <returns>A task asserting one edit, one acknowledgement and no setting changes.</returns>
    /// <remarks>Simulates Telegram's unchanged-message response with an in-memory client.</remarks>
    [Fact]
    public async Task Super_admin_gateway_refresh_message_not_modified_is_noop_and_never_shows_customer_menu()
    {
        using var databases = new Databases();
        var gateway = new GatewayAvailabilityProbe();
        var client = new GatewayTelegramClient
        {
            EditException = new ApiRequestException("Bad Request: message is not modified", 400)
        };
        var (service, accessor, _) = BuildGatewayCallbackService(databases, gateway, client);
        var before = gateway.Snapshot;

        await InvokeGatewayCallbackAsync(service, accessor, client, GatewayCallback("refresh", 0, gateway.Snapshot.Revision));
        Assert.Equal(before, gateway.Snapshot);
        Assert.Equal(0, gateway.SetCalls);
        Assert.Single(client.EditAttempts);
        Assert.Single(client.Answers);
        Assert.False(client.Answers[0].ShowAlert);
        Assert.False(string.IsNullOrWhiteSpace(client.Answers[0].Text));
        Assert.Empty(client.Sends);
    }

    /// <summary>Checks that refreshing gateway status edits the existing admin panel in place.</summary>
    /// <returns>A task checking non-null formatted text, controls and a single acknowledgement.</returns>
    /// <remarks>No invoice or gateway setting is changed.</remarks>
    [Fact]
    public async Task Super_admin_gateway_refresh_success_acknowledges_once_without_extra_message()
    {
        using var databases = new Databases();
        var gateway = new GatewayAvailabilityProbe();
        var client = new GatewayTelegramClient();
        var (service, accessor, _) = BuildGatewayCallbackService(databases, gateway, client);
        var before = gateway.Snapshot;

        await InvokeGatewayCallbackAsync(service, accessor, client, GatewayCallback("refresh", 0, gateway.Snapshot.Revision));

        Assert.Equal(before, gateway.Snapshot);
        Assert.Equal(0, gateway.SetCalls);
        var edit = Assert.Single(client.EditAttempts);
        Assert.NotNull(edit.Text);
        Assert.StartsWith("<b>", edit.Text.Replace("⚙️ ", string.Empty));
        Assert.NotNull(edit.ReplyMarkup);
        Assert.Single(client.Answers);
        Assert.Empty(client.Sends);
    }

    [Fact]
    public async Task Super_admin_gateway_refresh_real_edit_failure_is_gateway_specific_and_non_cascading()
    {
        using var databases = new Databases();
        var gateway = new GatewayAvailabilityProbe();
        var client = new GatewayTelegramClient();
        client.EditException = new ApiRequestException("Bad Request: chat not found", 400);
        var (service, accessor, _) = BuildGatewayCallbackService(databases, gateway, client);
        var before = gateway.Snapshot;

        await InvokeGatewayCallbackAsync(service, accessor, client, GatewayCallback("refresh", 0, gateway.Snapshot.Revision));

        Assert.Equal(before, gateway.Snapshot);
        Assert.Equal(0, gateway.SetCalls);
        Assert.Single(client.EditAttempts);
        var answer = Assert.Single(client.Answers);
        Assert.True(answer.ShowAlert);
        Assert.False(string.IsNullOrWhiteSpace(answer.Text));
        Assert.Empty(client.Sends);
    }
    [Fact]
    public async Task Stale_gateway_toggle_keeps_current_state_and_answers_once()
    {
        using var databases = new Databases();
        var gateway = new GatewayAvailabilityProbe();
        var client = new GatewayTelegramClient();
        var (service, accessor, _) = BuildGatewayCallbackService(databases, gateway, client);
        var before = gateway.Snapshot;

        await InvokeGatewayCallbackAsync(service, accessor, client, GatewayCallback("hp", 0, before.Revision - 1));

        Assert.Equal(before, gateway.Snapshot);
        Assert.Equal(1, gateway.SetCalls);
        Assert.Single(client.EditAttempts);
        var answer = Assert.Single(client.Answers);
        Assert.True(answer.ShowAlert);
        Assert.False(string.IsNullOrWhiteSpace(answer.Text));
        Assert.Empty(client.Sends);
    }

    [Fact]
    public async Task Gateway_toggle_success_updates_once_and_answers_once()
    {
        using var databases = new Databases();
        var gateway = new GatewayAvailabilityProbe();
        var client = new GatewayTelegramClient();
        var (service, accessor, _) = BuildGatewayCallbackService(databases, gateway, client);
        var revision = gateway.Snapshot.Revision;

        await InvokeGatewayCallbackAsync(service, accessor, client, GatewayCallback("hp", 0, revision));
        Assert.False(gateway.Snapshot.HooshPayEnabled);
        Assert.Equal(revision + 1, gateway.Snapshot.Revision);
        Assert.Equal(1, gateway.SetCalls);
        Assert.Single(client.EditAttempts);
        Assert.Single(client.Answers);
        Assert.Empty(client.Sends);
    }

    [Fact]
    public async Task Non_super_admin_replayed_gateway_callback_is_rejected_without_state_change()
    {
        using var databases = new Databases();
        var gateway = new GatewayAvailabilityProbe();
        var client = new GatewayTelegramClient();
        var (service, accessor, _) = BuildGatewayCallbackService(databases, gateway, client);
        var before = gateway.Snapshot;
        var callback = GatewayCallback("refresh", 0, before.Revision, actor: 99112233);

        await InvokeGatewayCallbackAsync(service, accessor, client, callback);

        Assert.Equal(before, gateway.Snapshot);
        Assert.Equal(0, gateway.SetCalls);
        Assert.Empty(client.EditAttempts);
        var answer = Assert.Single(client.Answers);
        Assert.True(answer.ShowAlert);
        Assert.False(string.IsNullOrWhiteSpace(answer.Text));
        Assert.Empty(client.Sends);
    }
    /// <summary>Builds focused gateway callback routing with isolated state and a real inactive publisher.</summary>
    /// <param name="databases">Required fixture owning this test's users/credentials databases.</param>
    /// <param name="gateway">Required controllable global gateway availability, never a remote payment provider.</param>
    /// <param name="client">Required recording Telegram transport used only by the gateway scenario.</param>
    /// <returns>The focused handler, context accessor to push, and fixture-local activity log path.</returns>
    /// <remarks>The public-channel worker remains unstarted; this helper makes no Telegram or financial calls.</remarks>
    /// <example><code>var (service, accessor, _) = BuildGatewayCallbackService(databases, gateway, client);</code></example>
    private static (TelegramBotService Service, BotContextAccessor Accessor, string ActivityLogPath) BuildGatewayCallbackService(
        Databases databases,
        GatewayAvailabilityProbe gateway,
        GatewayTelegramClient client)
    {
        var activityLogPath = Path.Combine(databases.DirectoryPath, "gateway-activity.jsonl");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AdminsUserIds:0"] = GatewaySuperAdminId.ToString(),
            ["UserActivityLogEnabled"] = "false",
            ["UserActivityLogFilePath"] = activityLogPath
        }).Build();
        var accessor = new BotContextAccessor();
        var service = new TelegramBotService(
            client, new UserWorkflowStore(databases.Users), new UserStateStore(databases.Users),
            new CredentialsStore(databases.Credentials), configuration, NullLogger<TelegramBotService>.Instance,
            null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, gateway,
            null!, null!,
            null!, null!, null!, null!, null!, null!, null!, new UserActivityLogService(configuration), null!, null!,
            null!, null!, null!, null!, null!, null!, accessor, null!, PublicChannelPostTestSupport.CreateInactiveManager(configuration),
            new TrialAccountLoggingSettings(new AppConfig(), Path.Combine(databases.DirectoryPath, "configuration.json")));
        return (service, accessor, activityLogPath);
    }

    private static async Task InvokeGatewayCallbackAsync(
        TelegramBotService service, BotContextAccessor accessor, ITelegramBotClient client, CallbackQuery callback)
    {
        var method = typeof(TelegramBotService).GetMethod("ProccessCallbacks", BindingFlags.Instance | BindingFlags.NonPublic)!;
        using var scope = accessor.Push(new BotRuntimeContext
        {
            Config = new BotInstanceConfig { Id = "owned-gateway-test", Type = BotInstanceTypes.Owned, Username = "owned_gateway_test" },
            Client = client
        });
        await (Task)method.Invoke(service, new object[] { callback, CancellationToken.None })!;
    }
    private static CallbackQuery GatewayCallback(string action, int target, long revision, long actor = GatewaySuperAdminId)
        => new()
        {
            Id = "gateway-callback-test",
            From = new Telegram.Bot.Types.User { Id = actor, FirstName = "test" },
            Data = $"gw:{revision}:{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}:{action}:{target}",
            Message = new Message
            {
                Id = 77,
                Date = DateTime.UtcNow,
                Chat = new Chat { Id = actor, Type = Telegram.Bot.Types.Enums.ChatType.Private }
            }
        };

    private sealed class GatewayAvailabilityProbe : IPaymentGatewayAvailability
    {
        public PaymentGatewayAvailabilitySnapshot Snapshot { get; private set; } = new(true, false, true, true, false, 7);
        public int SetCalls { get; private set; }
        public bool IsConfigured(PaymentGateway gateway) => true;

        /// <summary>Simulates the gateway switch with the current production acknowledgement text.</summary>
        /// <param name="gateway">Global gateway selected in the simulated admin panel.</param>
        /// <param name="enabled">Requested state of that gateway.</param>
        /// <param name="expectedRevision">Revision from the synthetic button; stale revisions must not change the snapshot.</param>
        /// <param name="cancellationToken">Unused because this test double performs no I/O.</param>
        /// <returns>Current snapshot and a stale or applied acknowledgement, without touching real settings.</returns>
        /// <remarks>Only the fixture's invocation count and in-memory snapshot can change. No invoice is created.</remarks>
        public Task<PaymentGatewayToggleResult> SetEnabledAsync(
            PaymentGateway gateway, bool enabled, long expectedRevision, CancellationToken cancellationToken = default)
        {
            SetCalls++;
            var current = Snapshot;
            if (expectedRevision != current.Revision)
                return Task.FromResult(new PaymentGatewayToggleResult(false, current,
                    "این پنل قدیمی شده است؛ وضعیت جدید نمایش داده شد."));
            Snapshot = current with
            {
                HooshPayEnabled = gateway == PaymentGateway.HooshPay ? enabled : current.HooshPayEnabled,
                TetraminatorEnabled = gateway == PaymentGateway.Tetraminator ? enabled : current.TetraminatorEnabled,
                UniquePayEnabled = gateway == PaymentGateway.UniquePay ? enabled : current.UniquePayEnabled,
                AtlasPayEnabled = gateway == PaymentGateway.AtlasPay ? enabled : current.AtlasPayEnabled,
                NowPaymentsEnabled = gateway == PaymentGateway.NowPayments ? enabled : current.NowPaymentsEnabled,
                Revision = current.Revision + 1
            };
            return Task.FromResult(new PaymentGatewayToggleResult(true, Snapshot,
                enabled ? "درگاه روشن شد و تغییر در کانفیگ ذخیره شد." : "درگاه خاموش شد و تغییر در کانفیگ ذخیره شد."));
        }
    }

    private sealed class GatewayTelegramClient : ITelegramBotClient
    {
        public List<EditMessageTextRequest> EditAttempts { get; } = new();
        public List<AnswerCallbackQueryRequest> Answers { get; } = new();
        /// <summary>Optional synchronous hook simulating a switch change before acknowledgement returns.</summary>
        public Action? OnAnswer { get; init; }
        public List<SendMessageRequest> Sends { get; } = new();
        public List<SendDocumentRequest> Documents { get; } = new();
        public Exception? EditException { get; set; }
        public bool LocalBotServer => false;
        public long BotId => 12345;
        public TimeSpan Timeout { get; set; }
        public IExceptionParser ExceptionsParser { get; set; } = null!;
        public event AsyncEventHandler<ApiRequestEventArgs>? OnMakingApiRequest { add { } remove { } }
        public event AsyncEventHandler<ApiResponseEventArgs>? OnApiResponseReceived { add { } remove { } }
        public Task<bool> TestApi(CancellationToken cancellationToken = default) => Task.FromResult(true);
        /// <inheritdoc />
        public Task DownloadFile(Telegram.Bot.Types.TGFile file, Stream destination, CancellationToken cancellationToken = default)
            => DownloadFile(file.FilePath!, destination, cancellationToken);

        /// <summary>Satisfies the Telegram download contract without reading a file or contacting the network.</summary>
        /// <param name="filePath">Unused remote path supplied by the test client.</param>
        /// <param name="destination">Caller-owned output stream, left unchanged.</param>
        /// <param name="cancellationToken">Unused SDK token; the stub completes synchronously.</param>
        /// <returns>An already completed task with no downloaded bytes.</returns>
        public Task DownloadFile(string filePath, Stream destination, CancellationToken cancellationToken = default) => Task.CompletedTask;
        /// <summary>Captures one Telegram request and simulates its response without an external send.</summary>
        /// <typeparam name="TResponse">Result type declared by the Telegram request.</typeparam>
        /// <param name="request">Required synthetic request from the handler under test.</param>
        /// <param name="cancellationToken">Unused SDK cancellation token; responses are synchronous.</param>
        /// <returns>A completed task containing the synthetic response for the current bot.</returns>
        /// <remarks>Runs the optional acknowledgement hook after capture but before returning to the handler.</remarks>
        /// <exception cref="InvalidOperationException">The test made an unexpected request.</exception>
        public Task<TResponse> SendRequest<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is EditMessageTextRequest edit)
            {
                EditAttempts.Add(edit);
                if (EditException != null)
                    throw EditException;
                return Task.FromResult((TResponse)(object)new Message { Id = edit.MessageId, Chat = new Chat { Id = 1 } });
            }
            if (request is AnswerCallbackQueryRequest answer)
            {
                Answers.Add(answer);
                OnAnswer?.Invoke();
                return Task.FromResult((TResponse)(object)true);
            }
            if (request is SendMessageRequest send)
            {
                Sends.Add(send);
                return Task.FromResult((TResponse)(object)new Message { Id = 1, Chat = new Chat { Id = 1 } });
            }
            if (request is SendDocumentRequest document)
            {
                Documents.Add(document);
                return Task.FromResult((TResponse)(object)new Message { Id = 1, Chat = new Chat { Id = 1 } });
            }
            throw new InvalidOperationException($"Unexpected Telegram request in gateway callback test: {request.GetType().Name}");
        }
    }
}
