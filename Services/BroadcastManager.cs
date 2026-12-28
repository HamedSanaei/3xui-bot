using Adminbot.Application.Background;
using Adminbot.Domain.Background;
using Adminbot.Workers;
using System.Text;
using Adminbot.Domain;
using Adminbot.Utils;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

/// <summary>
/// Sends accepted Telegram broadcast jobs from a durable cursor, with independent owner progress and tenant delivery.
/// </summary>
/// <remarks>
/// A broadcast job can use two different bots: <see cref="BroadcastJob.SenderBotId"/> sends the actual
/// recipient messages, while <see cref="BroadcastJob.StatusBotId"/> edits the admin/owner progress message.
/// This keeps tenant broadcasts isolated to the tenant bot audience without moving the owner progress UI out
/// of the owned bot that started the job. The worker never resolves a replacement token as the original sender.
/// </remarks>
public sealed class BroadcastManager : BackgroundService
{
    private readonly BotClientProvider _botClientProvider;
    private readonly BotRegistry _registry;
    private readonly ILogger<BroadcastManager> _logger;
    private readonly IBroadcastOutbox _outbox;
    /// <summary>Coalesces wakeups only. All recipients and recovery evidence are committed before signalling.</summary>
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly TimeSpan _spacing;
    private readonly int _maxRetryCount;

    /// <summary>Creates the single broadcast adapter without reading audiences or starting network traffic.</summary>
    /// <param name="botClientProvider">Required client provider supporting an exact internal and numeric identity pair.</param>
    /// <param name="configuration">Validated broadcast spacing in milliseconds and retry limit, from host configuration.</param>
    /// <param name="logger">Host diagnostics. Neither message bodies nor private destination ids are logged.</param>
    /// <param name="registry">Current enabled owned and tenant bot registry used to pin both identities.</param>
    /// <param name="outbox">Application port for committing audience snapshots, send barriers and progress.</param>
    /// <remarks>Outbox pages replace the process-only message backlog. A wakeup contains no payload and can be lost safely.</remarks>
    public BroadcastManager(BotClientProvider botClientProvider, IConfiguration configuration, ILogger<BroadcastManager> logger,
        BotRegistry registry, IBroadcastOutbox outbox)
    {
        _botClientProvider = botClientProvider;
        _registry = registry;
        _logger = logger;
        _outbox = outbox;
        var config = configuration.Get<AppConfig>() ?? new AppConfig();
        _spacing = TimeSpan.FromMilliseconds(Math.Max(50, config.BroadcastDelayMs));
        _maxRetryCount = Math.Max(0, config.BroadcastMaxRetryCount);
    }

    /// <summary>Scans on startup, on committed submission, and on a missed wake or retry deadline.</summary>
    /// <param name="stoppingToken">Host shutdown token for queue admission, rate limiting and Telegram requests.</param>
    /// <returns>Completes after shutdown. An interrupted send remains fenced for local uncertainty recovery.</returns>
    /// <remarks>Successive sends observe the configured minimum spacing even if a new job wakes the idle worker.</remarks>
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        WorkerLoop.RunAsync(async ct =>
        {
            if (!await ProcessNextAsync(ct)) return TimeSpan.FromSeconds(5);
            await Task.Delay(_spacing, ct);
            return TimeSpan.Zero;
        }, error =>
        {
            _logger.LogError("Broadcast scan interrupted. ErrorType={ErrorType}", error.GetType().Name);
            return TimeSpan.FromSeconds(5);
        }, stoppingToken, wake: _wake);

    /// <summary>Processes at most one recipient, summary or expired barrier from the durable audience.</summary>
    /// <param name="token">Host lifetime for conditional claim and Telegram delivery.</param>
    /// <returns>True when a position was handled, including local recovery; false if no campaign was due.</returns>
    /// <remarks>No implicit retry of a Telegram timeout. A conditional receipt write fences stale workers.</remarks>
    /// <example><code>var active = await worker.ProcessNextAsync(token);</code></example>
    internal Task<bool> ProcessNextAsync(CancellationToken token) =>
        BroadcastDispatch.TryRunAsync(_outbox, SendAsync, _maxRetryCount, _spacing, token);


    /// <summary>
    /// Durably accepts one filtered broadcast audience, bound to its original confirmation and exact sender.
    /// </summary>
    /// <param name="chatIds">
    /// Numeric Telegram private chat ids that should receive the broadcast. Values less than or equal to zero
    /// are ignored and duplicate ids are removed before queueing.
    /// </param>
    /// <param name="template">
    /// Broadcast template containing either plain text or a Telegram source chat/message pair for forwarding.
    /// The template must not contain a recipient chat id.
    /// </param>
    /// <param name="adminChatId">
    /// Telegram chat id where the refreshable status message already exists. For tenant broadcasts this is the
    /// colleague owner's owned-bot chat, not a tenant customer chat.
    /// </param>
    /// <param name="statusMessageId">Telegram message id of the status/progress message to edit.</param>
    /// <param name="requestedByTelegramUserId">
    /// Numeric Telegram user id of the super-admin or tenant owner who started the broadcast. Only this user
    /// or a super-admin may refresh the status callback.
    /// </param>
    /// <param name="originMessageId">Positive owned confirmation or tenant preview message id in the management chat; stable on redelivery.</param>
    /// <param name="cancellationToken">Cancellation token for the local admission transaction.</param>
    /// <param name="senderBotId">
    /// Optional internal bot id that should send recipient messages. Pass a tenant bot id for tenant storefront
    /// broadcasts. When omitted, the current bot context is used for both delivery and status updates.
    /// </param>
    /// <returns>
    /// The originally accepted detached broadcast job. The caller can pass <see cref="BroadcastJob.Id"/> to
    /// <see cref="RefreshStatusMessageAsync"/> to immediately render progress.
    /// </returns>
    /// <remarks>
    /// Callers supply an authorized audience. Only a tenant still assigned to the requester may be named
    /// explicitly. Acceptance atomically records the recipient pages and job, then wakes the worker. The
    /// original audience is immutable on duplicate confirmations, including after a server restart.
    /// </remarks>
    /// <exception cref="ArgumentException">A required destination or source is missing.</exception>
    /// <exception cref="InvalidOperationException">The current route is missing, disabled, replaced or inconsistent with a prior confirmation.</exception>
    /// <example><code>await broadcasts.EnqueueAsync(chats, template, admin, statusId, owner, confirmationId, token);</code></example>
    public async Task<BroadcastJob> EnqueueAsync(
        IEnumerable<long> chatIds,
        BroadcastItem template,
        long adminChatId,
        int statusMessageId,
        long requestedByTelegramUserId,
        int originMessageId,
        CancellationToken cancellationToken = default,
        string senderBotId = null)
    {
        if (template == null)
            throw new ArgumentNullException(nameof(template));

        var normalizedChatIds = chatIds?
            .Where(id => id > 0)
            .Distinct()
            .ToList() ?? new List<long>();
        var statusBotId = BotContextAccessor.CurrentBotId;
        var deliveryBotId = string.IsNullOrWhiteSpace(senderBotId) ? statusBotId : senderBotId;
        var job = new BroadcastJob
        {
            Id = Guid.NewGuid().ToString("N"),
            AdminChatId = adminChatId,
            OriginMessageId = originMessageId,
            StatusMessageId = statusMessageId,
            RequestedByTelegramUserId = requestedByTelegramUserId,
            Total = normalizedChatIds.Count,
            IsForward = template.IsForward,
            SourceChat = template.FromChatId?.ToString(),
            SourceMessageId = template.MessageId,
            Text = template.IsForward ? null : template.Text,
            StatusBotId = statusBotId,
            StatusIdentity = ResolveIdentity(statusBotId, null) ?? throw new InvalidOperationException("Management route unavailable."),
            SenderBotId = deliveryBotId,
            SenderIdentity = ResolveIdentity(deliveryBotId, string.IsNullOrWhiteSpace(senderBotId) ? null : requestedByTelegramUserId)
                ?? throw new InvalidOperationException("Exact broadcast route unavailable.")
        };
        if (job.IsForward ? string.IsNullOrWhiteSpace(job.SourceChat) || job.SourceMessageId <= 0 : string.IsNullOrWhiteSpace(job.Text))
            throw new ArgumentException("Invalid broadcast template.", nameof(template));

        var accepted = await _outbox.AcceptAsync(job, normalizedChatIds, cancellationToken);
        try { _wake.Release(); }
        catch (SemaphoreFullException) { /* One outstanding wake already covers all durable jobs. */ }
        return accepted;
    }

    /// <summary>Checks the current registration before enqueue and again before each durable broadcast send.</summary>
    /// <param name="botId">Required internal key of the management or delivery bot, never a fallback key.</param>
    /// <param name="tenantOwner">Positive Telegram user id of the requesting shop owner for tenant delivery;
    /// null for owned management, summary and superadmin delivery.</param>
    /// <returns>The numeric Telegram bot identity or null if disabled, reassigned, missing or of the wrong type.</returns>
    /// <remarks>No token is stored. The delivery provider also pins the numeric id, but a transferred tenant
    /// can keep the same token. A stored recipient page never grants authority to a new store owner.</remarks>
    /// <example><code>var sender = ResolveIdentity(tenant.Id, user.TelegramUserId);</code></example>
    private long? ResolveIdentity(string botId, long? tenantOwner)
    {
        var bot = _registry.GetById(botId);
        if (bot?.Enabled != true || !string.Equals(bot.Id, botId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(bot.Type, tenantOwner.HasValue ? BotInstanceTypes.Tenant : BotInstanceTypes.Owned, StringComparison.OrdinalIgnoreCase) ||
            (tenantOwner.HasValue && (tenantOwner <= 0 || bot.OwnerTelegramUserId != tenantOwner)) ||
            TelegramBotTokenIdentity.ExtractBotId(bot.Token) is not long identity || identity <= 0)
            return null;
        return identity;
    }

    /// <summary>Executes one claimed Telegram turn and classifies only provable refusal as retryable.</summary>
    /// <param name="turn">Detached live turn with the exact stored route and destination, never a recovered fence.</param>
    /// <param name="token">Host cancellation; a cancelled request retains the send barrier.</param>
    /// <returns>Safe acknowledgement, rejection, bounded deferral or uncertainty. No raw response text escapes.</returns>
    /// <remarks>The owner summary is a separate turn. Only an explicit entity rejection permits one plain-text
    /// fallback. An ambiguous fallback or summary, including a server error, must never be repeated.</remarks>
    /// <exception cref="OperationCanceledException">Host shutdown interrupted a claimed send.</exception>
    private async Task<BroadcastResult> SendAsync(BroadcastTurn turn, CancellationToken token)
    {
        var job = turn.Job;
        try
        {
            var route = turn.IsSummary ? job.StatusBotId : job.SenderBotId;
            var identity = turn.IsSummary ? job.StatusIdentity : job.SenderIdentity;
            var tenantDelivery = !turn.IsSummary && !string.Equals(job.SenderBotId, job.StatusBotId, StringComparison.OrdinalIgnoreCase);
            if (ResolveIdentity(route, tenantDelivery ? job.RequestedByTelegramUserId : null) != identity)
                return new(BroadcastOutcome.Rejected);
            var bot = _botClientProvider.GetClient(route, identity);
            Message message;
            var outcome = BroadcastOutcome.Sent;
            if (turn.IsSummary)
            {
                await RefreshStatusMessageAsync(job.Id, token);
                message = await bot.SendMessage(job.AdminChatId, BuildStatusText(job, finalSummary: true),
                    parseMode: ParseMode.Html, cancellationToken: token);
            }
            else if (job.IsForward)
            {
                var source = long.TryParse(job.SourceChat, out var channel) ? new ChatId(channel) : new ChatId(job.SourceChat);
                message = await bot.ForwardMessage(turn.ChatId, source, job.SourceMessageId, cancellationToken: token);
            }
            else
            {
                try { message = await bot.SendMessage(turn.ChatId, job.Text, parseMode: ParseMode.Markdown, cancellationToken: token); }
                catch (ApiRequestException error) when (error.ErrorCode == 400 && LooksLikeMarkdownError(error))
                {
                    message = await bot.SendMessage(turn.ChatId, job.Text, cancellationToken: token);
                    outcome = BroadcastOutcome.SentPlain;
                }
            }
            return message?.MessageId > 0 ? new(outcome) : default;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (BotTransportUnavailableException error) when (error.ReasonCode is "endpoint_migration_pending" or "obsolete_endpoint_generation")
        {
            return new(BroadcastOutcome.Deferred, WaitSeconds: 15);
        }
        catch (ApiRequestException ex) when (ex.ErrorCode == 429)
        {
            return new(BroadcastOutcome.Deferred, 429, ex.Parameters?.RetryAfter ?? 1);
        }
        catch (ApiRequestException ex) when (ex.ErrorCode is >= 400 and < 500 and not 408)
        {
            return new(ex.ErrorCode == 403 ? BroadcastOutcome.Blocked : BroadcastOutcome.Rejected, ex.ErrorCode);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Broadcast result uncertain. JobId={JobId} ErrorType={ErrorType}", job.Id, ex.GetType().Name);
            return default;
        }
    }

    /// <summary>Reads durable progress without accepting another broadcast or sending a recipient message.</summary>
    /// <param name="jobId">The opaque id from the status callback.</param>
    /// <param name="token">Cancellation for this detached read.</param>
    /// <returns>The original job or null if missing. Verify requester, management chat and bot before editing status.</returns>
    /// <remarks>Does not trust callback ownership or fall back to another bot.</remarks>
    /// <example><code>var job = await manager.GetJobAsync(id, token);</code></example>
    public Task<BroadcastJob> GetJobAsync(string jobId, CancellationToken token) => _outbox.FindAsync(jobId, token);

    /// <summary>
    /// Re-renders the Telegram status message for an active or completed broadcast job.
    /// </summary>
    /// <param name="jobId">Opaque persisted job id returned by <see cref="EnqueueAsync"/>.</param>
    /// <param name="cancellationToken">Cancellation token for the Telegram edit call.</param>
    /// <returns>A task that completes after the status message is edited or skipped.</returns>
    /// <remarks>
    /// Status edits use <see cref="BroadcastJob.StatusBotId"/>, not the sender bot. This is important for
    /// tenant broadcasts where recipients must see the tenant bot but the owner progress message belongs to
    /// the owned bot chat. The stored numeric identity prevents editing through a different bot after rotation.
    /// </remarks>
    /// <example><code>await manager.RefreshStatusMessageAsync(job.Id, token);</code></example>
    public async Task RefreshStatusMessageAsync(string jobId, CancellationToken cancellationToken = default)
    {
        var job = await GetJobAsync(jobId, cancellationToken);
        if (job == null || job.AdminChatId == 0 || job.StatusMessageId == 0)
            return;

        try
        {
            await EditStatusMessageAsync(job, cancellationToken);
        }
        catch (ApiRequestException ex) when (ex.Message?.IndexOf("message is not modified", StringComparison.OrdinalIgnoreCase) >= 0)
        {
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogDebug("Broadcast status refresh failed. JobId={JobId} ErrorType={ErrorType}", job.Id, ex.GetType().Name);
        }
    }

    /// <summary>Edits only the original management message, never a recipient message.</summary>
    /// <param name="job">Detached progress snapshot with its exact owned bot identity and admin chat.</param>
    /// <param name="cancellationToken">Host or callback cancellation for this idempotent edit.</param>
    /// <returns>Completes when Telegram accepts the update, without changing the delivery cursor.</returns>
    /// <remarks>Rechecks the owned route even for refreshes after restart. A failed edit cannot authorize another send.</remarks>
    /// <exception cref="InvalidOperationException">The stored admin route was replaced or disabled.</exception>
    private Task EditStatusMessageAsync(BroadcastJob job, CancellationToken cancellationToken)
    {
        if (ResolveIdentity(job.StatusBotId, null) != job.StatusIdentity)
            throw new InvalidOperationException("Management route unavailable.");
        var bot = _botClientProvider.GetClient(job.StatusBotId, job.StatusIdentity);
        return bot.EditMessageText(
            chatId: job.AdminChatId,
            messageId: job.StatusMessageId,
            text: BuildStatusText(job),
            parseMode: ParseMode.Html,
            replyMarkup: BuildStatusKeyboard(job),
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Builds the inline refresh button shown under a broadcast status message.
    /// </summary>
    /// <param name="job">Broadcast job whose id is embedded in the callback data.</param>
    /// <returns>Inline keyboard containing a single refresh button.</returns>
    public static InlineKeyboardMarkup BuildStatusKeyboard(BroadcastJob job)
    {
        return new InlineKeyboardMarkup(new[]
        {
            new[]
            {
                InlineKeyboardButton.WithCallbackData("به‌روزرسانی وضعیت", $"broadcast_status_{job.Id}")
            }
        });
    }

    /// <summary>
    /// Builds the HTML status text for live progress and final broadcast summaries.
    /// </summary>
    /// <param name="job">Broadcast job whose counters should be rendered.</param>
    /// <param name="finalSummary">
    /// Pass <c>true</c> when the text is being sent as a separate final summary message instead of editing the
    /// live status message.
    /// </param>
    /// <returns>HTML-safe status with unknown outcomes distinct from confirmed failures and successes.</returns>
    /// <remarks>Only expose the detached progress snapshot to an authorized operator. No payload or source chat is included.</remarks>
    /// <example><code>var summary = BuildStatusText(job, finalSummary: true);</code></example>
    public static string BuildStatusText(BroadcastJob job, bool finalSummary = false)
    {
        if (job == null)
            return "وضعیت ارسال عمومی پیدا نشد.";

        var isDone = job.CompletedAtUtc.HasValue || job.Processed >= job.Total;
        var title = finalSummary || isDone
            ? "✅ ارسال عمومی تمام شد"
            : "📨 وضعیت ارسال عمومی";
        var percent = job.Total <= 0 ? 100 : (int)Math.Floor(job.Processed * 100m / job.Total);
        var elapsed = (job.CompletedAtUtc ?? DateTime.UtcNow) - job.CreatedAtUtc;
        var builder = new StringBuilder();
        builder.AppendLine($"<b>{Html(title)}</b>");
        builder.AppendLine();
        builder.AppendLine($"شناسه ارسال: <code>{Html(job.Id)}</code>");
        builder.AppendLine($"نوع ارسال: <code>{(job.IsForward ? "forward" : "text")}</code>");
        builder.AppendLine($"کل مقصدها: <code>{job.Total}</code>");
        builder.AppendLine($"پردازش‌شده: <code>{job.Processed}</code> / <code>{job.Total}</code> (<code>{percent}%</code>)");
        builder.AppendLine($"موفق: <code>{job.Sent}</code>");
        builder.AppendLine($"ربات را بسته/بلاک کرده‌اند: <code>{job.Blocked}</code>");
        builder.AppendLine($"خطاهای دیگر: <code>{job.Failed}</code>");
        if (job.Uncertain > 0)
            builder.AppendLine($"⚠️ نتیجهٔ نامشخص (بدون ارسال دوباره): <code>{job.Uncertain}</code>");
        if (job.SummaryUncertain)
            builder.AppendLine("⚠️ دریافت گزارش نهایی تأیید نشد؛ گزارش دوباره ارسال نمی‌شود.");
        builder.AppendLine($"تلاش مجدد: <code>{job.RetryAttempts}</code>");
        if (job.MarkdownFallbackSent > 0)
            builder.AppendLine($"ارسال بدون Markdown: <code>{job.MarkdownFallbackSent}</code>");
        if (!string.IsNullOrWhiteSpace(job.LastError))
            builder.AppendLine($"آخرین خطا: <code>{Html(job.LastErrorCode == 0 ? job.LastError : $"{job.LastErrorCode}: {job.LastError}")}</code>");
        builder.AppendLine($"زمان سپری‌شده: <code>{FormatDuration(elapsed)}</code>");
        builder.AppendLine($"آخرین بروزرسانی: <code>{Html(DateTime.UtcNow.AddMinutes(210).ConvertToHijriShamsi())}</code>");
        return builder.ToString();
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1)
            return $"{(int)duration.TotalHours:0}:{duration.Minutes:00}:{duration.Seconds:00}";

        return $"{duration.Minutes:00}:{duration.Seconds:00}";
    }

    private static string Html(string value)
    {
        return System.Net.WebUtility.HtmlEncode(value ?? string.Empty);
    }

    private static bool LooksLikeMarkdownError(ApiRequestException ex)
    {
        return ex.Message?.IndexOf("parse", StringComparison.OrdinalIgnoreCase) >= 0 ||
               ex.Message?.IndexOf("entity", StringComparison.OrdinalIgnoreCase) >= 0 ||
               ex.Message?.IndexOf("markdown", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>Temporary broadcast content supplied by the authorized owned or tenant management flow.</summary>
    /// <remarks>Never contains audience or bot credentials. Acceptance stores one private copy until completion.</remarks>
    public sealed class BroadcastItem
    {
        /// <summary>
        /// Text to send when <see cref="IsForward"/> is <c>false</c>.
        /// </summary>
        public string Text { get; set; }

        /// <summary>
        /// Telegram source chat used when forwarding a channel post.
        /// </summary>
        public ChatId FromChatId { get; set; }

        /// <summary>
        /// Telegram message id in <see cref="FromChatId"/> used for forwarded broadcasts.
        /// </summary>
        public int MessageId { get; set; }

        /// <summary>
        /// Whether this item should forward an existing Telegram post instead of sending <see cref="Text"/>.
        /// </summary>
        public bool IsForward { get; set; }
    }
}
