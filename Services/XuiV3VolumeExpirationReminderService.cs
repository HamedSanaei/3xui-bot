using System.Net;
using Adminbot.Workers;
using System.Text;
using Adminbot.Domain;
using Adminbot.Services;
using Microsoft.Extensions.Hosting;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

/// <summary>
/// Periodically scans the complete XUI v3 client list and delivers durable 80/90/99 percent traffic reminders.
/// </summary>
/// <remarks>
/// Each enabled iteration performs exactly one <c>/panel/api/clients/list</c> request. Only contradictory expiry
/// evidence and newly due reminder-comment enrichment can schedule a <c>GET clients/get/{email}</c>. A verified
/// expiry GET is reused for its customer comment. Client cycle and delivery state lives in <c>users.db</c>, while
/// recipient profile/block information remains in <c>credentials.db</c>. Messages are sent by the owned or tenant bot
/// recorded in metadata; no wallet, order, payment, or XUI mutation occurs.
/// </remarks>
public sealed class XuiV3VolumeExpirationReminderService : BackgroundService
{
    /// <summary>Minimum delay between separate account messages sent to the same bot and private chat.</summary>
    private static readonly TimeSpan MinimumSameChatSpacing = TimeSpan.FromMilliseconds(1100);
    /// <summary>Minimum process-local spacing between any two volume-reminder Telegram sends.</summary>
    private static readonly TimeSpan MinimumGlobalSpacing = TimeSpan.FromMilliseconds(75);
    /// <summary>Backoff after a transient direct-GET failure while contradictory expiry evidence remains unresolved.</summary>
    private static readonly TimeSpan UnavailableProbeBackoff = TimeSpan.FromHours(1);
    /// <summary>Backoff after a definitive expired result or identity mismatch that should not be probed every scan.</summary>
    private static readonly TimeSpan DefinitiveProbeBackoff = TimeSpan.FromHours(24);
    private readonly IConfiguration _configuration;
    private readonly BotClientProvider _botClientProvider;
    private readonly BotRegistry _botRegistry;
    private readonly BotContextAccessor _botContextAccessor;
    private readonly CredentialsStore _credentialsDbContext;
    private readonly XuiV3PurchaseService _purchaseService;
    private readonly XuiV3VolumeReminderStateStore _stateStore;
    private readonly ILogger<XuiV3VolumeExpirationReminderService> _logger;
    /// <summary>Latest successful send time keyed by originating bot plus private chat.</summary>
    private readonly Dictionary<string, DateTime> _lastSendByChat = new(StringComparer.Ordinal);
    /// <summary>Latest successful volume-reminder send time across this worker process.</summary>
    private DateTime _lastGlobalSendUtc = DateTime.MinValue;

    /// <summary>
    /// Creates the XUI v3 volume-expiration reminder worker.
    /// </summary>
    /// <param name="configuration">
    /// Reloadable application configuration containing panel credentials, enablement, interval, and admin ids.
    /// Secrets are used only by the existing XUI transport and must never be written to reminder logs or state.
    /// </param>
    /// <param name="botClientProvider">Provider for the exact owned or tenant Telegram bot recorded on each client.</param>
    /// <param name="botRegistry">Runtime bot registry used to reject missing or disabled originating bots.</param>
    /// <param name="botContextAccessor">Async-local bot context used while sending a bot-scoped reminder.</param>
    /// <param name="credentialsDbContext">
    /// Serialized shared credentials context used only to verify that the owner exists and is not globally blocked.
    /// </param>
    /// <param name="purchaseService">Plan catalog used to restrict reminders to currently active service inbounds.</param>
    /// <param name="stateStore">Durable users.db cycle, start-evidence, and delivery-claim store.</param>
    /// <param name="logger">Structured operational logger that never receives panel tokens or subscription secrets.</param>
    /// <remarks>The background worker uses detached global profile reads and existing bot-scoped reminder claims; no credentials tracker survives between scans.</remarks>
    public XuiV3VolumeExpirationReminderService(
        IConfiguration configuration,
        BotClientProvider botClientProvider,
        BotRegistry botRegistry,
        BotContextAccessor botContextAccessor,
        CredentialsStore credentialsDbContext,
        XuiV3PurchaseService purchaseService,
        XuiV3VolumeReminderStateStore stateStore,
        ILogger<XuiV3VolumeExpirationReminderService> logger)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _botClientProvider = botClientProvider ?? throw new ArgumentNullException(nameof(botClientProvider));
        _botRegistry = botRegistry ?? throw new ArgumentNullException(nameof(botRegistry));
        _botContextAccessor = botContextAccessor ?? throw new ArgumentNullException(nameof(botContextAccessor));
        _credentialsDbContext = credentialsDbContext ?? throw new ArgumentNullException(nameof(credentialsDbContext));
        _purchaseService = purchaseService ?? throw new ArgumentNullException(nameof(purchaseService));
        _stateStore = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Runs one immediate enabled scan, then waits the configured interval after each completed iteration.
    /// </summary>
    /// <param name="stoppingToken">Host shutdown token for panel, users.db, credentials.db, Telegram, and delays.</param>
    /// <returns>A task representing the worker lifetime.</returns>
    /// <remarks>
    /// Configuration is rebound before every iteration so enablement and interval changes are picked up without a
    /// restart after the current delay. Disabled workers check once per minute and perform no panel request.
    /// The non-overlapping loop backs off five minutes after scan or configuration failures.</remarks>
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        WorkerLoop.RunAsync(async ct =>
        {
            var config = _configuration.Get<AppConfig>() ?? new AppConfig();
            if (!config.VolumeExpirationReminderEnabled) return TimeSpan.FromMinutes(1);
            var delay = TimeSpan.FromMinutes(GetValidatedIntervalMinutes(config));
            await RunScanAsync(config, ct);
            return delay;
        }, error =>
        {
            _logger.LogError("XUI v3 volume reminder scan failed. ErrorType={ErrorType}", error.GetType().Name);
            return TimeSpan.FromMinutes(5);
        }, stoppingToken);

    /// <summary>
    /// Fetches one complete panel list, reconciles durable cycles, and sends newly reached thresholds sequentially.
    /// </summary>
    /// <param name="config">Current configuration snapshot with the module enabled and a validated interval.</param>
    /// <param name="cancellationToken">Host shutdown token for all external and database operations.</param>
    /// <returns>A task that completes after every current candidate was skipped, sent, or durably classified.</returns>
    /// <remarks>
    /// A failed or partial list response produces no reminder-state mutation. This prevents transient panel failures
    /// from looking like deletion, counter reset, or renewal. Lower thresholds are not emitted when the same scan
    /// first observes a higher threshold. Recoverably malformed individual client rows are skipped and summarized in
    /// one diagnostic entry so one historical panel row cannot abort reconciliation for every valid account.
    /// A direct GET is allowed when all list expiry sources conflict with current metadata or when a newly due
    /// candidate needs its customer comment. Identity must match before either expiry or comment data can be used,
    /// and a successful expiry-verification response is reused rather than requested twice.
    /// Verified route and current owner checks precede the send claim. Once in flight only a definite rejection
    /// is retryable; timeouts and server errors remain suppressed in the same cycle.</remarks>
    /// <exception cref="OperationCanceledException">The host stopped the active scan.</exception>
    /// <example><code>await worker.RunScanAsync(snapshot, stoppingToken);</code></example>
    internal async Task RunScanAsync(AppConfig config, CancellationToken cancellationToken)
    {
        var serverInfo = BuildConfiguredPanelServerInfo(config);
        var response = await ApiServicev3.GetClientsAsync(serverInfo, _configuration, cancellationToken);
        if (!TryCaptureCompletePanelClientIds(response, out var currentPanelClientIds))
        {
            _logger.LogWarning("XUI v3 volume reminder could not establish a successful complete client list.");
            return;
        }

        var nowUtc = DateTime.UtcNow;
        var panelKey = XuiV3ClientUsageResolver.BuildPanelKey(serverInfo);
        var prunedStateCount = 0;
        try
        {
            prunedStateCount = await _stateStore.PruneMissingClientsAsync(
                panelKey,
                currentPanelClientIds,
                nowUtc,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Cleanup is maintenance only. A local database/configuration problem must not change current reminder
            // reconciliation or delivery semantics for the same successfully fetched panel list.
            _logger.LogWarning(ex, "XUI v3 volume reminder stale-state cleanup failed; reminder scan will continue.");
        }

        var enabledServices = _purchaseService.GetEnabledServices();
        var evaluatedClients = new List<XuiV3VolumeReminderEvaluatedClient>();
        var malformedClientCount = 0;
        var firstMalformedClientId = 0;
        Exception firstMalformedClientException = null;
        foreach (var client in XuiV3ReminderCommentResolver.UniqueClients(response.Obj))
        {
            try
            {
                if (!XuiV3ClientPlanEligibility.IsClientInActiveServiceInbounds(client, enabledServices))
                    continue;

                // Provisional tenant card-to-card courtesy accounts carry a 1 GB / 1 day allowance that exists only
                // until the store owner reviews the receipt, so a normal paid-service volume reminder would be
                // misleading. Finalization replaces the provisional plan key, making the account eligible again.
                if (TenantCardProvisionalProvisioningService.IsProvisionalClientComment(client.Comment))
                    continue;

                var snapshot = XuiV3ClientUsageResolver.Resolve(client);
                if (snapshot.TotalBytes <= 0 || snapshot.OwnerTelegramUserId <= 0 || IsSuperAdmin(config, snapshot.OwnerTelegramUserId))
                    continue;

                evaluatedClients.Add(new XuiV3VolumeReminderEvaluatedClient
                {
                    ListClient = client,
                    Snapshot = snapshot,
                    InitialEligibility = XuiV3ClientUsageResolver.EvaluateVolumeReminderEligibility(
                        snapshot,
                        nowUtc)
                });
            }
            catch (Exception ex) when (IsRecoverableClientRecordException(ex))
            {
                malformedClientCount++;
                // Retain only the first row-local failure so a panel containing many malformed historical clients
                // produces one actionable diagnostic instead of flooding the private Telegram logger channel.
                if (firstMalformedClientException == null)
                {
                    firstMalformedClientId = client.Id;
                    firstMalformedClientException = ex;
                }
            }
        }

        if (malformedClientCount > 0)
        {
            _logger.LogWarning(
                "XUI v3 volume reminder skipped malformed client rows. count={Count}, firstClientId={FirstClientId}, errorType={ErrorType}",
                malformedClientCount, firstMalformedClientId, firstMalformedClientException?.GetType().Name);
        }

        var dueProbeIds = await _stateStore.GetDueEligibilityProbeClientIdsAsync(
            panelKey,
            evaluatedClients
                .Where(item => item.InitialEligibility.RequiresReadOnlyVerification)
                .Select(item => item.Snapshot.ClientId)
                .ToArray(),
            nowUtc,
            cancellationToken);
        var observations = new List<XuiV3VolumeReminderObservation>(evaluatedClients.Count);
        var verifiedComments = new Dictionary<int, XuiV3ReminderCommentResolution>();
        foreach (var evaluatedClient in evaluatedClients)
        {
            var snapshot = evaluatedClient.Snapshot;
            var probe = dueProbeIds.Contains(snapshot.ClientId)
                ? await VerifyExpiryEligibilityAsync(serverInfo, evaluatedClient, nowUtc, cancellationToken)
                : XuiV3VolumeEligibilityProbeResult.NotAttempted(evaluatedClient.InitialEligibility);
            var eligibility = probe.Eligibility;
            if (probe.CommentResolution != null)
                verifiedComments[snapshot.ClientId] = probe.CommentResolution;
            observations.Add(new XuiV3VolumeReminderObservation
            {
                ClientId = snapshot.ClientId,
                ClientCreatedAt = snapshot.ClientCreatedAt,
                Email = snapshot.Email,
                BotId = snapshot.CreatedByBotId,
                TelegramUserId = snapshot.OwnerTelegramUserId,
                PanelUpdatedAt = snapshot.PanelUpdatedAt,
                TotalBytes = snapshot.TotalBytes,
                UsedBytes = snapshot.UsedBytes,
                LastRenewedAtUtc = snapshot.LastRenewedAtUtc,
                HighestReachedThreshold = eligibility.Threshold,
                IsEligible = eligibility.IsEligible,
                EligibilityCode = eligibility.Code,
                EligibilitySummary = eligibility.Summary,
                EligibilityProbeAttempted = probe.Attempted,
                EligibilityProbeAtUtc = probe.AttemptedAtUtc,
                NextEligibilityProbeAtUtc = probe.NextAttemptAtUtc
            });

            if (probe.Attempted && !eligibility.IsEligible)
            {
                _logger.LogInformation(
                    "XUI volume reminder expiry verification did not establish eligibility. clientId={ClientId}, result={Result}, evidence={Evidence}",
                    snapshot.ClientId,
                    eligibility.Code,
                    eligibility.Summary);
            }
        }

        var candidates = await _stateStore.ReconcileAsync(panelKey, observations, nowUtc, cancellationToken);
        var startedKeys = await _stateStore.GetStartedBotUserKeysAsync(candidates, cancellationToken);
        var evaluatedClientsById = evaluatedClients.ToDictionary(item => item.Snapshot.ClientId);
        var sent = 0;
        var skipped = 0;
        var failed = 0;

        foreach (var candidate in candidates
                     .OrderByDescending(x => x.Threshold)
                     .ThenBy(x => x.BotId, StringComparer.Ordinal)
                     .ThenBy(x => x.TelegramUserId)
                     .ThenBy(x => x.Email, StringComparer.OrdinalIgnoreCase))
        {
            if (!startedKeys.TryGetValue(candidate.TelegramUserId, out var startedBots))
            {
                await _stateStore.MarkRecipientIneligibleAsync(
                    candidate,
                    "recipient_not_started",
                    "botScopedStart=missing",
                    DateTime.UtcNow,
                    cancellationToken);
                skipped++;
                continue;
            }

            var credUser = await _credentialsDbContext.GetUserStatusWithId(candidate.TelegramUserId);
            if (credUser == null || credUser.IsBlocked)
            {
                await _stateStore.MarkRecipientIneligibleAsync(
                    candidate,
                    credUser == null ? "recipient_missing" : "recipient_blocked",
                    credUser == null ? "credentials=missing" : "credentials=blocked",
                    DateTime.UtcNow,
                    cancellationToken);
                skipped++;
                continue;
            }

            var chatId = credUser.ChatID > 0 ? credUser.ChatID : candidate.TelegramUserId;
            if (chatId <= 0)
            {
                await _stateStore.MarkRecipientIneligibleAsync(
                    candidate,
                    "invalid_chat",
                    "chatId=invalid",
                    DateTime.UtcNow,
                    cancellationToken);
                skipped++;
                continue;
            }

            if (!verifiedComments.TryGetValue(candidate.ClientId, out var commentResolution))
            {
                if (!evaluatedClientsById.TryGetValue(candidate.ClientId, out var evaluatedClient))
                {
                    _logger.LogDebug(
                        "XUI volume reminder comment enrichment deferred. clientId={ClientId}, result={Result}",
                        candidate.ClientId,
                        "list_snapshot_missing");
                    skipped++;
                    continue;
                }

                commentResolution = await XuiV3ReminderCommentResolver.ResolveAsync(
                    serverInfo,
                    _configuration,
                    evaluatedClient.ListClient,
                    cancellationToken);
            }

            if (!commentResolution.Success)
            {
                // No claim has been taken yet, so the same threshold remains eligible after the detail endpoint or
                // metadata is repaired. Only numeric id and categorical status are safe for diagnostics.
                _logger.LogDebug(
                    "XUI volume reminder comment enrichment deferred. clientId={ClientId}, result={Result}",
                    candidate.ClientId,
                    commentResolution.Status);
                skipped++;
                continue;
            }

            if (commentResolution.Provisional ||
                (commentResolution.OwnerId > 0 && commentResolution.OwnerId != candidate.TelegramUserId))
            {
                skipped++;
                continue;
            }

            // A complete list can omit the original bot. The batched membership read already covers all
            // bot keys for each candidate user, so correcting the origin requires no per-client DB lookup.
            var origin = string.IsNullOrWhiteSpace(commentResolution.OriginBotId) ? candidate.BotId : commentResolution.OriginBotId;
            if (!startedBots.Contains(origin))
            {
                await _stateStore.MarkRecipientIneligibleAsync(
                    candidate,
                    "recipient_not_started",
                    "botScopedStart=missing",
                    DateTime.UtcNow,
                    cancellationToken);
                skipped++;
                continue;
            }

            var bot = _botRegistry.GetById(origin);
            ITelegramBotClient botClient;
            try
            {
                if (bot?.Enabled != true || !string.Equals(bot.Id, origin, StringComparison.OrdinalIgnoreCase) ||
                    TelegramBotTokenIdentity.ExtractBotId(bot.Token) is not long identity)
                    throw new BotTransportUnavailableException("bot_unavailable");
                botClient = _botClientProvider.GetClient(bot.Id, identity);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                await _stateStore.MarkRecipientIneligibleAsync(
                    candidate,
                    "bot_unavailable",
                    "originatingBot=missing_or_disabled",
                    DateTime.UtcNow,
                    cancellationToken);
                skipped++;
                continue;
            }
            if (!await _stateStore.TryClaimAsync(candidate, DateTime.UtcNow, cancellationToken))
            {
                skipped++;
                continue;
            }
            try
            {
                Message delivered;
                using (_botContextAccessor.Push(new BotRuntimeContext { Config = bot, Client = botClient }))
                {
                    delivered = await SendWithRateLimitAsync(
                        botClient,
                    bot.Id,
                    chatId,
                        candidate,
                        commentResolution.UserComment,
                        cancellationToken);
                }

                try
                {
                    await _stateStore.MarkSentAsync(candidate, delivered.MessageId, DateTime.UtcNow, cancellationToken);
                }
                catch (Exception persistenceException)
                {
                    // Telegram has accepted the message. Retrying would violate the selected no-duplicate policy, so
                    // keep or recreate a terminal ambiguous state with a best-effort non-cancelled write.
                    try
                    {
                        await _stateStore.MarkAmbiguousAsync(
                            candidate,
                            delivered.MessageId,
                        persistenceException.GetType().Name,
                            DateTime.UtcNow,
                            CancellationToken.None);
                    }
                    catch (Exception ambiguousException)
                    {
                        _logger.LogError(
                        "XUI volume reminder acknowledgement not persisted. errorType={ErrorType}, clientId={ClientId}, cycle={Cycle}, threshold={Threshold}",
                        ambiguousException.GetType().Name, candidate.ClientId,
                            candidate.CycleNumber,
                            candidate.Threshold);
                    }
                }

                sent++;
            }
            catch (ApiRequestException ex) when (ex.ErrorCode == 403)
            {
                await _stateStore.MarkTelegramBlockedAsync(
                    candidate,
                    "Telegram returned 403 for the originating bot.",
                    DateTime.UtcNow,
                    CancellationToken.None);
                skipped++;
            }
            catch (ApiRequestException ex) when (ex.ErrorCode is >= 400 and < 500 and not 408)
            {
                await _stateStore.MarkFailedAsync(
                    candidate,
                    $"telegram_{ex.ErrorCode}",
                    DateTime.UtcNow,
                    CancellationToken.None);
                failed++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Leave the pre-delivery claim intact. The next worker marks it ambiguous after lease expiry so a
                // shutdown at an unknowable network boundary cannot duplicate an accepted Telegram message.
                throw;
            }
            catch (Exception ex)
            {
                await _stateStore.MarkAmbiguousAsync(
                    candidate,
                    telegramMessageId: null,
                    ex.GetType().Name,
                    DateTime.UtcNow,
                    CancellationToken.None);
                _logger.LogWarning(
                    "XUI volume reminder delivery became ambiguous and was suppressed. errorType={ErrorType}, clientId={ClientId}, cycle={Cycle}, threshold={Threshold}",
                    ex.GetType().Name, candidate.ClientId,
                    candidate.CycleNumber,
                    candidate.Threshold);
                failed++;
            }
        }

        var eligibilityCounts = string.Join(
            ',',
            observations
                .GroupBy(observation => observation.EligibilityCode ?? "unknown", StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => $"{group.Key}={group.Count()}"));
        _logger.LogInformation(
            "XUI v3 volume reminder scan finished. clients={ClientCount}, finiteObservations={ObservationCount}, eligibility={EligibilityCounts}, candidates={CandidateCount}, sent={Sent}, skipped={Skipped}, failed={Failed}, prunedStates={PrunedStates}",
            response.Obj.Count,
            observations.Count,
            eligibilityCounts,
            candidates.Count,
            sent,
            skipped,
            failed,
            prunedStateCount);
    }

    /// <summary>
    /// Resolves contradictory list expiry evidence through one identity-checked direct client GET.
    /// </summary>
    /// <param name="serverInfo">Configured XUI panel descriptor used by the existing authenticated transport.</param>
    /// <param name="evaluatedClient">List snapshot and initial decision that requested read-only verification.</param>
    /// <param name="nowUtc">Current UTC scan time used for the verified decision and durable backoff.</param>
    /// <param name="cancellationToken">Host shutdown token for the single GET request.</param>
    /// <returns>
    /// A detached probe result containing the verified eligibility decision and next safe retry time. It never exposes
    /// the email, UUID, subscription id, raw response body, panel token, or URI.
    /// </returns>
    /// <remarks>
    /// This method calls only <c>GET /panel/api/clients/get/{email}</c>. Numeric id and normalized email must both
    /// match the complete-list row before the response can establish eligibility. No panel mutation is attempted.
    /// Transient failures use a one-hour backoff; a definitive expired result or identity mismatch uses 24 hours.
    /// </remarks>
    private async Task<XuiV3VolumeEligibilityProbeResult> VerifyExpiryEligibilityAsync(
        ServerInfo serverInfo,
        XuiV3VolumeReminderEvaluatedClient evaluatedClient,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var attemptedAtUtc = nowUtc.Kind == DateTimeKind.Utc
            ? nowUtc
            : DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        try
        {
            var directResponse = await ApiServicev3.GetClientAsync(
                serverInfo,
                _configuration,
                evaluatedClient.Snapshot.Email,
                cancellationToken,
                suppressIdentifierBearingRetryLogs: true);
            if (!directResponse.Success || directResponse.Obj == null)
            {
                return XuiV3VolumeEligibilityProbeResult.FromAttempt(
                    XuiV3VolumeReminderEligibilityResult.Create(
                        XuiV3VolumeReminderEligibilityStatus.ReadOnlyVerificationUnavailable,
                        evaluatedClient.InitialEligibility.Threshold,
                        $"{evaluatedClient.InitialEligibility.Summary};probe=unavailable"),
                    attemptedAtUtc,
                    attemptedAtUtc.Add(UnavailableProbeBackoff));
            }

            var directClient = directResponse.Obj;
            var commentResolution = XuiV3ReminderCommentResolver.ResolveVerifiedClient(
                evaluatedClient.ListClient,
                directClient);
            if (commentResolution.Status == XuiV3ReminderCommentResolutionStatus.IdentityMismatch)
            {
                return XuiV3VolumeEligibilityProbeResult.FromAttempt(
                    XuiV3VolumeReminderEligibilityResult.Create(
                        XuiV3VolumeReminderEligibilityStatus.ReadOnlyVerificationIdentityMismatch,
                        evaluatedClient.InitialEligibility.Threshold,
                        $"{evaluatedClient.InitialEligibility.Summary};probe=identity_mismatch"),
                    attemptedAtUtc,
                    attemptedAtUtc.Add(DefinitiveProbeBackoff),
                    commentResolution);
            }

            var directSnapshot = XuiV3ClientUsageResolver.Resolve(directClient);
            var verifiedSnapshot = BuildVerifiedExpirySnapshot(evaluatedClient.Snapshot, directSnapshot);
            var verifiedEligibility = XuiV3ClientUsageResolver.EvaluateVolumeReminderEligibility(
                verifiedSnapshot,
                attemptedAtUtc,
                readOnlyVerificationCompleted: true);
            var combinedEligibility = XuiV3VolumeReminderEligibilityResult.Create(
                verifiedEligibility.Status,
                verifiedEligibility.Threshold,
                $"list[{evaluatedClient.InitialEligibility.Summary}];get[{verifiedEligibility.Summary}];probe=matched");
            return XuiV3VolumeEligibilityProbeResult.FromAttempt(
                combinedEligibility,
                attemptedAtUtc,
                combinedEligibility.IsEligible ? null : attemptedAtUtc.Add(DefinitiveProbeBackoff),
                commentResolution);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsRecoverableEligibilityProbeException(ex))
        {
            // Transport exception messages can embed the GET path (and therefore the account email), so only the
            // numeric client id and exception type are safe for operational logging.
            _logger.LogWarning(
                "XUI volume reminder GET-only expiry verification failed. clientId={ClientId}, failureType={FailureType}",
                evaluatedClient.Snapshot.ClientId,
                ex.GetType().Name);
            return XuiV3VolumeEligibilityProbeResult.FromAttempt(
                XuiV3VolumeReminderEligibilityResult.Create(
                    XuiV3VolumeReminderEligibilityStatus.ReadOnlyVerificationUnavailable,
                    evaluatedClient.InitialEligibility.Threshold,
                    $"{evaluatedClient.InitialEligibility.Summary};probe=transport_error"),
                attemptedAtUtc,
                attemptedAtUtc.Add(UnavailableProbeBackoff));
        }
    }

    /// <summary>
    /// Combines authoritative list usage with identity-checked direct-GET expiry evidence.
    /// </summary>
    /// <param name="listSnapshot">
    /// Complete-list snapshot that supplies quota, consumption, ownership, bot routing, and current threshold.
    /// </param>
    /// <param name="directSnapshot">
    /// Snapshot from the matching direct GET. Only expiry sources and fresher enablement flags are trusted because some
    /// panel versions omit traffic counters from this endpoint.
    /// </param>
    /// <returns>
    /// A detached snapshot that cannot lose a reached 80/90/99 threshold merely because the direct response omitted
    /// quota or traffic, while still using only direct expiry evidence for time-validity verification.
    /// </returns>
    /// <remarks>
    /// Call this helper only after numeric client id and normalized email have matched. It performs no I/O and does
    /// not change the panel, users.db, credentials.db, wallet, or Telegram state.
    /// </remarks>
    private static XuiV3ClientUsageSnapshot BuildVerifiedExpirySnapshot(
        XuiV3ClientUsageSnapshot listSnapshot,
        XuiV3ClientUsageSnapshot directSnapshot)
    {
        ArgumentNullException.ThrowIfNull(listSnapshot);
        ArgumentNullException.ThrowIfNull(directSnapshot);
        return new XuiV3ClientUsageSnapshot
        {
            ClientId = listSnapshot.ClientId,
            Email = listSnapshot.Email,
            ClientCreatedAt = listSnapshot.ClientCreatedAt,
            PanelUpdatedAt = listSnapshot.PanelUpdatedAt,
            UsedBytes = listSnapshot.UsedBytes,
            TotalBytes = listSnapshot.TotalBytes,
            ExpiryTime = directSnapshot.ExpiryTime,
            ClientExpiryTime = directSnapshot.ClientExpiryTime,
            ClientExpirySourcePresent = directSnapshot.ClientExpirySourcePresent,
            TrafficExpiryTime = directSnapshot.TrafficExpiryTime,
            TrafficExpirySourcePresent = directSnapshot.TrafficExpirySourcePresent,
            ExtensionExpiryTime = directSnapshot.ExtensionExpiryTime,
            ExtensionExpirySourcePresent = directSnapshot.ExtensionExpirySourcePresent,
            MetadataExpectedExpiryTime = listSnapshot.MetadataExpectedExpiryTime,
            MetadataIndicatesLifetime = listSnapshot.MetadataIndicatesLifetime,
            ClientEnabled = directSnapshot.ClientEnabled,
            TrafficEnabled = directSnapshot.TrafficEnabled ?? listSnapshot.TrafficEnabled,
            OwnerTelegramUserId = listSnapshot.OwnerTelegramUserId,
            CreatedByBotId = listSnapshot.CreatedByBotId,
            LastRenewedAtUtc = listSnapshot.LastRenewedAtUtc
        };
    }

    /// <summary>
    /// Identifies bounded direct-GET failures that should defer one account without aborting the complete scan.
    /// </summary>
    /// <param name="exception">Exception thrown by the GET transport or response normalization.</param>
    /// <returns>
    /// <c>true</c> for network, timeout, JSON-shape, and ordinary runtime failures; fatal process exceptions and host
    /// cancellation are not accepted.
    /// </returns>
    private static bool IsRecoverableEligibilityProbeException(Exception exception)
        => exception is HttpRequestException or
           TimeoutException or
           Newtonsoft.Json.JsonException or
           ArgumentException or
           FormatException or
           OverflowException or
           InvalidCastException or
           InvalidOperationException;

    /// <summary>
    /// Identifies row-local panel-shape failures that may be skipped without invalidating the complete list response.
    /// </summary>
    /// <param name="exception">
    /// Exception raised while normalizing or classifying one XUI client row. Cancellation and resource-exhaustion
    /// exceptions must not be supplied because they apply to the worker rather than one client.
    /// </param>
    /// <returns>
    /// <c>true</c> for nullable, conversion, collection, or invalid-shape failures that are isolated to one client;
    /// otherwise <c>false</c> so the outer worker guard can fail and retry the complete scan.
    /// </returns>
    /// <remarks>
    /// The first accepted exception is logged once with the number of skipped rows and a numeric client id. Email,
    /// panel credentials, subscription values, and client metadata are intentionally excluded from the diagnostic.
    /// </remarks>
    private static bool IsRecoverableClientRecordException(Exception exception)
    {
        return exception is NullReferenceException or
               ArgumentException or
               FormatException or
               OverflowException or
               InvalidCastException or
               InvalidOperationException or
               KeyNotFoundException;
    }

    /// <summary>
    /// Sends one separate account reminder while respecting Telegram per-chat/global pacing and 429 retry guidance.
    /// </summary>
    /// <param name="botClient">Originating owned or tenant Telegram client.</param>
    /// <param name="origin">Exact internal bot id after detail resolution; used with the private chat for rate limits.</param>
    /// <param name="chatId">Private Telegram chat id of the verified account owner.</param>
    /// <param name="candidate">Claimed client/cycle/threshold whose message is being sent.</param>
    /// <param name="userComment">
    /// Identity-checked, normalized customer-authored comment, or an empty string when no comment was registered.
    /// It is untrusted display text and is HTML-encoded by the message builder.
    /// </param>
    /// <param name="cancellationToken">Host shutdown token for pacing, retry delay, and Telegram transport.</param>
    /// <returns>The concrete Telegram message accepted by the bot API.</returns>
    /// <remarks>
    /// At most three attempts are made for bounded, explicit HTTP 429 waits. Other
    /// failures are classified by the caller so the durable claim can be retried or suppressed appropriately.
    /// </remarks>
    /// <exception cref="ApiRequestException">Telegram explicitly rejected a request or exceeded the inline retry budget.</exception>
    /// <example><code>await SendWithRateLimitAsync(client, botId, chat, candidate, comment, token);</code></example>
    private async Task<Message> SendWithRateLimitAsync(
        ITelegramBotClient botClient,
        string origin,
        long chatId,
        XuiV3VolumeReminderCandidate candidate,
        string userComment,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await WaitForSendSlotAsync(origin, chatId, cancellationToken);
            try
            {
                var message = await botClient.SendMessage(
                    chatId: chatId,
                    text: BuildMessage(candidate, userComment),
                    parseMode: ParseMode.Html,
                    replyMarkup: BuildKeyboard(candidate),
                    cancellationToken: cancellationToken);
                var sentAtUtc = DateTime.UtcNow;
                _lastGlobalSendUtc = sentAtUtc;
                _lastSendByChat[BuildChatRateKey(origin, chatId)] = sentAtUtc;
                return message;
            }
            catch (ApiRequestException ex) when (
                ex.ErrorCode == 429 &&
                ex.Parameters?.RetryAfter is >= 0 and < 60 &&
                attempt < 3)
            {
                await Task.Delay(TimeSpan.FromSeconds(ex.Parameters.RetryAfter.Value + 1), cancellationToken);
            }
        }
    }

    /// <summary>
    /// Waits until both per-chat and global Telegram pacing windows have elapsed.
    /// </summary>
    /// <param name="botId">Originating bot id; per-chat limits are isolated between bots.</param>
    /// <param name="chatId">Private Telegram chat id.</param>
    /// <param name="cancellationToken">Host shutdown token for the optional delay.</param>
    /// <returns>A task that completes when the next sequential send is allowed.</returns>
    private async Task WaitForSendSlotAsync(string botId, long chatId, CancellationToken cancellationToken)
    {
        var nowUtc = DateTime.UtcNow;
        var delay = _lastGlobalSendUtc + MinimumGlobalSpacing - nowUtc;
        if (_lastSendByChat.TryGetValue(BuildChatRateKey(botId, chatId), out var lastChatSend))
        {
            var chatDelay = lastChatSend + MinimumSameChatSpacing - nowUtc;
            if (chatDelay > delay)
                delay = chatDelay;
        }

        if (delay > TimeSpan.Zero)
            await Task.Delay(delay, cancellationToken);
    }

    /// <summary>
    /// Builds the Persian HTML reminder for one account and threshold.
    /// </summary>
    /// <param name="candidate">Claimed reminder candidate containing only owner-safe account and usage facts.</param>
    /// <param name="userComment">
    /// Verified normalized customer comment, or an empty string. The value is HTML-encoded before rendering.
    /// </param>
    /// <returns>
    /// Customer-facing HTML text for 80, 90, or final 99 percent consumption, including the optional comment.
    /// </returns>
    private static string BuildMessage(XuiV3VolumeReminderCandidate candidate, string userComment)
    {
        var builder = new StringBuilder();
        if (candidate.Threshold >= XuiV3ClientUsageResolver.FinalThreshold99)
        {
            builder.AppendLine("⛔️ پایان حجم اکانت");
            builder.AppendLine();
            builder.AppendLine($"اکانت: <code>{Html(candidate.Email)}</code>");
            if (!string.IsNullOrWhiteSpace(userComment))
                builder.AppendLine($"📝 کامنت: <code>{Html(userComment)}</code>");
            builder.AppendLine($"مصرف: <b>{Html(FormatTraffic(candidate.UsedBytes))}</b> از <b>{Html(FormatTraffic(candidate.TotalBytes))}</b>");
            builder.AppendLine();
            builder.AppendLine("شما کل حجم خود را مصرف کرده‌اید و اکانت شما تمام شد.");
            builder.AppendLine("برای ادامه استفاده از اکانت، با دکمه زیر آن را تمدید کنید.");
            return builder.ToString();
        }

        builder.AppendLine(candidate.Threshold >= XuiV3ClientUsageResolver.WarningThreshold90
            ? "🚨 هشدار مصرف حجم"
            : "⚠️ یادآوری مصرف حجم");
        builder.AppendLine();
        builder.AppendLine($"اکانت: <code>{Html(candidate.Email)}</code>");
        if (!string.IsNullOrWhiteSpace(userComment))
            builder.AppendLine($"📝 کامنت: <code>{Html(userComment)}</code>");
        builder.AppendLine($"شما به <b>{candidate.Threshold}٪</b> مصرف حجم بسته خود رسیده‌اید.");
        builder.AppendLine($"مصرف فعلی: <b>{Html(FormatTraffic(candidate.UsedBytes))}</b> از <b>{Html(FormatTraffic(candidate.TotalBytes))}</b>");
        builder.AppendLine();
        builder.AppendLine("برای تمدید سریع اکانت می‌توانید از دکمه زیر استفاده کنید.");
        return builder.ToString();
    }

    /// <summary>
    /// Builds the existing account-renew callback button for one volume reminder.
    /// </summary>
    /// <param name="candidate">Claimed candidate with a positive numeric XUI client id.</param>
    /// <returns>One-row inline keyboard that enters the current owned or tenant renewal flow.</returns>
    private static InlineKeyboardMarkup BuildKeyboard(XuiV3VolumeReminderCandidate candidate)
        => new(new[]
        {
            new[]
            {
                InlineKeyboardButton.WithCallbackData(
                    $"تمدید {candidate.Email}",
                    XuiV3PurchaseCallbacks.AccountRenew(candidate.ClientId, 0))
            }
        });

    /// <summary>
    /// Formats raw bytes with the existing XUI customer-facing GB/MB formatter.
    /// </summary>
    /// <param name="bytes">Non-negative quota or consumption in bytes.</param>
    /// <returns>Human-readable binary GB or MB text.</returns>
    private static string FormatTraffic(long bytes)
        => XuiV3PurchaseService.FormatTrafficSize(Math.Max(0, bytes));

    /// <summary>
    /// HTML-encodes one account or formatted traffic value before Telegram rendering.
    /// </summary>
    /// <param name="value">User-visible value that may contain reserved HTML characters.</param>
    /// <returns>HTML-safe text.</returns>
    private static string Html(string value) => WebUtility.HtmlEncode(value ?? string.Empty);

    /// <summary>
    /// Captures the authoritative positive numeric client-id presence set from one successful complete list response.
    /// </summary>
    /// <param name="response">Raw typed envelope returned by <c>GET /panel/api/clients/list</c>.</param>
    /// <param name="clientIds">Distinct positive ids captured before any reminder eligibility or ownership filtering.</param>
    /// <returns>True only when the panel envelope succeeded and supplied a non-null complete-list object.</returns>
    /// <remarks>
    /// An empty non-null list is a valid complete result. Failed envelopes and successful envelopes with a null object
    /// are not deletion evidence and therefore return false. Malformed JSON throws before this method is reached.
    /// </remarks>
    internal static bool TryCaptureCompletePanelClientIds(
        XuiV3ApiResponse<List<XuiV3Client>> response,
        out IReadOnlySet<int> clientIds)
    {
        if (response?.Success != true || response.Obj == null)
        {
            clientIds = new HashSet<int>();
            return false;
        }

        clientIds = response.Obj
            .Where(client => client != null && client.Id > 0)
            .Select(client => client.Id)
            .ToHashSet();
        return true;
    }

    /// <summary>
    /// Builds the configured XUI v3 panel descriptor without exposing credentials to logs or users.db.
    /// </summary>
    /// <param name="config">Current configuration snapshot containing the v3 endpoint and bearer token.</param>
    /// <returns>Server descriptor accepted by the existing XUI v3 transport.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the v3 base URL is missing.</exception>
    private static ServerInfo BuildConfiguredPanelServerInfo(AppConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.XuiV3ApiBaseUrl))
            throw new InvalidOperationException("XuiV3ApiBaseUrl is not configured.");

        return new ServerInfo
        {
            ApiVersion = "v3",
            ApiToken = config.XuiV3ApiToken,
            Url = config.XuiV3ApiBaseUrl.TrimEnd('/'),
            RootPath = (config.XuiV3ApiRootPath ?? string.Empty).Trim('/'),
            SubLinkUrl = string.IsNullOrWhiteSpace(config.XuiV3SubLinkBaseUrl)
                ? null
                : config.XuiV3SubLinkBaseUrl.TrimEnd('/'),
            Name = "Configured V3 Panel"
        };
    }

    /// <summary>
    /// Returns the enabled scan interval after enforcing the documented runtime safety range.
    /// </summary>
    /// <param name="config">Current application configuration snapshot.</param>
    /// <returns>Whole minutes from 5 through 1440.</returns>
    /// <exception cref="InvalidOperationException">Thrown for an out-of-range reloaded configuration value.</exception>
    private static int GetValidatedIntervalMinutes(AppConfig config)
    {
        var value = config.VolumeExpirationReminderIntervalMinutes;
        if (value is < 5 or > 1440)
        {
            throw new InvalidOperationException(
                $"VolumeExpirationReminderIntervalMinutes must be between 5 and 1440; actual value is {value}.");
        }

        return value;
    }

    /// <summary>
    /// Excludes configured super-admin ids from customer traffic reminders.
    /// </summary>
    /// <param name="config">Current configuration snapshot containing global admin Telegram ids.</param>
    /// <param name="telegramUserId">Numeric account owner id.</param>
    /// <returns><c>true</c> when the owner is a configured super-admin.</returns>
    private static bool IsSuperAdmin(AppConfig config, long telegramUserId)
        => config.AdminsUserIds?.Contains(telegramUserId) == true;

    /// <summary>
    /// Builds a bot-scoped key for in-memory Telegram rate-limit timestamps.
    /// </summary>
    /// <param name="botId">Originating bot id.</param>
    /// <param name="chatId">Private Telegram chat id.</param>
    /// <returns>Ordinal in-memory key; it is never persisted or exposed.</returns>
    private static string BuildChatRateKey(string botId, long chatId)
        => $"{botId}:{chatId}";
}

/// <summary>
/// Couples one normalized complete-list snapshot with its initial volume-reminder eligibility decision.
/// </summary>
internal sealed class XuiV3VolumeReminderEvaluatedClient
{
    /// <summary>
    /// Original complete-list client retained only in memory for identity-checked reminder-comment enrichment.
    /// Its email, UUID, SubId, and raw comment must never be written to structured logs or users.db.
    /// </summary>
    public XuiV3Client ListClient { get; init; }
    /// <summary>Normalized list snapshot containing usage, ownership, and separate expiry sources.</summary>
    public XuiV3ClientUsageSnapshot Snapshot { get; init; }
    /// <summary>Initial decision used directly or routed through bounded GET-only verification.</summary>
    public XuiV3VolumeReminderEligibilityResult InitialEligibility { get; init; }
}

/// <summary>
/// Detached outcome of an optional GET-only expiry verification, including its durable retry schedule and reusable
/// user-comment result when a matching detail response was available.
/// </summary>
internal sealed class XuiV3VolumeEligibilityProbeResult
{
    /// <summary>Final eligibility decision used to persist the current observation.</summary>
    public XuiV3VolumeReminderEligibilityResult Eligibility { get; init; }
    /// <summary>Whether a direct panel GET was attempted during this scan.</summary>
    public bool Attempted { get; init; }
    /// <summary>UTC timestamp of the attempted direct GET, or null when durable backoff skipped it.</summary>
    public DateTime? AttemptedAtUtc { get; init; }
    /// <summary>UTC time at which another contradictory-expiry GET may run, or null when no backoff is required.</summary>
    public DateTime? NextAttemptAtUtc { get; init; }
    /// <summary>
    /// Comment result extracted from the same identity-checked GET, or null when no direct response was available.
    /// </summary>
    public XuiV3ReminderCommentResolution CommentResolution { get; init; }

    /// <summary>
    /// Creates a result for a scan that retained an existing durable probe backoff.
    /// </summary>
    /// <param name="eligibility">Current list decision, normally <c>needs_readonly_verification</c>.</param>
    /// <returns>A detached result that tells persistence to preserve prior probe timestamps.</returns>
    public static XuiV3VolumeEligibilityProbeResult NotAttempted(
        XuiV3VolumeReminderEligibilityResult eligibility)
        => new()
        {
            Eligibility = eligibility ?? throw new ArgumentNullException(nameof(eligibility))
        };

    /// <summary>
    /// Creates a result for one completed or failed GET-only verification attempt.
    /// </summary>
    /// <param name="eligibility">Sanitized final decision derived from the direct response or safe failure category.</param>
    /// <param name="attemptedAtUtc">UTC timestamp at which the direct GET began.</param>
    /// <param name="nextAttemptAtUtc">Optional UTC end of the durable retry backoff.</param>
    /// <param name="commentResolution">
    /// Optional user-comment result extracted from the same detail response. It contains no raw metadata or id.
    /// </param>
    /// <returns>A detached result whose probe timestamps should replace the persisted schedule.</returns>
    public static XuiV3VolumeEligibilityProbeResult FromAttempt(
        XuiV3VolumeReminderEligibilityResult eligibility,
        DateTime attemptedAtUtc,
        DateTime? nextAttemptAtUtc,
        XuiV3ReminderCommentResolution commentResolution = null)
        => new()
        {
            Eligibility = eligibility ?? throw new ArgumentNullException(nameof(eligibility)),
            Attempted = true,
            AttemptedAtUtc = attemptedAtUtc,
            NextAttemptAtUtc = nextAttemptAtUtc,
            CommentResolution = commentResolution
        };
}
