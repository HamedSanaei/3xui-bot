using System.Text;
using Adminbot.Domain;
using Adminbot.Domain.Logging;
using Adminbot.Infrastructure.Xui;
using Adminbot.Utils;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// Provides authenticated XUI v3 panel operations and normalized bot-facing account results.
/// </summary>
/// <remarks>
/// Public API methods receive server credentials from trusted runtime configuration. Panel URLs, bearer tokens,
/// request paths containing email/SubId, response bodies, and returned proxy configurations are sensitive.
/// The adapter excludes them from diagnostics. Never forward them to Telegram callbacks or logs.
/// </remarks>
public class ApiServicev3
{
    /// <summary>
    /// Recommended overall wall-clock budget for one foreground XUI v3 read. The whole logical request — every
    /// attempt, all backoff, and response reading — must finish inside this window. Production default: 12 seconds.
    /// </summary>
    public static readonly TimeSpan DefaultForegroundReadOverallBudget = TimeSpan.FromSeconds(12);

    /// <summary>
    /// Hard upper bound for the overall foreground XUI v3 read budget. A foreground logical read is capped at
    /// 15 seconds regardless of configuration so a single interactive Telegram lane can never be held by backend
    /// retry policy for a provider-oriented timeout.
    /// </summary>
    public static readonly TimeSpan ForegroundReadOverallHardCap = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Detects whether a panel can answer the v3 API. If a version is forced on ServerInfo or configuration,
    /// that value wins. Otherwise it probes the v3 clients endpoint with Bearer auth, then falls back to v2 cookie auth.
    /// </summary>
    public static async Task<XuiPanelApiVersion> DetectPanelVersionAsync(
        ServerInfo serverInfo,
        IConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        var appConfig = configuration.Get<AppConfig>() ?? new AppConfig();
        var forced = (serverInfo.ApiVersion ?? appConfig.XuiApiVersionMode ?? "auto").Trim().ToLowerInvariant();

        if (serverInfo.PanelMajorVersion >= 3 || forced == "v3" || forced == "3")
            return XuiPanelApiVersion.V3;

        if (serverInfo.PanelMajorVersion > 0 && serverInfo.PanelMajorVersion < 3 || forced == "v2" || forced == "2")
            return XuiPanelApiVersion.V2;

        try
        {
            var response = await GetClientsAsync(serverInfo, configuration, cancellationToken);
            if (response.Success)
                return XuiPanelApiVersion.V3;
        }
        catch
        {
            // v3 probe failed; cookie probe below decides whether the old API is still usable.
        }

        try
        {
            var cookie = await ApiService.LoginAndGetSessionCookie(serverInfo);
            if (!string.IsNullOrWhiteSpace(cookie))
                return XuiPanelApiVersion.V2;
        }
        catch
        {
        }

        return XuiPanelApiVersion.Unknown;
    }

    /// <summary>
    /// Creates a user account after automatic API version detection. v2 calls the existing ApiService;
    /// v3 uses Bearer auth and the first matching/mapped inbound IDs.
    /// </summary>
    public static async Task<XuiV3AccountCreationResult> CreateUserAccountAutoAsync(
        AccountDto accountDto,
        IConfiguration configuration,
        XuiV3CreateAccountOptions options = null,
        CancellationToken cancellationToken = default)
    {
        var version = await DetectPanelVersionAsync(accountDto.ServerInfo, configuration, cancellationToken);
        if (version == XuiPanelApiVersion.V2)
        {
            var ok = await ApiService.CreateUserAccount(accountDto);
            return new XuiV3AccountCreationResult
            {
                Success = ok,
                ApiVersion = version,
                Email = ok ? accountDto.TelegramUserId.ToString() : null
            };
        }

        if (version != XuiPanelApiVersion.V3)
        {
            return new XuiV3AccountCreationResult
            {
                Success = false,
                ApiVersion = version,
                Message = "Could not detect a usable 3X-UI API version."
            };
        }

        return await CreateUserAccountAsync(accountDto, configuration, options, cancellationToken);
    }

    /// <summary>
    /// Creates a v3 client and attaches it to one or more inbounds.
    /// The inbound IDs must be supplied explicitly through options.InboundIds.
    /// </summary>
    /// <param name="accountDto">Required detached account request and panel descriptor; never log its credentials.</param>
    /// <param name="configuration">Runtime transport configuration containing private panel authentication.</param>
    /// <param name="options">Creation options; durable business keys make repeated calls GET-only recovery. An optional foreground network budget requires a durable key/store and never changes the immutable business intent.</param>
    /// <param name="cancellationToken">Caller shutdown/cancellation, distinct from the optional local network deadline.</param>
    /// <returns>A verified creation result or a safe unresolved/failed result. An unresolved result never proves non-creation or authorizes another POST.</returns>
    /// <remarks>
    /// Client identity is persisted before POST when a durable operation key is supplied. No SQLite transaction spans HTTP.
    /// A supplied tenant receipt must still be pending at the durable authorization of a courtesy POST.
    /// Courtesy creation requires authenticated read-back UUID proof before delivering an account, even if the
    /// add was accepted. A restart reuses the same reservation and performs GET only.
    /// A foreground network budget starts after reservation and covers the single POST, GET-only recovery, and optional
    /// detail/link retrieval together. Expiry retains ambiguity unless positive proof exists; positive proof is persisted
    /// independently of the network token and survives unavailable optional links. Caller cancellation still propagates.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The supplied foreground network budget is not positive.</exception>
    /// <exception cref="InvalidOperationException">Bounded or courtesy creation lacks a durable key/store, or the reservation conflicts with the request.</exception>
    /// <example><code>var result = await ApiServicev3.CreateUserAccountAsync(request, configuration, durableOptions, cancellationToken);</code></example>
    public static async Task<XuiV3AccountCreationResult> CreateUserAccountAsync(
        AccountDto accountDto,
        IConfiguration configuration,
        XuiV3CreateAccountOptions options = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new XuiV3CreateAccountOptions();
        if (RequiresVerifiedCourtesyUuid(options) && options.OperationStore == null)
            throw new InvalidOperationException("Courtesy creation requires a durable operation store.");
        if (options.ForegroundNetworkBudget is { } requestedBudget)
        {
            if (requestedBudget <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(options), "Foreground creation network budget must be positive.");
            if (string.IsNullOrWhiteSpace(options.OperationKey) || options.OperationStore == null)
                throw new InvalidOperationException("Bounded creation requires a durable operation key and store.");
        }
        using var networkCancellation = options.ForegroundNetworkBudget.HasValue
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : null;
        var networkToken = networkCancellation?.Token ?? cancellationToken;
        var client = BuildClientPayload(accountDto, options);
        if (string.IsNullOrWhiteSpace(options.OperationKey))
            return await CreateUserAccountCoreAsync(accountDto, configuration, options, client, cancellationToken, networkToken);
        if (options.OperationStore == null) throw new InvalidOperationException("Durable creation requires its operation store.");
        var inbounds = options.InboundIds?.Distinct().Order().ToList() ?? new List<int>();
        if (inbounds.Count == 0) throw new InvalidOperationException("No inbound IDs were provided for the v3 account.");
        var reservation = await options.OperationStore.ReserveAsync(new XuiV3CreationOperation
        {
            OperationKey = options.OperationKey,
            TelegramUserId = accountDto.TelegramUserId,
            PanelKey = XuiV3LinkChangeOperationStore.BuildPanelKey(accountDto.ServerInfo),
            ClientJson = JsonConvert.SerializeObject(client), InboundIdsJson = JsonConvert.SerializeObject(inbounds),
            BusinessParametersJson = JsonConvert.SerializeObject(new
            {
                accountDto.TotoalGB, accountDto.SelectedPeriod, options.TrafficGb, options.TrafficBytes,
                options.DurationDays, options.LimitIp, options.UseVisionFlow, options.StartExpiryAfterFirstUse, options.PriceToman
            }),
            AuthorizedByKey = options.AuthorizedByKey,
            CreatedAtUtc = DateTime.UtcNow
        }, cancellationToken);
        client = JsonConvert.DeserializeObject<XuiV3ClientPayload>(reservation.Operation.ClientJson);
        if (networkCancellation != null)
            networkCancellation.CancelAfter(options.ForegroundNetworkBudget.Value > ForegroundReadOverallHardCap
                ? ForegroundReadOverallHardCap
                : options.ForegroundNetworkBudget.Value);
        XuiV3AccountCreationResult result;
        if (reservation.Operation.Outcome == XuiV3CreationOutcome.Applied && !RequiresVerifiedCourtesyUuid(options))
        {
            // Durable positive proof survives an unavailable follow-up GET; return the reserved known account.
            var knownGb = options.TrafficGb > 0 ? options.TrafficGb : Convert.ToInt32(accountDto.TotoalGB);
            var knownBytes = options.TrafficBytes > 0 ? options.TrafficBytes : ApiService.ConvertGBToBytes(knownGb);
            return await BuildAccountCreationResultFromKnownClientAsync(accountDto, configuration, client, null,
                inbounds, knownGb, knownBytes, options, null, cancellationToken, networkToken);
        }
        if (reservation.Operation.Outcome == XuiV3CreationOutcome.DefinitiveRejected)
            return new XuiV3AccountCreationResult { Success = false, ApiVersion = XuiPanelApiVersion.V3,
                Message = XuiV3UserSafeError.ForAccountCreation("creation definitively rejected") };
        if (reservation.MayCreate && await options.OperationStore.TryStartPostAsync(options.OperationKey, cancellationToken, options.PendingTenantReceiptId))
        {
            try
            {
                result = await CreateUserAccountCoreAsync(accountDto, configuration, options, client, cancellationToken, networkToken);
            }
            finally
            {
                // If no authoritative outcome was committed, every interruption stays GET-only. This token is
                // independent of a cancelled HTTP request, and a failed save still leaves PostStarted safely blocking.
                using var persistence = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await options.OperationStore.MarkFailureAsync(options.OperationKey, XuiV3CreationOutcome.Ambiguous, persistence.Token);
            }
        }
        else
        {
            // Absence after a timeout does not prove that a previous POST will never commit. Never issue another add.
            var trafficGb = options.TrafficGb > 0 ? options.TrafficGb : Convert.ToInt32(accountDto.TotoalGB);
            var trafficBytes = options.TrafficBytes > 0 ? options.TrafficBytes : ApiService.ConvertGBToBytes(trafficGb);
            result = await TryRecoverCreatedClientAsync(accountDto, configuration, client, inbounds, trafficGb,
                trafficBytes, options, null, cancellationToken, networkToken) ?? new XuiV3AccountCreationResult
                {
                    Success = false, ApiVersion = XuiPanelApiVersion.V3, Email = client.Email,
                    Message = XuiV3UserSafeError.ForAccountCreation("creation result requires reconciliation")
                };
        }
        return result;
    }

    /// <summary>Performs the single authorized addClient and the existing safe read-back recovery sequence.</summary>
    /// <param name="accountDto">Detached account request and authenticated panel descriptor.</param>
    /// <param name="configuration">Private transport configuration.</param>
    /// <param name="options">Validated creation options.</param>
    /// <param name="client">Exact generated or durably reserved client identity, never regenerated during recovery.</param>
    /// <param name="cancellationToken">Caller cancellation; it is not cancelled merely because the local network budget expires.</param>
    /// <param name="networkCancellationToken">One cooperative deadline shared by POST, read-back and optional links; never used to discard authoritative local proof.</param>
    /// <returns>Verified creation or a safe ambiguous/failed result; callers must not blindly retry creation.</returns>
    /// <remarks>NoAutomaticRetry remains the addClient transport boundary. Expired network work is awaited before returning.
    /// Only GETs resolve uncertainty. A duplicate hint from either HTTP or JSON never proves application.
    /// Existing durable claims and positive proof survive optional read failures.</remarks>
    /// <example><code>var result = await CreateUserAccountCoreAsync(request, configuration, options, reservedClient, callerToken, networkToken);</code></example>
    /// <exception cref="OperationCanceledException">The caller cancels; durable uncertainty is preserved by the outer wrapper.</exception>
    private static async Task<XuiV3AccountCreationResult> CreateUserAccountCoreAsync(
        AccountDto accountDto, IConfiguration configuration, XuiV3CreateAccountOptions options,
        XuiV3ClientPayload client, CancellationToken cancellationToken, CancellationToken networkCancellationToken)
    {
        options ??= new XuiV3CreateAccountOptions();

        var inboundIds = options.InboundIds?.Distinct().ToList() ?? new List<int>();
        if (inboundIds.Count == 0)
            throw new InvalidOperationException("No inbound IDs were provided for the v3 account.");

        var trafficGb = options.TrafficGb > 0 ? options.TrafficGb : Convert.ToInt32(accountDto.TotoalGB);
        var trafficBytes = options.TrafficBytes > 0 ? options.TrafficBytes : ApiService.ConvertGBToBytes(trafficGb);
        XuiV3ApiResponse<JToken> response;
        try
        {
            using var stage = TelegramUpdateLatencyScope.Current?.Measure(TelegramUpdateStage.XuiMutation) ?? default;
            response = await AddClientAsync(
                accountDto.ServerInfo,
                configuration,
                new XuiV3ClientCreateRequest { Client = client, InboundIds = inboundIds },
                networkCancellationToken);
        }
        catch (Exception ex) when (IsTransientXuiTransportException(ex, cancellationToken))
        {
            var recovered = await TryRecoverCreatedClientAsync(
                accountDto,
                configuration,
                client,
                inboundIds,
                trafficGb,
                trafficBytes,
                options,
                responseObj: null,
                cancellationToken,
                networkCancellationToken);

            return recovered ?? BuildTransientCreationFailure(configuration, client.Email, ex);
        }
        catch (XuiV3ApiException ex) when (ex.PossibleDuplicate)
        {
            var recovered = await TryRecoverCreatedClientAsync(
                accountDto,
                configuration,
                client,
                inboundIds,
                trafficGb,
                trafficBytes,
                options,
                responseObj: null,
                cancellationToken,
                networkCancellationToken);

            if (recovered != null)
                return recovered;

            throw;
        }

        if (!response.Success)
        {
            // Only explicit validation failures known to precede mutation are terminal. Arbitrary success=false
            // messages (including duplicate and internal errors) are not proof that no partial commit occurred.
            if (IsDefinitiveCreationRejection(response.Msg) && options.OperationStore != null && !string.IsNullOrWhiteSpace(options.OperationKey))
                await options.OperationStore.MarkFailureAsync(options.OperationKey, XuiV3CreationOutcome.DefinitiveRejected, cancellationToken);
            if (response.PossibleDuplicate)
            {
                var recovered = await TryRecoverCreatedClientAsync(
                    accountDto,
                    configuration,
                    client,
                    inboundIds,
                    trafficGb,
                    trafficBytes,
                    options,
                    response.Obj,
                    cancellationToken,
                    networkCancellationToken);

                if (recovered != null)
                    return recovered;
            }

            return new XuiV3AccountCreationResult
            {
                Success = false,
                ApiVersion = XuiPanelApiVersion.V3,
                Email = client.Email,
                Message = XuiV3UserSafeError.ForAccountCreation(response.Msg)
            };
        }

        // Authoritative add success proves application even when subsequent GET/link retrieval fails.
        await MarkCreationAppliedAsync(options);
        try
        {
            return await BuildAccountCreationResultAsync(
                accountDto,
                configuration,
                client,
                inboundIds,
                trafficGb,
                trafficBytes,
                options,
                response.Obj,
                cancellationToken,
                networkCancellationToken);
        }
        catch (Exception ex) when (IsTransientXuiTransportException(ex, cancellationToken) || ex is XuiV3ApiException)
        {
            // POST success is authoritative; optional read-back failure cannot turn it into failed provisioning.
            return await BuildAccountCreationResultFromKnownClientAsync(accountDto, configuration, client, null,
                inboundIds, trafficGb, trafficBytes, options, response.Obj, cancellationToken, networkCancellationToken);
        }
    }

    /// <summary>Records panel application even when its network lifetime or caller has just been cancelled.</summary>
    /// <param name="options">Required creation options containing the original durable key/store; untracked legacy creations require no receipt write.</param>
    /// <returns>A task completing after Applied proof commits, or immediately when no durable operation is configured.</returns>
    /// <remarks>
    /// Called only after an accepted POST or exact identity/inbound read-back. POST acceptance does not prove a UUID;
    /// tenant-card courtesy delivery separately records authenticated GET evidence. A fifteen-second local token
    /// prevents optional HTTP expiry from losing proof and authorizing compensation for an account that exists.
    /// No network request, wallet, ledger or tenant balance mutation runs inside this persistence step.
    /// </remarks>
    /// <exception cref="OperationCanceledException">The independent local persistence deadline expires; callers must not replay the POST.</exception>
    /// <example><code>await MarkCreationAppliedAsync(options);</code></example>
    private static async Task MarkCreationAppliedAsync(XuiV3CreateAccountOptions options)
    {
        if (options.OperationStore == null || string.IsNullOrWhiteSpace(options.OperationKey))
            return;
        using var persistence = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await options.OperationStore.MarkAppliedAsync(options.OperationKey, persistence.Token);
    }

    /// <summary>Identifies tenant-card courtesy creations that must store a panel-assigned UUID before delivery.</summary>
    /// <param name="options">Required creation options; the internal operation key, not customer input, identifies this path.</param>
    /// <returns>True only for the tenant-card provisional-create namespace.</returns>
    private static bool RequiresVerifiedCourtesyUuid(XuiV3CreateAccountOptions options)
        => options.OperationKey?.StartsWith(Adminbot.Services.TenantCardProvisionalProvisioningService.CreateOperationPrefix, StringComparison.Ordinal) == true;

    /// <summary>
    /// Builds the final account creation result after the panel has accepted the add-client request.
    /// </summary>
    /// <param name="accountDto">
    /// Bot-facing account request that contains the Telegram owner id, target panel, selected service, period, and
    /// user-facing traffic values.
    /// </param>
    /// <param name="configuration">Application configuration used for XUI v3 API timeout, retry, and token settings.</param>
    /// <param name="client">The client payload that was submitted to 3x-ui.</param>
    /// <param name="inboundIds">The active XUI inbound ids that the client was attached to.</param>
    /// <param name="trafficGb">Display traffic limit in GB for the bot message and saved state.</param>
    /// <param name="trafficBytes">Traffic limit in bytes that was sent to the panel.</param>
    /// <param name="options">Resolved creation options that control duration, status persistence, and metadata.</param>
    /// <param name="responseObj">Raw successful add-client API response from the panel, stored for diagnostics.</param>
    /// <param name="cancellationToken">Caller cancellation, distinct from the network deadline after positive creation proof.</param>
    /// <param name="networkCancellationToken">Shared creation network token cancelling this detail read and optional links.</param>
    /// <returns>
    /// A creation result using the real panel client when available. Courtesy results fail closed if the UUID is not proved.
    /// </returns>
    /// <remarks>
    /// The add-client endpoint can succeed while later reads are slow after a 3x-ui update. This method is deliberately
    /// separated from the add step so callers can retry/recover the read side without sending another add request.
    /// These GETs consume the remaining original network lifetime rather than starting a new timeout window.
    /// </remarks>
    /// <exception cref="OperationCanceledException">The caller or shared network lifetime cancels the optional detail read; the already-persisted Applied proof remains valid.</exception>
    /// <example><code>var result = await BuildAccountCreationResultAsync(request, configuration, client, inbounds, gb, bytes, options, response, callerToken, networkToken);</code></example>
    private static async Task<XuiV3AccountCreationResult> BuildAccountCreationResultAsync(
        AccountDto accountDto,
        IConfiguration configuration,
        XuiV3ClientPayload client,
        List<int> inboundIds,
        int trafficGb,
        long trafficBytes,
        XuiV3CreateAccountOptions options,
        JToken responseObj,
        CancellationToken cancellationToken,
        CancellationToken networkCancellationToken)
    {
        var panelClientResponse = await GetClientAsync(accountDto.ServerInfo, configuration, client.Email, networkCancellationToken,
            suppressIdentifierBearingRetryLogs: RequiresVerifiedCourtesyUuid(options));
        var panelClient = panelClientResponse.Success && panelClientResponse.Obj != null
            ? panelClientResponse.Obj
            : null;

        return await BuildAccountCreationResultFromKnownClientAsync(
            accountDto,
            configuration,
            client,
            panelClient,
            inboundIds,
            trafficGb,
            trafficBytes,
            options,
            responseObj,
            cancellationToken,
            networkCancellationToken);
    }

    /// <summary>
    /// Builds a creation result from a panel client that is already known or has just been recovered by email.
    /// </summary>
    /// <param name="accountDto">Original bot account request that owns the saved state and subscription base link.</param>
    /// <param name="configuration">Application configuration used for XUI v3 link lookup.</param>
    /// <param name="client">Submitted client payload used as a fallback when the panel omits a field.</param>
    /// <param name="panelClient">Client row read back from the panel, or <c>null</c> when only add-client success is known.</param>
    /// <param name="inboundIds">Inbound ids that were selected from the active service plan.</param>
    /// <param name="trafficGb">Traffic amount in GB shown to the Telegram user.</param>
    /// <param name="trafficBytes">Traffic amount in bytes stored in the result for downstream sync and logs.</param>
    /// <param name="options">Creation options that control whether legacy user state is saved.</param>
    /// <param name="responseObj">Raw successful add-client response, when available.</param>
    /// <param name="cancellationToken">Caller cancellation; never cancelled by local network expiry alone.</param>
    /// <param name="networkCancellationToken">Original creation network lifetime for the optional link read; an expired lifetime skips that read.</param>
    /// <returns>
    /// A successful creation result (possibly without a config link), or an unresolved courtesy result when authenticated
    /// UUID proof cannot be recorded. Neither result permits replaying an already authorized POST.
    /// </returns>
    /// <remarks>
    /// Link lookup is best-effort once the panel client has been confirmed. Returning the real panel UUID is more
    /// important than failing the whole purchase because the link endpoint timed out.
    /// A local network deadline cannot downgrade positive proof. Subscription URLs are built locally from the
    /// accepted or durably reserved SubId; state persistence remains outside that network deadline.
    /// Owned order read-backs must match the reserved owner, email and SubId. A valid observed UUID is pinned
    /// to the existing journal for future delivery checks, independently of the optional configuration lookup.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The owned delivery identity conflicts with the panel reservation.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels; no second add request is made.</exception>
    /// <example><code>var result = await BuildAccountCreationResultFromKnownClientAsync(request, configuration, submitted, observed, inbounds, gb, bytes, options, response, callerToken, networkToken);</code></example>
    private static async Task<XuiV3AccountCreationResult> BuildAccountCreationResultFromKnownClientAsync(
        AccountDto accountDto,
        IConfiguration configuration,
        XuiV3ClientPayload client,
        XuiV3Client panelClient,
        List<int> inboundIds,
        int trafficGb,
        long trafficBytes,
        XuiV3CreateAccountOptions options,
        JToken responseObj,
        CancellationToken cancellationToken,
        CancellationToken networkCancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (RequiresVerifiedCourtesyUuid(options))
        {
            // Neither the POST response nor a derived subscription link attests the live client identity.
            if (options.OperationStore == null || !MatchesReservedCreation(client, panelClient) ||
                panelClient.InboundIds == null || !inboundIds.All(panelClient.InboundIds.Contains))
                return UnverifiedCourtesyCreation(client.Email);
            using var persistence = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            if (!await options.OperationStore.RecordVerifiedPanelUuidAsync(options.OperationKey,
                XuiV3LinkChangeOperationStore.BuildPanelKey(accountDto.ServerInfo), panelClient, persistence.Token))
                return UnverifiedCourtesyCreation(client.Email);
        }
        else if (panelClient != null && options.OperationStore != null &&
                 options.OperationKey?.StartsWith("create:purchase:", StringComparison.Ordinal) == true)
        {
            // Never attach a different customer's GET result to an authoritative, already-applied creation.
            if (!MatchesReservedCreation(client, panelClient))
                throw new InvalidOperationException("Created purchase identity conflict.");
            if (Guid.TryParseExact(panelClient.Uuid, "D", out var uuid) && uuid != Guid.Empty &&
                !await options.OperationStore.RecordVerifiedPanelUuidAsync(options.OperationKey,
                    XuiV3LinkChangeOperationStore.BuildPanelKey(accountDto.ServerInfo), panelClient, cancellationToken))
                throw new InvalidOperationException("Created purchase identity could not be pinned.");
        }
        XuiV3ApiResponse<List<string>> links = null;
        try
        {
            if (!networkCancellationToken.IsCancellationRequested)
                links = await GetClientLinksAsync(accountDto.ServerInfo, configuration, client.Email, networkCancellationToken);
        }
        catch (Exception ex) when (IsTransientXuiTransportException(ex, cancellationToken) || ex is XuiV3ApiException)
        {
            Console.WriteLine($"[XUIv3] Optional creation link lookup failed. ErrorType={ex.GetType().Name}");
        }

        var configLink = links?.Obj?.FirstOrDefault();
        var linkUuid = TryExtractUuidFromConfigLink(configLink, out var extractedUuid) ? extractedUuid : null;
        var subLink = BuildSubscriptionLink(accountDto.ServerInfo, FirstNonWhiteSpace(panelClient?.SubId, client.SubId, client.Email));

        if (options.SaveUserStatus)
        {
            var userStateStore = UserStateStore.ForConfiguredDatabase();
            await userStateStore.SaveUserStatus(new User
            {
                Id = accountDto.TelegramUserId,
                ConfigLink = configLink,
                Email = client.Email,
                SubLink = subLink,
                SelectedCountry = accountDto.SelectedCountry,
                SelectedPeriod = accountDto.SelectedPeriod,
                TotoalGB = accountDto.TotoalGB,
                Type = accountDto.AccType,
                AccountCounter = accountDto.AccountCounter
            });
        }

        return new XuiV3AccountCreationResult
        {
            Success = true,
            ApiVersion = XuiPanelApiVersion.V3,
            Email = panelClient?.Email ?? client.Email,
            Uuid = FirstNonWhiteSpace(panelClient?.Uuid, linkUuid, client.Uuid),
            SubId = FirstNonWhiteSpace(panelClient?.SubId, client.SubId),
            ConfigLink = configLink,
            SubLink = subLink,
            TrafficGb = trafficGb,
            TrafficBytes = trafficBytes,
            // 3x-ui 3.4.x may return top-level expiryTime as zero while exposing the actual value in traffic or extra.
            // Resolve all panel representations before falling back to the payload that created this client.
            ExpiryTime = ResolveCreatedClientExpiryTime(panelClient, client),
            DurationDays = options.DurationDays,
            Comment = FirstNonWhiteSpace(panelClient?.Comment, client.Comment),
            InboundIds = inboundIds,
            RawResponse = responseObj
        };
    }

    /// <summary>
    /// Returns an unresolved creation result when the courtesy UUID was not durably proved.
    /// </summary>
    /// <param name="email">Private reserved panel email, never logged here.</param>
    /// <returns>An unresolved result; the caller retains the original operation and uses only GET on retry.</returns>
    private static XuiV3AccountCreationResult UnverifiedCourtesyCreation(string email)
        => new() { Success = false, ApiVersion = XuiPanelApiVersion.V3, Email = email,
            Message = XuiV3UserSafeError.ForAccountCreation("creation result requires reconciliation") };

    /// <summary>
    /// Resolves the effective expiry value for a newly created XUI v3 client from all panel response shapes.
    /// </summary>
    /// <param name="panelClient">
    /// Nullable client row read back after creation; null uses the submitted expiry after authoritative POST success. Version 3.4.x may expose its effective expiry in nested traffic
    /// or extension data while leaving the inherited top-level value at zero.
    /// </param>
    /// <param name="submittedClient">
    /// Original payload sent to the panel. Its expiry is used only when the panel response does not expose a non-zero
    /// expiry value, preserving a normal fixed-date account from being displayed as unlimited.
    /// </param>
    /// <returns>
    /// The effective Unix-millisecond expiry timestamp, a negative first-use duration, or zero only when both panel
    /// and submitted payload genuinely represent an unlimited account.
    /// </returns>
    /// <remarks>
    /// This helper affects only the user-facing creation result. It does not change the expiry persisted by 3x-ui.
    /// </remarks>
    private static long ResolveCreatedClientExpiryTime(XuiV3Client panelClient, XuiV3ClientPayload submittedClient)
    {
        if (panelClient != null && panelClient.ExpiryTime != 0)
            return panelClient.ExpiryTime;

        var trafficExpiryTime = panelClient?.Traffic?.ExpiryTime ?? 0;
        if (trafficExpiryTime != 0)
            return trafficExpiryTime;

        var extraExpiryTime = ReadClientExtraLong(panelClient, "expiryTime", "expiry_time", "expiry");
        if (extraExpiryTime != 0)
            return extraExpiryTime;

        return submittedClient?.ExpiryTime ?? 0;
    }

    /// <summary>
    /// Reads a long-valued field from the extension data returned by one XUI v3 client response.
    /// </summary>
    /// <param name="client">Panel client whose extension JSON should be inspected. Null clients return zero.</param>
    /// <param name="keys">Candidate JSON property names in priority order.</param>
    /// <returns>The first parseable non-zero value, or zero when no candidate property is available.</returns>
    /// <remarks>
    /// 3x-ui response compatibility varies by panel version, so expiry fields must not rely on one fixed JSON shape.
    /// </remarks>
    private static long ReadClientExtraLong(XuiV3Client client, params string[] keys)
    {
        if (client?.Extra == null || keys == null)
            return 0;

        foreach (var key in keys)
        {
            if (string.IsNullOrWhiteSpace(key) || !client.Extra.TryGetValue(key, out var token) || token == null)
                continue;

            if (token.Type == JTokenType.Integer && token.Value<long>() != 0)
                return token.Value<long>();

            if (long.TryParse(token.ToString(), out var parsed) && parsed != 0)
                return parsed;
        }

        return 0;
    }

    /// <summary>
    /// Attempts to recover a successful creation result by reading the client email after a transient add/read failure.
    /// </summary>
    /// <param name="accountDto">Original account request containing the target XUI server and Telegram owner id.</param>
    /// <param name="configuration">Application configuration for XUI v3 retries and authentication.</param>
    /// <param name="client">Client payload whose email is used as the idempotency key on the panel.</param>
    /// <param name="inboundIds">Inbound ids selected for the account creation attempt.</param>
    /// <param name="trafficGb">Traffic amount in GB that should be reported if recovery succeeds.</param>
    /// <param name="trafficBytes">Traffic amount in bytes that should be reported if recovery succeeds.</param>
    /// <param name="options">Creation options used for state persistence and metadata.</param>
    /// <param name="responseObj">Raw add-client response, when the add call completed before the later failure.</param>
    /// <param name="cancellationToken">Caller cancellation used to distinguish shutdown from a handled local network expiry.</param>
    /// <param name="networkCancellationToken">Original creation network lifetime; an expired token prevents further recovery HTTP.</param>
    /// <returns>
    /// The existing creation result after matching the panel client, an unresolved courtesy result when the UUID proof
    /// could not be recorded, or <c>null</c> if the read did not identify the reserved client.
    /// </returns>
    /// <remarks>
    /// This is the duplicate-protection path for ambiguous network failures. It never sends another add-client request;
    /// it only reads the panel by email and builds the result from the existing row.
    /// Recovery consumes only the remaining shared network lifetime. Positive exact-identity proof is persisted with
    /// a separate live local token; optional link expiry cannot erase it or release a paid debit/free quota.
    /// </remarks>
    /// <exception cref="OperationCanceledException">The caller cancels; uncertainty remains durably non-replayable.</exception>
    /// <example><code>var recovered = await TryRecoverCreatedClientAsync(request, configuration, reservedClient, inbounds, gb, bytes, options, response, callerToken, networkToken);</code></example>
    private static async Task<XuiV3AccountCreationResult> TryRecoverCreatedClientAsync(
        AccountDto accountDto,
        IConfiguration configuration,
        XuiV3ClientPayload client,
        List<int> inboundIds,
        int trafficGb,
        long trafficBytes,
        XuiV3CreateAccountOptions options,
        JToken responseObj,
        CancellationToken cancellationToken,
        CancellationToken networkCancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (networkCancellationToken.IsCancellationRequested)
            return null;
        using var stage = TelegramUpdateLatencyScope.Current?.Measure(TelegramUpdateStage.BusinessRecovery) ?? default;
        try
        {
            var panelClientResponse = await GetClientAsync(accountDto.ServerInfo, configuration, client.Email, networkCancellationToken,
                suppressIdentifierBearingRetryLogs: RequiresVerifiedCourtesyUuid(options));
            if (!panelClientResponse.Success || !MatchesReservedCreation(client, panelClientResponse.Obj)
                || panelClientResponse.Obj.InboundIds == null || !inboundIds.All(panelClientResponse.Obj.InboundIds.Contains))
                return null;
            await MarkCreationAppliedAsync(options);
            Console.WriteLine("[XUIv3] Creation recovered by identity-safe read-back.");
            return await BuildAccountCreationResultFromKnownClientAsync(
                accountDto,
                configuration,
                client,
                panelClientResponse.Obj,
                inboundIds,
                trafficGb,
                trafficBytes,
                options,
                responseObj,
                cancellationToken,
                networkCancellationToken);
        }
        catch (Exception ex) when (IsTransientXuiTransportException(ex, cancellationToken) || ex is XuiV3ApiException)
        {
            Console.WriteLine($"[XUIv3] Creation read-back inconclusive. ErrorType={ex.GetType().Name}");
            return null;
        }
    }

    /// <summary>
    /// Creates a user-facing failed creation result for a transient XUI v3 transport error.
    /// </summary>
    /// <param name="configuration">
    /// Application configuration used to write the complete masked diagnostic file entry for this final transient
    /// failure. The value comes from the active runtime configuration passed into account creation.
    /// </param>
    /// <param name="email">Generated account email that was being created.</param>
    /// <param name="exception">Transient transport exception observed while talking to the panel.</param>
    /// <returns>
    /// A failed account creation result that does not expose panel secrets and can be shown by bot flows as a retryable
    /// panel problem.
    /// </returns>
    /// <remarks>
    /// Returning a normal result object prevents a network glitch from escaping to Telegram polling and stopping the
    /// active receiver. The full transport exception is also written to the daily diagnostic file because this static
    /// service does not receive an injected application logger.
    /// </remarks>
    private static XuiV3AccountCreationResult BuildTransientCreationFailure(
        IConfiguration configuration,
        string email,
        Exception exception)
    {
        Console.WriteLine($"[XUIv3] Creation transport outcome uncertain. ErrorType={exception.GetType().Name}");
        return new XuiV3AccountCreationResult
        {
            Success = false,
            ApiVersion = XuiPanelApiVersion.V3,
            Email = email,
            Message = XuiV3UserSafeError.TemporaryAccountCreationFailureMessage
        };
    }


    /// <summary>Recognizes only explicit pre-mutation validation failures, never duplicate or arbitrary API failure text.</summary>
    /// <param name="message">Private provider response used only for classification; never logged.</param>
    /// <returns>True for the narrowly supported validation responses; all unrecognized errors stay ambiguous.</returns>
    /// <remarks>Transport status alone, absence, timeout and elapsed time are never proof of rejection.</remarks>
    /// <example><code>var rejected = !response.Success &amp;&amp; IsDefinitiveCreationRejection(response.Msg);</code></example>
    internal static bool IsDefinitiveCreationRejection(string message) => XuiWire.CreationRejection(message) != null;

    /// <summary>Verifies recovered identity without treating an unrelated same-email client as this creation.</summary>
    /// <param name="reserved">Required private identity persisted before POST.</param>
    /// <param name="found">Nullable panel read-back; credentials must not be displayed or logged.</param>
    /// <returns>True only for exact email, subscription identity and Telegram owner matches; a reserved UUID must also match.</returns>
    /// <remarks>Missing or conflicting identity leaves the reservation unresolved; no replacement POST is allowed.</remarks>
    internal static bool MatchesReservedCreation(XuiV3ClientPayload reserved, XuiV3Client found) => found != null
        && !string.IsNullOrWhiteSpace(reserved.Email) && !string.IsNullOrWhiteSpace(reserved.SubId)
        && string.Equals(reserved.Email, found.Email, StringComparison.Ordinal)
        && (string.IsNullOrWhiteSpace(reserved.Uuid) || string.Equals(reserved.Uuid, found.Uuid, StringComparison.Ordinal))
        && reserved.TgId == found.TgId
        && string.Equals(reserved.SubId, found.SubId, StringComparison.Ordinal);

    /// <summary>Recreates one pending delivery from an applied creation by reading the current account only.</summary>
    /// <param name="server">Authenticated XUI destination already checked against the purchase journal.</param>
    /// <param name="configuration">Trusted transport settings, never logged.</param>
    /// <param name="operation">Existing applied creation proof with private submitted identity and optional pinned UUID.</param>
    /// <param name="trafficGb">Accepted positive display quota in GB.</param>
    /// <param name="trafficBytes">Exact positive quota in bytes from the frozen order.</param>
    /// <param name="durationDays">Original duration in whole days, zero for an unlimited period.</param>
    /// <param name="token">Cancellation of read-only panel requests.</param>
    /// <returns>Private delivery data for the authorized buyer; never expose configuration or panel responses in logs.</returns>
    /// <remarks>Does not reserve, POST, save conversation fields or debit a wallet. A missing or changed identity blocks delivery.</remarks>
    /// <exception cref="InvalidOperationException">Current identity differs from the persisted reservation.</exception>
    /// <example><code>var delivery = await ReadPurchasedAccountAsync(panel, settings, creation, gb, bytes, days, token);</code></example>
    internal static async Task<XuiV3AccountCreationResult> ReadPurchasedAccountAsync(ServerInfo server,
        IConfiguration configuration, XuiV3CreationOperation operation, int trafficGb, long trafficBytes,
        int durationDays, CancellationToken token)
    {
        var submitted = JsonConvert.DeserializeObject<XuiV3ClientPayload>(operation.ClientJson);
        if (submitted == null || operation.Outcome != XuiV3CreationOutcome.Applied ||
            submitted.TgId != operation.TelegramUserId || submitted.TotalGB != trafficBytes ||
            string.IsNullOrWhiteSpace(submitted.Email) || operation.PanelKey != XuiV3LinkChangeOperationStore.BuildPanelKey(server))
            throw new InvalidOperationException("Stored purchase evidence conflict.");
        var response = await GetClientAsync(server, configuration, submitted.Email, token,
            suppressIdentifierBearingRetryLogs: true);
        if (!response.Success || !MatchesReservedCreation(submitted, response.Obj) ||
            (operation.VerifiedPanelUuid != null &&
             !string.Equals(operation.VerifiedPanelUuid, response.Obj.Uuid, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Live purchase identity conflict.");
        return await BuildAccountCreationResultFromKnownClientAsync(
            new AccountDto { ServerInfo = server, TelegramUserId = operation.TelegramUserId },
            configuration, submitted, response.Obj, JsonConvert.DeserializeObject<List<int>>(operation.InboundIdsJson),
            trafficGb, trafficBytes, new XuiV3CreateAccountOptions { DurationDays = durationDays, SaveUserStatus = false },
            null, token, token);
    }

    /// <summary>POST /login. Cookie-based UI login. Bearer-token callers do not need this method.</summary>
    /// <param name="serverInfo">Trusted panel origin and private login settings. Never log their contents.</param>
    /// <param name="twoFactorCode">Optional second factor required by some panels; not a customer identifier.</param>
    /// <param name="cancellationToken">Cancellation of the panel login request.</param>
    /// <returns>Private API envelope; inspect success before relying on the panel session.</returns>
    /// <remarks>Login is separate from the bearer-authenticated purchase recovery reads.</remarks>
    /// <example><code>var login = await LoginAsync(panel, cancellationToken: token);</code></example>
    public static Task<XuiV3ApiResponse<JToken>> LoginAsync(
        ServerInfo serverInfo,
        string twoFactorCode = null,
        CancellationToken cancellationToken = default)
    {
        var body = new
        {
            username = serverInfo.Username,
            password = serverInfo.Password,
            twoFactorCode
        };

        return SendAsync<JToken>(serverInfo, null, HttpMethod.Post, "/login", body, false, cancellationToken);
    }

    /// <summary>POST /logout. Clears a cookie session. API-token callers normally do not need this.</summary>
    public static Task<XuiV3ApiResponse<JToken>> LogoutAsync(
        ServerInfo serverInfo,
        IConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        return SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/logout", null, true, cancellationToken);
    }

    /// <summary>GET /csrf-token. Browser session helper. Bearer-token API calls skip CSRF.</summary>
    public static async Task<string> GetCsrfTokenAsync(
        ServerInfo serverInfo,
        IConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        var response = await SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, "/csrf-token", null, true, cancellationToken);
        return response.Obj?.Type == JTokenType.String ? response.Obj.Value<string>() : response.Obj?.ToString();
    }

    /// <summary>POST /getTwoFactorEnable. Checks whether OTP is required for cookie login.</summary>
    public static async Task<bool> GetTwoFactorEnabledAsync(
        ServerInfo serverInfo,
        IConfiguration configuration = null,
        CancellationToken cancellationToken = default)
    {
        var response = await SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/getTwoFactorEnable", null, false, cancellationToken);
        return response.Obj?.Value<bool>() == true;
    }

    /// <summary>GET /panel/api/inbounds/list. Lists full inbounds with settings, streamSettings, sniffing and clientStats.</summary>
    public static Task<XuiV3ApiResponse<List<XuiV3Inbound>>> GetInboundsAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<List<XuiV3Inbound>>(serverInfo, configuration, HttpMethod.Get, "/panel/api/inbounds/list", null, true, cancellationToken);

    /// <summary>GET /panel/api/inbounds/list/slim. Lists inbounds with smaller client payloads for picker/list screens.</summary>
    public static Task<XuiV3ApiResponse<List<XuiV3Inbound>>> GetInboundsSlimAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<List<XuiV3Inbound>>(serverInfo, configuration, HttpMethod.Get, "/panel/api/inbounds/list/slim", null, true, cancellationToken);

    /// <summary>GET /panel/api/inbounds/options. Lightweight inbound options for dropdowns and attach pickers.</summary>
    public static Task<XuiV3ApiResponse<List<XuiV3InboundOption>>> GetInboundOptionsAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<List<XuiV3InboundOption>>(serverInfo, configuration, HttpMethod.Get, "/panel/api/inbounds/options", null, true, cancellationToken);

    /// <summary>GET /panel/api/inbounds/get/{id}. Gets a single inbound by numeric ID.</summary>
    public static Task<XuiV3ApiResponse<XuiV3Inbound>> GetInboundAsync(ServerInfo serverInfo, IConfiguration configuration, int id, CancellationToken cancellationToken = default)
        => SendAsync<XuiV3Inbound>(serverInfo, configuration, HttpMethod.Get, $"/panel/api/inbounds/get/{id}", null, true, cancellationToken);

    /// <summary>
    /// POST /panel/api/inbounds/add. Creates an inbound. Body can include nested JSON settings and streamSettings.
    /// </summary>
    /// <remarks>
    /// Creating an inbound is a non-idempotent mutation, so transient failures are not automatically replayed; the
    /// request is sent exactly once with <see cref="XuiV3RequestRetryMode.NoAutomaticRetry"/>.
    /// </remarks>
    public static Task<XuiV3ApiResponse<JToken>> AddInboundAsync(ServerInfo serverInfo, IConfiguration configuration, XuiV3Inbound inbound, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/inbounds/add", inbound, true, cancellationToken, retryMode: XuiV3RequestRetryMode.NoAutomaticRetry);

    /// <summary>POST /panel/api/inbounds/del/{id}. Deletes an inbound and its client stats rows.</summary>
    public static Task<XuiV3ApiResponse<JToken>> DeleteInboundAsync(ServerInfo serverInfo, IConfiguration configuration, int id, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/inbounds/del/{id}", null, true, cancellationToken);

    /// <summary>POST /panel/api/inbounds/bulkDel. Deletes many inbounds in one call.</summary>
    public static Task<XuiV3ApiResponse<JToken>> BulkDeleteInboundsAsync(ServerInfo serverInfo, IConfiguration configuration, IEnumerable<int> ids, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/inbounds/bulkDel", new { ids = ids?.ToList() ?? new List<int>() }, true, cancellationToken);

    /// <summary>
    /// POST /panel/api/inbounds/import. Imports an inbound JSON blob exported from a panel.
    /// </summary>
    /// <remarks>
    /// Importing an inbound creates panel state and is non-idempotent, so the request is sent exactly once with
    /// <see cref="XuiV3RequestRetryMode.NoAutomaticRetry"/>.
    /// </remarks>
    public static Task<XuiV3ApiResponse<JToken>> ImportInboundAsync(ServerInfo serverInfo, IConfiguration configuration, object importPayload, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/inbounds/import", importPayload, true, cancellationToken, retryMode: XuiV3RequestRetryMode.NoAutomaticRetry);

    /// <summary>POST /panel/api/inbounds/update/{id}. Replaces an inbound configuration.</summary>
    public static Task<XuiV3ApiResponse<JToken>> UpdateInboundAsync(ServerInfo serverInfo, IConfiguration configuration, int id, XuiV3Inbound inbound, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/inbounds/update/{id}", inbound, true, cancellationToken);

    /// <summary>POST /panel/api/inbounds/setEnable/{id}. Toggles only the inbound enable flag.</summary>
    public static Task<XuiV3ApiResponse<JToken>> SetInboundEnabledAsync(ServerInfo serverInfo, IConfiguration configuration, int id, bool enable, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/inbounds/setEnable/{id}", new { enable }, true, cancellationToken);

    /// <summary>POST /panel/api/inbounds/{id}/resetTraffic. Resets traffic counters for one inbound.</summary>
    public static Task<XuiV3ApiResponse<JToken>> ResetInboundTrafficAsync(ServerInfo serverInfo, IConfiguration configuration, int id, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/inbounds/{id}/resetTraffic", null, true, cancellationToken);

    /// <summary>POST /panel/api/inbounds/resetAllTraffics. Resets traffic counters for every inbound.</summary>
    public static Task<XuiV3ApiResponse<JToken>> ResetAllInboundTrafficsAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/inbounds/resetAllTraffics", null, true, cancellationToken);

    /// <summary>POST /panel/api/inbounds/{id}/delAllClients. Removes all clients from one inbound but keeps the inbound.</summary>
    public static Task<XuiV3ApiResponse<JToken>> DeleteAllInboundClientsAsync(ServerInfo serverInfo, IConfiguration configuration, int id, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/inbounds/{id}/delAllClients", null, true, cancellationToken);

    /// <summary>GET /panel/api/inbounds/{id}/fallbacks. Lists fallback rules for a master inbound.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetInboundFallbacksAsync(ServerInfo serverInfo, IConfiguration configuration, int id, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, $"/panel/api/inbounds/{id}/fallbacks", null, true, cancellationToken);

    /// <summary>POST /panel/api/inbounds/{id}/fallbacks. Replaces all fallback rules for a master inbound.</summary>
    public static Task<XuiV3ApiResponse<JToken>> ReplaceInboundFallbacksAsync(ServerInfo serverInfo, IConfiguration configuration, int id, object fallbacks, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/inbounds/{id}/fallbacks", fallbacks, true, cancellationToken);

    /// <summary>GET /panel/api/clients/list. Lists every client with inbound IDs and traffic data.</summary>
    /// <param name="serverInfo">Panel descriptor supplying base URL, root path, and bearer token.</param>
    /// <param name="configuration">Runtime timeout, retry, and foreground-budget configuration.</param>
    /// <param name="cancellationToken">Token that cancels the read; cancelled reads never retry.</param>
    /// <param name="executionPolicy">
    /// Execution boundary for this call. Pass <see cref="XuiV3RequestExecutionPolicy.ForegroundRead"/> for any
    /// user-facing interactive read (account lists, search, detail reloads, renewal target discovery) so the whole
    /// logical request is bounded by one overall wall-clock budget. The default keeps the provider-oriented timeout
    /// and transient retry budget for background/recovery readers.
    /// </param>
    /// <returns>The panel response envelope as a client list; callers must check <c>Success</c>.</returns>
    /// <remarks>
    /// <see cref="XuiV3ForegroundReadTimeoutException"/> is thrown when a foreground read exceeds its overall budget;
    /// no further retry is started and the handler must release the Telegram lane.
    /// </remarks>
    public static Task<XuiV3ApiResponse<List<XuiV3Client>>> GetClientsAsync(
        ServerInfo serverInfo,
        IConfiguration configuration,
        CancellationToken cancellationToken = default,
        XuiV3RequestExecutionPolicy executionPolicy = XuiV3RequestExecutionPolicy.BackgroundRead)
        => SendAsync<List<XuiV3Client>>(serverInfo, configuration, HttpMethod.Get, "/panel/api/clients/list", null, true, cancellationToken, executionPolicy: executionPolicy);

    /// <summary>GET /panel/api/clients/list/paged. Server-side filtering, sorting and paging for clients.</summary>
    /// <param name="serverInfo">Panel descriptor supplying base URL, root path, and bearer token.</param>
    /// <param name="configuration">Runtime timeout, retry, and foreground-budget configuration.</param>
    /// <param name="query">Paging, search, filter, protocol, sort, and order options.</param>
    /// <param name="cancellationToken">Token that cancels the read; cancelled reads never retry.</param>
    /// <param name="executionPolicy">
    /// Execution boundary; pass <see cref="XuiV3RequestExecutionPolicy.ForegroundRead"/> for interactive reads so the
    /// whole logical request is bounded by one overall wall-clock budget.
    /// </param>
    /// <returns>The paged panel response envelope; callers must check <c>Success</c>.</returns>
    public static Task<XuiV3ApiResponse<JToken>> GetClientsPagedAsync(
        ServerInfo serverInfo,
        IConfiguration configuration,
        XuiV3ClientPageQuery query,
        CancellationToken cancellationToken = default,
        XuiV3RequestExecutionPolicy executionPolicy = XuiV3RequestExecutionPolicy.BackgroundRead)
    {
        var queryValues = new Dictionary<string, string>
        {
            ["page"] = query?.Page.ToString() ?? "1",
            ["pageSize"] = query?.PageSize.ToString() ?? "25",
            ["search"] = query?.Search ?? "",
            ["filter"] = query?.Filter ?? "",
            ["protocol"] = query?.Protocol ?? "",
            ["sort"] = query?.Sort ?? "",
            ["order"] = query?.Order ?? ""
        };

        return SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, "/panel/api/clients/list/paged", null, true, cancellationToken, queryValues, executionPolicy: executionPolicy);
    }

    /// <summary>
    /// Fetches one current XUI client detail row by its exact panel email.
    /// </summary>
    /// <param name="serverInfo">
    /// Authenticated XUI v3 panel descriptor. Its URL and token must remain in trusted server-side memory.
    /// </param>
    /// <param name="configuration">Runtime timeout, authentication, and read-only retry configuration.</param>
    /// <param name="email">
    /// Exact client email obtained from an already authorized or complete-list panel row. It is escaped as one URL
    /// segment and must not be accepted directly from an unverified callback or written to operational logs.
    /// </param>
    /// <param name="cancellationToken">Token that cancels the authenticated detail request and permitted retry delay.</param>
    /// <param name="suppressIdentifierBearingRetryLogs">
    /// <c>true</c> to issue one GET attempt even when transient read retries are configured.
    /// <c>false</c> to retain the existing bounded read-only retries for established callers.
    /// </param>
    /// <returns>
    /// The panel response envelope containing the current client, or an unsuccessful envelope that callers must
    /// classify. The returned UUID, SubId, comment, and extension fields are sensitive and must not be logged.
    /// </returns>
    /// <remarks>
    /// Calls <c>GET /panel/api/clients/get/{email}</c> and never mutates panel state. Reminder enrichment passes
    /// <paramref name="suppressIdentifierBearingRetryLogs"/> as <c>true</c>; all existing callers keep their prior
    /// retry behavior through the default value.
    /// </remarks>
    /// <example>
    /// <code>
    /// var response = await ApiServicev3.GetClientAsync(
    ///     serverInfo,
    ///     configuration,
    ///     authorizedClient.Email,
    ///     cancellationToken,
    ///     suppressIdentifierBearingRetryLogs: true);
    /// </code>
    /// </example>
    /// <exception cref="XuiV3ApiException">Thrown when the panel returns an unsuccessful HTTP status.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is cancelled.</exception>
    public static async Task<XuiV3ApiResponse<XuiV3Client>> GetClientAsync(
        ServerInfo serverInfo,
        IConfiguration configuration,
        string email,
        CancellationToken cancellationToken = default,
        bool suppressIdentifierBearingRetryLogs = false)
    {
        var response = await SendAsync<JToken>(
            serverInfo,
            configuration,
            HttpMethod.Get,
            $"/panel/api/clients/get/{EscapePath(email)}",
            null,
            true,
            cancellationToken,
            retryMode: suppressIdentifierBearingRetryLogs
                ? XuiV3RequestRetryMode.NoAutomaticRetry
                : XuiV3RequestRetryMode.ReadOnly);

        using var parsing = TelegramUpdateLatencyScope.Current?.Measure(TelegramUpdateStage.XuiResponseParsing) ?? default;
        return XuiWire.NormalizeClientDetailResponse(response);
    }


    /// <summary>
    /// POST /panel/api/clients/add. Creates a client and attaches it to one or more inbounds.
    /// </summary>
    /// <param name="serverInfo">Target XUI v3 panel descriptor containing endpoint and authentication metadata.</param>
    /// <param name="configuration">Runtime timeout and retry configuration.</param>
    /// <param name="request">Client payload plus the inbound ids the client must be attached to.</param>
    /// <param name="cancellationToken">Token that cancels the panel request.</param>
    /// <returns>The panel add-client response envelope. A failed response must not be replayed by the caller.</returns>
    /// <remarks>
    /// This endpoint is a non-idempotent mutation: a timeout can hide a committed server-side creation, so the request
    /// is sent exactly once (<see cref="XuiV3RequestRetryMode.NoAutomaticRetry"/>). Ambiguous failures must be resolved
    /// by reading the panel back by email through the creation recovery path instead of re-sending the mutation, which
    /// would otherwise risk duplicate clients for one purchase.
    /// </remarks>
    public static Task<XuiV3ApiResponse<JToken>> AddClientAsync(ServerInfo serverInfo, IConfiguration configuration, XuiV3ClientCreateRequest request, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(
            serverInfo,
            configuration,
            HttpMethod.Post,
            "/panel/api/clients/add",
            request,
            true,
            cancellationToken,
            retryMode: XuiV3RequestRetryMode.NoAutomaticRetry);

    /// <summary>
    /// POST /panel/api/clients/bulkCreate. Creates many clients in one request.
    /// </summary>
    /// <param name="serverInfo">Target XUI v3 panel descriptor containing endpoint and authentication metadata.</param>
    /// <param name="configuration">Runtime timeout and retry configuration.</param>
    /// <param name="requests">Client payloads that must each be created and attached to their inbound ids.</param>
    /// <param name="cancellationToken">Token that cancels the panel request.</param>
    /// <returns>The panel bulk-create response envelope. A failed response must not be replayed by the caller.</returns>
    /// <remarks>
    /// Bulk creation is a non-idempotent mutation with no provider idempotency key. It is sent exactly once
    /// (<see cref="XuiV3RequestRetryMode.NoAutomaticRetry"/>) so a timeout cannot hide a partially committed batch and
    /// be replayed into duplicate clients.
    /// </remarks>
    public static Task<XuiV3ApiResponse<JToken>> BulkCreateClientsAsync(ServerInfo serverInfo, IConfiguration configuration, IEnumerable<XuiV3ClientCreateRequest> requests, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(
            serverInfo,
            configuration,
            HttpMethod.Post,
            "/panel/api/clients/bulkCreate",
            requests?.ToList() ?? new List<XuiV3ClientCreateRequest>(),
            true,
            cancellationToken,
            retryMode: XuiV3RequestRetryMode.NoAutomaticRetry);

    /// <summary>
    /// Replaces an XUI v3 client row by email while normalizing legacy extension fields that newer panel versions
    /// validate more strictly.
    /// </summary>
    /// <param name="serverInfo">
    /// The configured XUI panel endpoint and authentication settings that own the client. The value must identify a
    /// reachable v3 panel and must not be written to user-facing messages or logs with its secrets.
    /// </param>
    /// <param name="configuration">
    /// Application configuration used to resolve the request timeout, retry policy, and v3 API token. It must be the
    /// active runtime configuration and is never serialized into the panel request.
    /// </param>
    /// <param name="email">
    /// The existing XUI client email used by the v3 API as the update path identifier. This is an account identifier,
    /// not a Telegram username; it must be non-empty and is URL-escaped before the external request.
    /// </param>
    /// <param name="client">
    /// The complete replacement payload assembled from the current panel client. Ownership, UUID, password, subId,
    /// traffic, expiry, and panel-specific fields must already be preserved by the caller. The payload is copied before
    /// transport so normalizing <c>allowedIPs</c> does not mutate the caller's tracked client object.
    /// </param>
    /// <param name="cancellationToken">
    /// A token that cancels the XUI HTTP request when the Telegram update or background operation is stopped.
    /// </param>
    /// <param name="retryMode">
    /// Legacy caller hint. The adapter sends once for every value because a timeout can hide a committed update.
    /// </param>
    /// <returns>
    /// The panel response after the update attempt. A failed response means the panel rejected or could not process the
    /// update; callers must not assume a renewal, link change, or account-state update was persisted.
    /// </returns>
    /// <remarks>
    /// 3x-ui 3.4.x requires <c>client.allowedIPs</c> to be a JSON string array. Older panel responses can expose the
    /// same extension field as a string inside <see cref="XuiV3ClientPayload.Extra"/>. Renewals previously copied that
    /// raw value back to the panel, causing Go to reject it with an unmarshalling error. This shared boundary converts
    /// only that legacy field to an array, so every update path receives the fix without dropping unrelated panel data.
    /// </remarks>
    /// <example>
    /// <code>
    /// var response = await ApiServicev3.UpdateClientAsync(
    ///     serverInfo,
    ///     configuration,
    ///     client.Email,
    ///     renewal.Payload,
    ///     cancellationToken);
    /// </code>
    /// </example>
    public static Task<XuiV3ApiResponse<JToken>> UpdateClientAsync(
        ServerInfo serverInfo,
        IConfiguration configuration,
        string email,
        XuiV3ClientPayload client,
        CancellationToken cancellationToken = default,
        XuiV3RequestRetryMode retryMode = XuiV3RequestRetryMode.IdempotentMutation)
        => SendAsync<JToken>(
            serverInfo,
            configuration,
            HttpMethod.Post,
            $"/panel/api/clients/update/{EscapePath(email)}",
            XuiWire.PrepareClientUpdatePayload(client),
            true,
            cancellationToken,
            retryMode: retryMode);


    /// <summary>Fetches a client, changes its enable flag, then updates it through the v3 API.</summary>
    public static Task<XuiV3ApiResponse<JToken>> SetClientEnabledAsync(
        ServerInfo serverInfo,
        IConfiguration configuration,
        string email,
        bool enable,
        CancellationToken cancellationToken = default)
        => SetClientEnabledAsync(serverInfo, configuration, email, enable, null, cancellationToken);

    /// <summary>Fetches a client and its list evidence for existing system-managed activation workflows.</summary>
    /// <param name="serverInfo">Panel selected by the calling workflow, including private credentials.</param>
    /// <param name="configuration">Required host configuration for XUI requests.</param>
    /// <param name="email">Required existing panel account name.</param>
    /// <param name="enable">Desired enabled state, never a toggle.</param>
    /// <param name="expectedOwnerTelegramUserId">Optional fallback Telegram owner id, not authorization.</param>
    /// <param name="cancellationToken">Cancellation of panel reads and update.</param>
    /// <returns>Panel result or failed response if detail could not be loaded.</returns>
    /// <remarks>Customer actions instead pass a verified snapshot to avoid selecting a second target by name.</remarks>
    /// <example><code>var result = await SetClientEnabledAsync(panel, config, email, true, ownerId, token);</code></example>
    public static async Task<XuiV3ApiResponse<JToken>> SetClientEnabledAsync(
        ServerInfo serverInfo,
        IConfiguration configuration,
        string email,
        bool enable,
        long? expectedOwnerTelegramUserId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return new XuiV3ApiResponse<JToken>
            {
                Success = false,
                Msg = "Client email is required."
            };
        }

        email = email.Trim();
        var clientResponse = await GetClientAsync(serverInfo, configuration, email, cancellationToken);
        if (!clientResponse.Success || clientResponse.Obj == null)
        {
            return new XuiV3ApiResponse<JToken>
            {
                Success = false,
                Msg = clientResponse.Msg ?? "Client was not found."
            };
        }

        var client = clientResponse.Obj;
        XuiV3Client listClient = null;
        var clientsResponse = await GetClientsAsync(serverInfo, configuration, cancellationToken);
        if (clientsResponse.Success && clientsResponse.Obj != null)
        {
            listClient = clientsResponse.Obj.FirstOrDefault(item =>
                EmailEquals(item.Email, email) ||
                (client.Id > 0 && item.Id == client.Id));
        }

        return await SetVerifiedClientEnabledAsync(serverInfo, configuration, client, enable, expectedOwnerTelegramUserId,
            cancellationToken, listClient, email);
    }

    /// <summary>Changes the enabled flag using a single resolved identity, without another email or numeric-id lookup.</summary>
    /// <param name="serverInfo">Same trusted panel used to read the selected client; never log its token.</param>
    /// <param name="configuration">Host XUI transport configuration.</param>
    /// <param name="client">Required current client, already authorized by the calling workflow.</param>
    /// <param name="enable">Desired enabled flag for this account.</param>
    /// <param name="expectedOwnerTelegramUserId">Optional numeric Telegram owner fallback, not a payment actor.</param>
    /// <param name="cancellationToken">Cancels the one panel write, never requests a replay.</param>
    /// <param name="listClient">Optional supplemental list fields for existing system callers only.</param>
    /// <param name="retryMode">Normal toggle policy by default; renewal passes NoAutomaticRetry to prevent an email-bound replay.</param>
    /// <param name="email">Optional original system lookup name; management uses the verified client's name.</param>
    /// <returns>Panel update outcome. Does not touch wallets, orders or local account state.</returns>
    /// <remarks>Do not pass untrusted callback data or substitute another identity after verification.</remarks>
    /// <example><code>var result = await SetVerifiedClientEnabledAsync(panel, config, verified, false, ownerId, token);</code></example>
    internal static Task<XuiV3ApiResponse<JToken>> SetVerifiedClientEnabledAsync(
        ServerInfo serverInfo, IConfiguration configuration, XuiV3Client client, bool enable,
        long? expectedOwnerTelegramUserId, CancellationToken cancellationToken,
        XuiV3Client listClient = null, string email = null,
        XuiV3RequestRetryMode retryMode = XuiV3RequestRetryMode.IdempotentMutation)
    {
        email ??= client.Email;
        var source = listClient ?? client;
        var resolvedEmail = FirstNonWhiteSpace(client.Email, source.Email, email).Trim();
        var resolvedSubId = FirstNonWhiteSpace(client.SubId, source.SubId, resolvedEmail).Trim();
        var resolvedTgId = ResolveClientTelegramUserId(client, listClient, expectedOwnerTelegramUserId);

        var updatePayload = new XuiV3ClientPayload
        {
            Email = resolvedEmail,
            TotalGB = source.TotalGB,
            ExpiryTime = source.ExpiryTime,
            TgId = resolvedTgId,
            LimitIp = source.LimitIp,
            Enable = enable,
            SubId = resolvedSubId,
            Flow = FirstNonWhiteSpace(client.Flow, source.Flow),
            Comment = FirstNonWhiteSpace(client.Comment, source.Comment),
            Group = FirstNonWhiteSpace(client.Group, source.Group),
            Reverse = client.Reverse ?? source.Reverse,
            Uuid = FirstNonWhiteSpace(client.Uuid, source.Uuid),
            Password = FirstNonWhiteSpace(client.Password, source.Password),
            Extra = client.Extra ?? source.Extra
        };

        return UpdateClientAsync(serverInfo, configuration, email, updatePayload, cancellationToken, retryMode);
    }

    private static long ResolveClientTelegramUserId(
        XuiV3Client primaryClient,
        XuiV3Client listClient,
        long? expectedOwnerTelegramUserId)
    {
        if (primaryClient?.TgId > 0)
            return primaryClient.TgId;

        if (listClient?.TgId > 0)
            return listClient.TgId;

        var metadata = TryReadClientMetadata(primaryClient?.Comment) ??
                       TryReadClientMetadata(listClient?.Comment);
        if (metadata?.TelegramUserId > 0)
            return metadata.TelegramUserId;

        return expectedOwnerTelegramUserId.GetValueOrDefault();
    }

    private static XuiV3ClientMetadata TryReadClientMetadata(string comment)
    {
        if (string.IsNullOrWhiteSpace(comment))
            return null;

        try
        {
            return JsonConvert.DeserializeObject<XuiV3ClientMetadata>(comment);
        }
        catch
        {
            return null;
        }
    }

    private static string FirstNonWhiteSpace(params string[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }

        return null;
    }

    private static bool EmailEquals(string left, string right)
    {
        return string.Equals(
            (left ?? string.Empty).Trim(),
            (right ?? string.Empty).Trim(),
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Checks the created identity immediately before one compensating delete for a definitively unfunded sale.</summary>
    /// <param name="server">Original XUI panel already matched to the stopped order.</param>
    /// <param name="configuration">Current transport settings; never log credentials or root paths.</param>
    /// <param name="buyerId">Positive global Telegram owner ID of the owned purchase; not the operator or a store.</param>
    /// <param name="item">Proven created account with private subscription identity. Must not be logged.</param>
    /// <param name="token">Cancels requests but never authorizes replay of an uncertain delete.</param>
    /// <returns>True only when full identity matched and the panel acknowledged deletion; false requires review.</returns>
    /// <remarks>Only call after recording a pre-debit refusal. This API deletes by email, so the live read guards
    /// against prior replacement but cannot make two HTTP operations atomic. Never retry on an ambiguous response.</remarks>
    /// <exception cref="XuiV3ApiException">The panel could not verify or complete the operation.</exception>
    /// <example><code>var removed = await TryDeleteUnfundedPurchaseAsync(server, settings, order.BuyerId, item, token);</code></example>
    internal static async Task<bool> TryDeleteUnfundedPurchaseAsync(ServerInfo server, IConfiguration configuration,
        long buyerId, XuiV3AccountCreationResult item, CancellationToken token)
    {
        if (buyerId <= 0 || string.IsNullOrWhiteSpace(item.Email) || string.IsNullOrWhiteSpace(item.SubId) ||
            !Guid.TryParseExact(item.Uuid, "D", out var expected) || expected == Guid.Empty)
            return false;
        var live = await GetClientAsync(server, configuration, item.Email, token, suppressIdentifierBearingRetryLogs: true);
        if (!live.Success || live.Obj == null || live.Obj.Email != item.Email || live.Obj.TgId != buyerId ||
            live.Obj.SubId != item.SubId || !Guid.TryParseExact(live.Obj.Uuid, "D", out var observed) || observed != expected)
            return false;

        return (await DeleteClientAsync(server, configuration, item.Email, token)).Success;
    }

    /// <summary>POST /panel/api/clients/del/{email}. Deletes one client from every attached inbound.</summary>
    /// <param name="serverInfo">Authorized XUI server for this operation.</param>
    /// <param name="configuration">Trusted host transport settings.</param>
    /// <param name="email">Exact nonempty panel client email verified by the caller; never log it.</param>
    /// <param name="cancellationToken">Cancellation does not prove the panel did not apply a delete.</param>
    /// <returns>Private mutation envelope. A failure or exception must not trigger an automatic repeat.</returns>
    /// <remarks>Callers own live identity and permission checks. Unfunded sales use the guarded compensation path.</remarks>
    /// <example><code>var outcome = await DeleteClientAsync(panel, settings, verified.Email, token);</code></example>
    public static Task<XuiV3ApiResponse<JToken>> DeleteClientAsync(ServerInfo serverInfo, IConfiguration configuration, string email, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/clients/del/{EscapePath(email)}", null, true, cancellationToken);

    /// <summary>
    /// Deletes a detached XUI client record while preserving traffic rows that may still be needed by a renamed client.
    /// </summary>
    /// <param name="serverInfo">Configured XUI v3 panel that owns the client record.</param>
    /// <param name="configuration">Runtime authentication, timeout, and retry configuration.</param>
    /// <param name="email">
    /// Exact old XUI email of the detached orphan. The caller must first prove that this email belongs to a different
    /// numeric client record and has no attached inbound.
    /// </param>
    /// <param name="cancellationToken">Token that cancels the external HTTP request.</param>
    /// <param name="retryMode">
    /// Replay policy for the delete. Durable link-change recovery passes <c>NoAutomaticRetry</c> and verifies absence
    /// with a read-back after any ambiguous transport result.
    /// </param>
    /// <returns>The panel response for the deletion attempt; callers must still verify that the old email is absent.</returns>
    /// <remarks>
    /// The <c>keepTraffic=1</c> query is essential during identity replacement. It removes only the stale client record
    /// and leaves historical counters intact until the renamed client has been fully verified.
    /// </remarks>
    /// <example>
    /// <code>
    /// var response = await ApiServicev3.DeleteClientPreservingTrafficAsync(
    ///     serverInfo,
    ///     configuration,
    ///     oldEmail,
    ///     cancellationToken,
    ///     XuiV3RequestRetryMode.NoAutomaticRetry);
    /// </code>
    /// </example>
    public static Task<XuiV3ApiResponse<JToken>> DeleteClientPreservingTrafficAsync(
        ServerInfo serverInfo,
        IConfiguration configuration,
        string email,
        CancellationToken cancellationToken = default,
        XuiV3RequestRetryMode retryMode = XuiV3RequestRetryMode.NoAutomaticRetry)
        => SendAsync<JToken>(
            serverInfo,
            configuration,
            HttpMethod.Post,
            $"/panel/api/clients/del/{EscapePath(email)}",
            null,
            true,
            cancellationToken,
            query: new Dictionary<string, string> { ["keepTraffic"] = "1" },
            retryMode: retryMode);

    /// <summary>POST /panel/api/clients/bulkDel. Deletes many clients by email.</summary>
    public static Task<XuiV3ApiResponse<JToken>> BulkDeleteClientsAsync(ServerInfo serverInfo, IConfiguration configuration, IEnumerable<string> emails, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/clients/bulkDel", new { emails = emails?.ToList() ?? new List<string>() }, true, cancellationToken);

    /// <summary>Attaches an existing XUI client to selected inbound ids.</summary>
    /// <param name="serverInfo">Panel that owns the client.</param>
    /// <param name="configuration">Runtime timeout, authentication, and retry configuration.</param>
    /// <param name="email">Current XUI client email used as the endpoint identifier.</param>
    /// <param name="inboundIds">Positive panel inbound ids to attach; an empty sequence performs no useful change.</param>
    /// <param name="cancellationToken">Token that cancels the external request.</param>
    /// <param name="retryMode">Replay policy; durable link-change recovery passes <c>NoAutomaticRetry</c>.</param>
    /// <returns>The panel response; callers must read back membership after an ambiguous response.</returns>
    public static Task<XuiV3ApiResponse<JToken>> AttachClientAsync(ServerInfo serverInfo, IConfiguration configuration, string email, IEnumerable<int> inboundIds, CancellationToken cancellationToken = default, XuiV3RequestRetryMode retryMode = XuiV3RequestRetryMode.IdempotentMutation)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/clients/{EscapePath(email)}/attach", new { inboundIds = inboundIds?.ToList() ?? new List<int>() }, true, cancellationToken, retryMode: retryMode);

    /// <summary>Detaches an XUI client from selected inbounds without deleting the client.</summary>
    /// <param name="serverInfo">Panel that owns the client.</param>
    /// <param name="configuration">Runtime timeout, authentication, and retry configuration.</param>
    /// <param name="email">Current XUI client email used as the endpoint identifier.</param>
    /// <param name="inboundIds">Positive panel inbound ids to detach.</param>
    /// <param name="cancellationToken">Token that cancels the external request.</param>
    /// <param name="retryMode">Replay policy; durable link-change recovery passes <c>NoAutomaticRetry</c>.</param>
    /// <returns>The panel response; callers must read back membership after an ambiguous response.</returns>
    public static Task<XuiV3ApiResponse<JToken>> DetachClientAsync(ServerInfo serverInfo, IConfiguration configuration, string email, IEnumerable<int> inboundIds, CancellationToken cancellationToken = default, XuiV3RequestRetryMode retryMode = XuiV3RequestRetryMode.IdempotentMutation)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/clients/{EscapePath(email)}/detach", new { inboundIds = inboundIds?.ToList() ?? new List<int>() }, true, cancellationToken, retryMode: retryMode);

    /// <summary>POST /panel/api/clients/bulkAttach. Attaches many existing clients to many inbounds.</summary>
    public static Task<XuiV3ApiResponse<JToken>> BulkAttachClientsAsync(ServerInfo serverInfo, IConfiguration configuration, object request, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/clients/bulkAttach", request, true, cancellationToken);

    /// <summary>POST /panel/api/clients/bulkDetach. Detaches many clients from many inbounds.</summary>
    public static Task<XuiV3ApiResponse<JToken>> BulkDetachClientsAsync(ServerInfo serverInfo, IConfiguration configuration, object request, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/clients/bulkDetach", request, true, cancellationToken);

    /// <summary>POST /panel/api/clients/bulkAdjust. Shifts expiry and/or quota for many clients.</summary>
    public static Task<XuiV3ApiResponse<JToken>> BulkAdjustClientsAsync(ServerInfo serverInfo, IConfiguration configuration, object request, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/clients/bulkAdjust", request, true, cancellationToken);

    /// <summary>
    /// POST /panel/api/clients/resetTraffic/{email}. Authoritatively resets every usage source for one client.
    /// </summary>
    /// <param name="serverInfo">Panel that owns the client record, its inbounds, and its traffic rows.</param>
    /// <param name="configuration">Runtime timeout, authentication, and retry configuration.</param>
    /// <param name="email">
    /// Stable XUI client email. The panel resolves the owning <c>ClientRecord</c> by this value and fails when no record
    /// exists, so a detached email cannot be reset.
    /// </param>
    /// <param name="cancellationToken">Token that cancels the external request.</param>
    /// <param name="retryMode">Explicit mutation retry contract; reviewed provisional recovery passes NoAutomaticRetry because a timeout may hide a committed reset.</param>
    /// <returns>
    /// The panel response. A success means the panel already disabled-and-re-enabled bookkeeping; callers must still
    /// read the client back before treating any derived state as settled.
    /// </returns>
    /// <remarks>
    /// Proved against upstream 3x-ui v3.7.0 and v3.4.2 source. <c>ClientService.ResetTrafficByEmail</c>:
    /// <list type="number">
    /// <item>loads the client record and resolves every inbound the client is attached to;</item>
    /// <item><b>auto-enables a disabled client</b> by writing <c>enable = true</c> through the normal update path, logging
    /// and continuing when that write fails;</item>
    /// <item>then calls <c>InboundService.ResetClientTraffic</c> per inbound (or <c>ResetClientTrafficByEmail</c> when the
    /// client has no inbound), which zeroes <c>client_traffics.up/down</c>, forces <c>enable = true</c>, deletes every
    /// master-pushed <c>client_global_traffics</c> row, deletes every <c>node_client_traffics</c> row, bumps the inbound's
    /// <c>last_traffic_reset_time</c>, and marks remote nodes dirty.</item>
    /// </list>
    ///
    /// Two consequences are contractual and must never be assumed away:
    /// <list type="bullet">
    /// <item><b>The client is left enabled.</b> A caller that needs a disabled client must disable it again afterwards and
    /// prove that state by read-back; it must not assume the reset preserved a disabled flag.</item>
    /// <item><b>This is the only operation that clears all usage sources.</b> <see cref="UpdateClientTrafficAsync"/> cannot
    /// substitute for it on a panel that receives master-pushed global traffic or hosts remote nodes, because those rows
    /// survive a counter write and are re-overlaid onto reads.</item>
    /// </list>
    /// Usage can change after the reset. A lost response requires reconciliation by reading counters,
    /// never a second automatic reset that might erase new traffic.
    /// </remarks>
    /// <example>
    /// <code>
    /// var reset = await ApiServicev3.ResetClientTrafficAsync(serverInfo, configuration, email, cancellationToken);
    /// if (!reset.Success)
    ///     return; // leave ambiguous state for reconciliation
    ///
    /// var traffic = await ApiServicev3.GetClientTrafficAsync(serverInfo, configuration, email, cancellationToken);
    /// // Up == 0 and Down == 0 prove counters were cleared; the client is enabled by contract.
    /// </code>
    /// </example>
    public static Task<XuiV3ApiResponse<JToken>> ResetClientTrafficAsync(ServerInfo serverInfo, IConfiguration configuration, string email, CancellationToken cancellationToken = default,
        XuiV3RequestRetryMode retryMode = XuiV3RequestRetryMode.IdempotentMutation)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/clients/resetTraffic/{EscapePath(email)}", null, true, cancellationToken, retryMode: retryMode);

    /// <summary>POST /panel/api/clients/bulkResetTraffic. Resets traffic for many clients.</summary>
    public static Task<XuiV3ApiResponse<JToken>> BulkResetClientTrafficAsync(ServerInfo serverInfo, IConfiguration configuration, IEnumerable<string> emails, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/clients/bulkResetTraffic", new { emails = emails?.ToList() ?? new List<string>() }, true, cancellationToken);

    /// <summary>POST /panel/api/clients/resetAllTraffics. Resets all client traffic counters globally.</summary>
    public static Task<XuiV3ApiResponse<JToken>> ResetAllClientTrafficsAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/clients/resetAllTraffics", null, true, cancellationToken);

    /// <summary>Writes absolute upload and download counters for one XUI client.</summary>
    /// <param name="serverInfo">Panel that owns the client and traffic row.</param>
    /// <param name="configuration">Runtime timeout, authentication, and retry configuration.</param>
    /// <param name="email">
    /// Current XUI client email used by the traffic endpoint. The email is the client's stable identity in the panel and
    /// is the key of the single shared <c>client_traffics</c> row, not a per-inbound row.
    /// </param>
    /// <param name="up">Absolute uploaded bytes to store; must be non-negative. This is a value, not a delta.</param>
    /// <param name="down">Absolute downloaded bytes to store; must be non-negative. This is a value, not a delta.</param>
    /// <param name="cancellationToken">Token that cancels the external request.</param>
    /// <param name="retryMode">Replay policy; link-change repair disables blind retries and verifies by read-back.</param>
    /// <returns>The panel response; a timeout is ambiguous and must not be interpreted as counters being reset.</returns>
    /// <remarks>
    /// Proved against upstream 3x-ui v3.7.0/v3.4.2 source. The handler
    /// (<c>ClientController.updateTrafficByEmail</c>) binds a JSON body of
    /// <c>{ "upload": &lt;int64&gt;, "download": &lt;int64&gt; }</c> and forwards it to
    /// <c>InboundService.UpdateClientTrafficByEmail</c>, which performs a single
    /// <c>UPDATE client_traffics SET up = ?, down = ? WHERE email = ?</c>.
    ///
    /// Because the panel binds only those two field names, a request that spelled them <c>up</c>/<c>down</c> would be
    /// accepted with HTTP 200 while both counters were written as zero. The wire body is therefore declared with
    /// explicit JSON property names so a future rename cannot silently reintroduce that silent data loss.
    ///
    /// This endpoint is deliberately narrow. It does NOT change the client's enable flag, does NOT delete
    /// master-pushed <c>client_global_traffics</c> rows, does NOT delete <c>node_client_traffics</c> rows, and does not
    /// touch the Xray runtime or any inbound settings. A read after writing zero can therefore still report the
    /// master-pushed overlay, because read paths raise <c>up</c>/<c>down</c> to the maximum of fresh global rows. Use
    /// <see cref="ResetClientTrafficAsync"/> when an authoritative reset of every usage source is required.
    /// </remarks>
    public static Task<XuiV3ApiResponse<JToken>> UpdateClientTrafficAsync(ServerInfo serverInfo, IConfiguration configuration, string email, long up, long down, CancellationToken cancellationToken = default, XuiV3RequestRetryMode retryMode = XuiV3RequestRetryMode.IdempotentMutation)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/clients/updateTraffic/{EscapePath(email)}", new XuiV3TrafficUpdateRequest { Upload = up, Download = down }, true, cancellationToken, retryMode: retryMode);

    /// <summary>POST /panel/api/clients/delDepleted. Deletes clients whose traffic quota is exhausted.</summary>
    public static Task<XuiV3ApiResponse<JToken>> DeleteDepletedClientsAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/clients/delDepleted", null, true, cancellationToken);

    /// <summary>POST /panel/api/clients/clearIps/{email}. Clears the recorded IP list for one client.</summary>
    public static Task<XuiV3ApiResponse<JToken>> ClearClientIpsAsync(ServerInfo serverInfo, IConfiguration configuration, string email, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/clients/clearIps/{EscapePath(email)}", null, true, cancellationToken);

    /// <summary>POST /panel/api/clients/ips/{email}. Lists source IPs for one client.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetClientIpsAsync(ServerInfo serverInfo, IConfiguration configuration, string email, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/clients/ips/{EscapePath(email)}", null, true, cancellationToken);

    /// <summary>POST /panel/api/clients/onlines. Lists currently online client emails.</summary>
    public static Task<XuiV3ApiResponse<List<string>>> GetOnlineClientsAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<List<string>>(serverInfo, configuration, HttpMethod.Post, "/panel/api/clients/onlines", null, true, cancellationToken);

    /// <summary>POST /panel/api/clients/onlinesByNode. Lists online emails grouped by reporting node.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetOnlineClientsByNodeAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/clients/onlinesByNode", null, true, cancellationToken);

    /// <summary>POST /panel/api/clients/lastOnline. Returns email to last-seen unix timestamp map.</summary>
    public static Task<XuiV3ApiResponse<Dictionary<string, long>>> GetLastOnlineClientsAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<Dictionary<string, long>>(serverInfo, configuration, HttpMethod.Post, "/panel/api/clients/lastOnline", null, true, cancellationToken);

    /// <summary>POST /panel/api/clients/activeInbounds. Returns inbound tags that carried traffic recently.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetActiveInboundsAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/clients/activeInbounds", null, true, cancellationToken);

    /// <summary>GET /panel/api/clients/traffic/{email}. Gets traffic counters for one client.</summary>
    /// <param name="serverInfo">Required authenticated panel connection; never log credentials.</param>
    /// <param name="configuration">Runtime configuration for the panel request and timeouts.</param>
    /// <param name="email">Exact private client identifier used only to address the GET.</param>
    /// <param name="cancellationToken">Caller cancellation for this read-only request.</param>
    /// <param name="suppressIdentifierBearingRetryLogs">True for sensitive review paths: use one attempt without URL-bearing retry diagnostics.</param>
    /// <returns>The panel envelope with counters in bytes, which must be identity-checked by the caller before use.</returns>
    public static Task<XuiV3ApiResponse<XuiV3ClientTraffic>> GetClientTrafficAsync(ServerInfo serverInfo, IConfiguration configuration, string email,
        CancellationToken cancellationToken = default, bool suppressIdentifierBearingRetryLogs = false)
        => SendAsync<XuiV3ClientTraffic>(serverInfo, configuration, HttpMethod.Get, $"/panel/api/clients/traffic/{EscapePath(email)}", null, true,
            cancellationToken, retryMode: suppressIdentifierBearingRetryLogs ? XuiV3RequestRetryMode.NoAutomaticRetry : XuiV3RequestRetryMode.ReadOnly);

    /// <summary>
    /// Gets every protocol configuration URL for one client email across the inbounds attached by the XUI panel.
    /// </summary>
    /// <param name="serverInfo">
    /// Authenticated XUI v3 panel connection settings. The bearer token, private URL, and credentials must never be
    /// written to Telegram or customer-visible logs.
    /// </param>
    /// <param name="configuration">Runtime application configuration used for HTTP timeouts and read-only retries.</param>
    /// <param name="email">
    /// Exact panel client email/name obtained from a previously authorized client record. It is escaped as one URL
    /// path segment and must not be accepted directly from an unverified Telegram callback.
    /// </param>
    /// <param name="cancellationToken">Token that cancels the authenticated panel request and bounded retries.</param>
    /// <param name="suppressIdentifierBearingRetryLogs">
    /// True for a single attempt. False retains bounded read retries. Neither mode logs identifiers.
    /// </param>
    /// <returns>
    /// A normalized response envelope whose object is an ordered list of raw VLESS, VMess, Trojan, Shadowsocks,
    /// Hysteria, or other supported protocol URLs. Both a raw JSON array and the standard panel envelope are accepted.
    /// The list may be null or empty when the client has no enabled inbound configuration. Callers must treat every
    /// returned URL as sensitive customer data.
    /// </returns>
    /// <remarks>
    /// Calls <c>GET /panel/api/clients/links/{email}</c>. This read-only endpoint is suitable as a fallback when a
    /// client's subscription id is unavailable or the subscription-link endpoint cannot produce configurations.
    /// Configuration-delivery callers must pass <c>suppressIdentifierBearingRetryLogs: true</c> and must not log the
    /// request URI, response body, email-to-link mapping, or returned URLs.
    /// </remarks>
    /// <example>
    /// <code>
    /// var response = await ApiServicev3.GetClientLinksAsync(
    ///     serverInfo,
    ///     configuration,
    ///     client.Email,
    ///     cancellationToken,
    ///     suppressIdentifierBearingRetryLogs: true);
    /// </code>
    /// </example>
    /// <exception cref="XuiV3ApiException">Thrown when the panel returns an unsuccessful HTTP status.</exception>
    /// <exception cref="InvalidDataException">Thrown when a successful response has an unsupported JSON shape.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is cancelled.</exception>
    public static Task<XuiV3ApiResponse<List<string>>> GetClientLinksAsync(
        ServerInfo serverInfo,
        IConfiguration configuration,
        string email,
        CancellationToken cancellationToken = default,
        bool suppressIdentifierBearingRetryLogs = false)
        => SendSensitiveStringListAsync(
            serverInfo,
            configuration,
            $"/panel/api/clients/links/{EscapePath(email)}",
            cancellationToken,
            suppressIdentifierBearingRetryLogs);

    /// <summary>
    /// Gets every protocol configuration URL represented by one XUI subscription id without base64 wrapping.
    /// </summary>
    /// <param name="serverInfo">
    /// Authenticated XUI v3 panel connection settings. The bearer token, private URL, and credentials must remain in
    /// trusted server-side memory and diagnostics only.
    /// </param>
    /// <param name="configuration">Runtime application configuration used for HTTP timeouts and read-only retries.</param>
    /// <param name="subId">
    /// Exact private subscription identifier loaded from an ownership-verified XUI client. It is escaped as one path
    /// segment and must never be placed in Telegram callback data or operational log properties.
    /// </param>
    /// <param name="cancellationToken">Token that cancels the authenticated panel request and bounded retries.</param>
    /// <param name="suppressIdentifierBearingRetryLogs">
    /// True for a single attempt. False retains bounded read retries. Neither mode logs identifiers.
    /// </param>
    /// <returns>
    /// A normalized response envelope whose object is an ordered list of protocol URLs matching the subscription.
    /// Both the documented raw JSON array and the standard panel envelope are accepted. The list may be null or empty
    /// when no enabled client/inbound contributes a configuration. Returned values are sensitive and may be exposed
    /// only to the verified account owner.
    /// </returns>
    /// <remarks>
    /// Calls <c>GET /panel/api/clients/subLinks/{subId}</c>. Callers should fall back to
    /// <see cref="GetClientLinksAsync"/> when SubId is missing, the endpoint fails, or the normalized list is empty.
    /// Configuration-delivery callers must pass <c>suppressIdentifierBearingRetryLogs: true</c> and must not log
    /// SubId, the request URI, panel response body, or any returned proxy URL.
    /// </remarks>
    /// <example>
    /// <code>
    /// var response = await ApiServicev3.GetClientSubLinksAsync(
    ///     serverInfo,
    ///     configuration,
    ///     client.SubId,
    ///     cancellationToken,
    ///     suppressIdentifierBearingRetryLogs: true);
    /// </code>
    /// </example>
    /// <exception cref="XuiV3ApiException">Thrown when the panel returns an unsuccessful HTTP status.</exception>
    /// <exception cref="InvalidDataException">Thrown when a successful response has an unsupported JSON shape.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is cancelled.</exception>
    public static Task<XuiV3ApiResponse<List<string>>> GetClientSubLinksAsync(
        ServerInfo serverInfo,
        IConfiguration configuration,
        string subId,
        CancellationToken cancellationToken = default,
        bool suppressIdentifierBearingRetryLogs = false)
        => SendSensitiveStringListAsync(
            serverInfo,
            configuration,
            $"/panel/api/clients/subLinks/{EscapePath(subId)}",
            cancellationToken,
            suppressIdentifierBearingRetryLogs);

    /// <summary>
    /// Sends a sensitive read-only string-list request and normalizes either a raw JSON array or panel envelope.
    /// </summary>
    /// <param name="serverInfo">Authenticated XUI v3 panel settings used only for the outgoing request.</param>
    /// <param name="configuration">Runtime timeout and retry configuration for the authenticated HTTP read.</param>
    /// <param name="relativePath">
    /// Fully escaped panel-relative path containing a private client email or SubId. It must never be logged or shown
    /// to a Telegram user.
    /// </param>
    /// <param name="cancellationToken">Token that cancels the authenticated HTTP read.</param>
    /// <param name="suppressIdentifierBearingRetryLogs">
    /// Whether to restrict this sensitive read to one attempt.
    /// </param>
    /// <returns>
    /// A normalized successful envelope for a raw JSON array, or the panel-provided envelope when the response uses
    /// the standard <c>success/msg/obj</c> shape. The returned URLs remain sensitive customer configuration data.
    /// </returns>
    /// <remarks>
    /// Configuration delivery requests one attempt. All diagnostics exclude paths and payloads.
    /// Existing account-creation callers retain read-only retries for backward compatibility.
    /// </remarks>
    /// <exception cref="InvalidDataException">
    /// Thrown when a successful HTTP response is neither a JSON string array nor a valid XUI response envelope.
    /// No response body or request path is included in the exception message.
    /// </exception>
    /// <exception cref="XuiV3ApiException">Thrown when the panel returns an unsuccessful HTTP status.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is cancelled.</exception>
    /// <example>
    /// <code>
    /// var response = await SendSensitiveStringListAsync(
    ///     serverInfo,
    ///     configuration,
    ///     escapedPrivatePath,
    ///     cancellationToken,
    ///     suppressIdentifierBearingRetryLogs: true);
    /// </code>
    /// </example>
    private static async Task<XuiV3ApiResponse<List<string>>> SendSensitiveStringListAsync(
        ServerInfo serverInfo,
        IConfiguration configuration,
        string relativePath,
        CancellationToken cancellationToken,
        bool suppressIdentifierBearingRetryLogs)
    {
        var raw = await SendPanelAsync(serverInfo, configuration, HttpMethod.Get, relativePath, null, true,
            cancellationToken, ReadTextAsync, retryMode: suppressIdentifierBearingRetryLogs
                ? XuiV3RequestRetryMode.NoAutomaticRetry
                : XuiV3RequestRetryMode.ReadOnly);
        return XuiWire.ParseLinks(raw);
    }


    /// <summary>GET /panel/api/clients/groups. Lists client groups with member counts.</summary>
    public static Task<XuiV3ApiResponse<List<XuiV3ClientGroup>>> GetClientGroupsAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<List<XuiV3ClientGroup>>(serverInfo, configuration, HttpMethod.Get, "/panel/api/clients/groups", null, true, cancellationToken);

    /// <summary>GET /panel/api/clients/groups/{name}/emails. Lists emails in one group.</summary>
    public static Task<XuiV3ApiResponse<List<string>>> GetClientGroupEmailsAsync(ServerInfo serverInfo, IConfiguration configuration, string name, CancellationToken cancellationToken = default)
        => SendAsync<List<string>>(serverInfo, configuration, HttpMethod.Get, $"/panel/api/clients/groups/{EscapePath(name)}/emails", null, true, cancellationToken);

    /// <summary>
    /// POST /panel/api/clients/groups/create. Creates a placeholder group.
    /// </summary>
    /// <remarks>
    /// Group creation is a non-idempotent mutation, so the request is sent exactly once with
    /// <see cref="XuiV3RequestRetryMode.NoAutomaticRetry"/>.
    /// </remarks>
    public static Task<XuiV3ApiResponse<JToken>> CreateClientGroupAsync(ServerInfo serverInfo, IConfiguration configuration, string name, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/clients/groups/create", new { name }, true, cancellationToken, retryMode: XuiV3RequestRetryMode.NoAutomaticRetry);

    /// <summary>POST /panel/api/clients/groups/delete. Deletes a group and clears that label from clients.</summary>
    public static Task<XuiV3ApiResponse<JToken>> DeleteClientGroupAsync(ServerInfo serverInfo, IConfiguration configuration, string name, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/clients/groups/delete", new { name }, true, cancellationToken);

    /// <summary>POST /panel/api/clients/groups/rename. Renames a group.</summary>
    public static Task<XuiV3ApiResponse<JToken>> RenameClientGroupAsync(ServerInfo serverInfo, IConfiguration configuration, string oldName, string newName, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/clients/groups/rename", new { oldName, newName }, true, cancellationToken);

    /// <summary>POST /panel/api/clients/groups/bulkAdd. Adds many clients to one group.</summary>
    public static Task<XuiV3ApiResponse<JToken>> BulkAddClientsToGroupAsync(ServerInfo serverInfo, IConfiguration configuration, string group, IEnumerable<string> emails, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/clients/groups/bulkAdd", new { group, emails = emails?.ToList() ?? new List<string>() }, true, cancellationToken);

    /// <summary>POST /panel/api/clients/groups/bulkRemove. Clears the group label on many clients.</summary>
    public static Task<XuiV3ApiResponse<JToken>> BulkRemoveClientsFromGroupAsync(ServerInfo serverInfo, IConfiguration configuration, IEnumerable<string> emails, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/clients/groups/bulkRemove", new { emails = emails?.ToList() ?? new List<string>() }, true, cancellationToken);

    /// <summary>GET /panel/api/nodes/list. Lists configured remote nodes.</summary>
    public static Task<XuiV3ApiResponse<List<XuiV3Node>>> GetNodesAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<List<XuiV3Node>>(serverInfo, configuration, HttpMethod.Get, "/panel/api/nodes/list", null, true, cancellationToken);

    /// <summary>GET /panel/api/nodes/get/{id}. Gets one node by ID.</summary>
    public static Task<XuiV3ApiResponse<XuiV3Node>> GetNodeAsync(ServerInfo serverInfo, IConfiguration configuration, int id, CancellationToken cancellationToken = default)
        => SendAsync<XuiV3Node>(serverInfo, configuration, HttpMethod.Get, $"/panel/api/nodes/get/{id}", null, true, cancellationToken);

    /// <summary>
    /// POST /panel/api/nodes/add. Registers a remote node with URL and API token.
    /// </summary>
    /// <remarks>
    /// Node registration creates panel state and is non-idempotent, so the request is sent exactly once with
    /// <see cref="XuiV3RequestRetryMode.NoAutomaticRetry"/>.
    /// </remarks>
    public static Task<XuiV3ApiResponse<JToken>> AddNodeAsync(ServerInfo serverInfo, IConfiguration configuration, XuiV3Node node, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/nodes/add", node, true, cancellationToken, retryMode: XuiV3RequestRetryMode.NoAutomaticRetry);

    /// <summary>POST /panel/api/nodes/update/{id}. Replaces a node connection definition.</summary>
    public static Task<XuiV3ApiResponse<JToken>> UpdateNodeAsync(ServerInfo serverInfo, IConfiguration configuration, int id, XuiV3Node node, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/nodes/update/{id}", node, true, cancellationToken);

    /// <summary>POST /panel/api/nodes/del/{id}. Deletes a remote node.</summary>
    public static Task<XuiV3ApiResponse<JToken>> DeleteNodeAsync(ServerInfo serverInfo, IConfiguration configuration, int id, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/nodes/del/{id}", null, true, cancellationToken);

    /// <summary>POST /panel/api/nodes/setEnable/{id}. Pauses or resumes node sync.</summary>
    public static Task<XuiV3ApiResponse<JToken>> SetNodeEnabledAsync(ServerInfo serverInfo, IConfiguration configuration, int id, bool enable, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/nodes/setEnable/{id}", new { enable }, true, cancellationToken);

    /// <summary>POST /panel/api/nodes/probe/{id}. Probes a saved node and refreshes cached health data.</summary>
    public static Task<XuiV3ApiResponse<JToken>> ProbeNodeAsync(ServerInfo serverInfo, IConfiguration configuration, int id, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/nodes/probe/{id}", null, true, cancellationToken);

    /// <summary>POST /panel/api/nodes/test. Probes a node definition without saving it.</summary>
    public static Task<XuiV3ApiResponse<JToken>> TestNodeAsync(ServerInfo serverInfo, IConfiguration configuration, XuiV3Node node, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/nodes/test", node, true, cancellationToken);

    /// <summary>GET /panel/api/nodes/history/{id}/{metric}/{bucket}. Gets node metric history.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetNodeHistoryAsync(ServerInfo serverInfo, IConfiguration configuration, int id, string metric, string bucket, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, $"/panel/api/nodes/history/{id}/{EscapePath(metric)}/{EscapePath(bucket)}", null, true, cancellationToken);

    /// <summary>GET /panel/api/nodes/webCert/{id}. Gets node web TLS cert/key paths.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetNodeWebCertAsync(ServerInfo serverInfo, IConfiguration configuration, int id, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, $"/panel/api/nodes/webCert/{id}", null, true, cancellationToken);

    /// <summary>POST /panel/api/nodes/certFingerprint. Reads an HTTPS certificate fingerprint without verifying it.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetNodeCertificateFingerprintAsync(ServerInfo serverInfo, IConfiguration configuration, object request, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/nodes/certFingerprint", request, true, cancellationToken);

    /// <summary>POST /panel/api/nodes/updatePanel. Triggers the official panel updater on selected nodes.</summary>
    public static Task<XuiV3ApiResponse<JToken>> UpdateNodesPanelAsync(ServerInfo serverInfo, IConfiguration configuration, object request, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/nodes/updatePanel", request, true, cancellationToken);

    /// <summary>GET /panel/api/custom-geo/list. Lists custom GeoIP/GeoSite sources.</summary>
    public static Task<XuiV3ApiResponse<List<XuiV3CustomGeoSource>>> GetCustomGeoSourcesAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<List<XuiV3CustomGeoSource>>(serverInfo, configuration, HttpMethod.Get, "/panel/api/custom-geo/list", null, true, cancellationToken);

    /// <summary>GET /panel/api/custom-geo/aliases. Lists aliases usable in routing rules.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetCustomGeoAliasesAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, "/panel/api/custom-geo/aliases", null, true, cancellationToken);

    /// <summary>
    /// POST /panel/api/custom-geo/add. Adds a custom geo source URL.
    /// </summary>
    /// <remarks>
    /// Adding a geo source creates panel state and is non-idempotent, so the request is sent exactly once with
    /// <see cref="XuiV3RequestRetryMode.NoAutomaticRetry"/>.
    /// </remarks>
    public static Task<XuiV3ApiResponse<JToken>> AddCustomGeoSourceAsync(ServerInfo serverInfo, IConfiguration configuration, XuiV3CustomGeoSource source, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/custom-geo/add", source, true, cancellationToken, retryMode: XuiV3RequestRetryMode.NoAutomaticRetry);

    /// <summary>POST /panel/api/custom-geo/update/{id}. Replaces a custom geo source.</summary>
    public static Task<XuiV3ApiResponse<JToken>> UpdateCustomGeoSourceAsync(ServerInfo serverInfo, IConfiguration configuration, int id, XuiV3CustomGeoSource source, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/custom-geo/update/{id}", source, true, cancellationToken);

    /// <summary>POST /panel/api/custom-geo/delete/{id}. Deletes a custom geo source and cached file.</summary>
    public static Task<XuiV3ApiResponse<JToken>> DeleteCustomGeoSourceAsync(ServerInfo serverInfo, IConfiguration configuration, int id, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/custom-geo/delete/{id}", null, true, cancellationToken);

    /// <summary>POST /panel/api/custom-geo/download/{id}. Downloads one custom geo source now.</summary>
    public static Task<XuiV3ApiResponse<JToken>> DownloadCustomGeoSourceAsync(ServerInfo serverInfo, IConfiguration configuration, int id, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/custom-geo/download/{id}", null, true, cancellationToken);

    /// <summary>POST /panel/api/custom-geo/update-all. Downloads every custom geo source.</summary>
    public static Task<XuiV3ApiResponse<JToken>> UpdateAllCustomGeoSourcesAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/custom-geo/update-all", null, true, cancellationToken);

    /// <summary>
    /// POST /panel/api/backuptotgbot. Sends a DB backup to configured Telegram chats.
    /// </summary>
    /// <remarks>
    /// The backup action has a real side effect on Telegram and is non-idempotent, so the request is sent exactly once
    /// with <see cref="XuiV3RequestRetryMode.NoAutomaticRetry"/> instead of replaying a duplicate backup message.
    /// </remarks>
    public static Task<XuiV3ApiResponse<JToken>> BackupToTelegramBotAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/backuptotgbot", null, true, cancellationToken, retryMode: XuiV3RequestRetryMode.NoAutomaticRetry);

    /// <summary>GET /panel/api/server/status. Real-time machine and Xray status.</summary>
    public static Task<XuiV3ApiResponse<XuiV3ServerStatus>> GetServerStatusAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<XuiV3ServerStatus>(serverInfo, configuration, HttpMethod.Get, "/panel/api/server/status", null, true, cancellationToken);

    /// <summary>GET /panel/api/server/history/{metric}/{bucket}. Aggregated server metric history.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetServerHistoryAsync(ServerInfo serverInfo, IConfiguration configuration, string metric, string bucket, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, $"/panel/api/server/history/{EscapePath(metric)}/{EscapePath(bucket)}", null, true, cancellationToken);

    /// <summary>GET /panel/api/server/cpuHistory/{bucket}. Legacy CPU history endpoint.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetServerCpuHistoryAsync(ServerInfo serverInfo, IConfiguration configuration, string bucket, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, $"/panel/api/server/cpuHistory/{EscapePath(bucket)}", null, true, cancellationToken);

    /// <summary>GET /panel/api/server/getConfigJson. Returns the assembled active Xray config JSON.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetServerConfigJsonAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, "/panel/api/server/getConfigJson", null, true, cancellationToken);

    /// <summary>GET /panel/api/server/getDb. Downloads the SQLite database as bytes.</summary>
    /// <param name="serverInfo">Required private panel descriptor with backup access.</param>
    /// <param name="configuration">Host authentication fallback and read budget settings.</param>
    /// <param name="cancellationToken">Caller cancellation covering download and backoff.</param>
    /// <returns>Private database bytes that must never enter logs or a public response.</returns>
    /// <remarks>Only transient read failures qualify for retries.</remarks>
    /// <exception cref="XuiV3ApiException">The panel refused the download.</exception>
    /// <example><code>var bytes = await GetDatabaseBackupAsync(server, configuration, token);</code></example>
    public static Task<byte[]> GetDatabaseBackupAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendPanelAsync(serverInfo, configuration, HttpMethod.Get, "/panel/api/server/getDb", null, true,
            cancellationToken, (content, token) => content.ReadAsByteArrayAsync(token));

    /// <summary>GET /panel/api/server/getNewUUID. Generates a UUID v4.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetNewUuidAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, "/panel/api/server/getNewUUID", null, true, cancellationToken);

    /// <summary>GET /panel/api/server/getNewX25519Cert. Generates a Reality X25519 keypair.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetNewX25519CertificateAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, "/panel/api/server/getNewX25519Cert", null, true, cancellationToken);

    /// <summary>GET /panel/api/server/getNewVlessEnc. Generates VLESS encryption auth options.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetNewVlessEncryptionAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, "/panel/api/server/getNewVlessEnc", null, true, cancellationToken);

    /// <summary>GET /panel/api/server/getNewmlkem768. Generates an ML-KEM-768 keypair.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetNewMlKem768Async(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, "/panel/api/server/getNewmlkem768", null, true, cancellationToken);

    /// <summary>GET /panel/api/server/getNewmldsa65. Generates an ML-DSA-65 keypair.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetNewMlDsa65Async(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, "/panel/api/server/getNewmldsa65", null, true, cancellationToken);

    /// <summary>POST /panel/api/server/getNewEchCert. Generates an ECH keypair and config list for an SNI.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetNewEchCertificateAsync(ServerInfo serverInfo, IConfiguration configuration, object request, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/server/getNewEchCert", request, true, cancellationToken);

    /// <summary>GET /panel/api/server/getPanelUpdateInfo. Checks whether a newer 3x-ui release exists.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetPanelUpdateInfoAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, "/panel/api/server/getPanelUpdateInfo", null, true, cancellationToken);

    /// <summary>GET /panel/api/server/getWebCertFiles. Returns panel web TLS certificate/key paths.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetWebCertificateFilesAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, "/panel/api/server/getWebCertFiles", null, true, cancellationToken);

    /// <summary>GET /panel/api/server/getXrayVersion. Lists Xray versions available for install.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetXrayVersionsAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, "/panel/api/server/getXrayVersion", null, true, cancellationToken);

    /// <summary>POST /panel/api/server/installXray/{version}. Downloads and installs a selected Xray version.</summary>
    public static Task<XuiV3ApiResponse<JToken>> InstallXrayAsync(ServerInfo serverInfo, IConfiguration configuration, string version, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/server/installXray/{EscapePath(version)}", null, true, cancellationToken);

    /// <summary>POST /panel/api/server/restartXrayService. Reloads Xray with the current config.</summary>
    public static Task<XuiV3ApiResponse<JToken>> RestartXrayServiceAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/server/restartXrayService", null, true, cancellationToken);

    /// <summary>POST /panel/api/server/stopXrayService. Stops Xray immediately.</summary>
    public static Task<XuiV3ApiResponse<JToken>> StopXrayServiceAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/server/stopXrayService", null, true, cancellationToken);

    /// <summary>POST /panel/api/server/updateGeofile. Refreshes default GeoIP/GeoSite files.</summary>
    public static Task<XuiV3ApiResponse<JToken>> UpdateGeofileAsync(ServerInfo serverInfo, IConfiguration configuration, object request = null, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/server/updateGeofile", request, true, cancellationToken);

    /// <summary>POST /panel/api/server/updateGeofile/{fileName}. Refreshes a single geo file.</summary>
    public static Task<XuiV3ApiResponse<JToken>> UpdateGeofileAsync(ServerInfo serverInfo, IConfiguration configuration, string fileName, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/server/updateGeofile/{EscapePath(fileName)}", null, true, cancellationToken);

    /// <summary>POST /panel/api/server/updatePanel. Self-updates the panel.</summary>
    public static Task<XuiV3ApiResponse<JToken>> UpdatePanelAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/api/server/updatePanel", null, true, cancellationToken);

    /// <summary>POST /panel/api/server/logs/{count}. Returns the last N panel log lines.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetPanelLogsAsync(ServerInfo serverInfo, IConfiguration configuration, int count, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/server/logs/{count}", null, true, cancellationToken);

    /// <summary>POST /panel/api/server/xraylogs/{count}. Returns the last N Xray log lines.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetXrayLogsAsync(ServerInfo serverInfo, IConfiguration configuration, int count, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/api/server/xraylogs/{count}", null, true, cancellationToken);

    /// <summary>
    /// POST /panel/api/server/importDB. Restores the panel DB from a local SQLite file path.
    /// </summary>
    /// <param name="serverInfo">Target XUI v3 panel descriptor containing endpoint and authentication metadata.</param>
    /// <param name="configuration">Runtime timeout and retry configuration.</param>
    /// <param name="dbFilePath">Absolute path of the local SQLite database file to upload.</param>
    /// <param name="cancellationToken">Token that cancels the multipart upload.</param>
    /// <returns>The panel import response envelope.</returns>
    /// <remarks>
    /// Restoring a database overwrites panel state and is non-idempotent, so the upload is sent exactly once with
    /// <see cref="XuiV3RequestRetryMode.NoAutomaticRetry"/>; a timeout must never trigger a blind second import.
    /// </remarks>
    /// <exception cref="XuiV3ApiException">HTTP failure or invalid import acknowledgement.</exception>
    /// <example><code>var result = await ImportDatabaseAsync(panel, configuration, approvedFile, token);</code></example>
    public static async Task<XuiV3ApiResponse<JToken>> ImportDatabaseAsync(ServerInfo serverInfo, IConfiguration configuration, string dbFilePath, CancellationToken cancellationToken = default)
    {
        var fileName = Path.GetFileName(dbFilePath);
        var raw = await SendPanelAsync(
            serverInfo,
            configuration,
            HttpMethod.Post,
            "/panel/api/server/importDB",
            async token =>
            {
                var content = new MultipartFormDataContent();
                content.Add(new ByteArrayContent(await File.ReadAllBytesAsync(dbFilePath, token)), "db", fileName);
                return content;
            },
            true,
            cancellationToken,
            ReadTextAsync,
            retryMode: XuiV3RequestRetryMode.NoAutomaticRetry);
        return XuiWire.ParseEnvelope<JToken>(raw);
    }

    /// <summary>GET /panel/api/server/xrayMetricsState. Returns whether Xray metrics are enabled and reachable.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetXrayMetricsStateAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, "/panel/api/server/xrayMetricsState", null, true, cancellationToken);

    /// <summary>GET /panel/api/server/xrayMetricsHistory/{metric}/{bucket}. Gets Xray runtime metric history.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetXrayMetricsHistoryAsync(ServerInfo serverInfo, IConfiguration configuration, string metric, string bucket, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, $"/panel/api/server/xrayMetricsHistory/{EscapePath(metric)}/{EscapePath(bucket)}", null, true, cancellationToken);

    /// <summary>GET /panel/api/server/xrayObservatory. Gets the latest Xray observatory snapshot.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetXrayObservatoryAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, "/panel/api/server/xrayObservatory", null, true, cancellationToken);

    /// <summary>GET /panel/api/server/xrayObservatoryHistory/{tag}/{bucket}. Gets observatory history for one outbound tag.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetXrayObservatoryHistoryAsync(ServerInfo serverInfo, IConfiguration configuration, string tag, string bucket, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, $"/panel/api/server/xrayObservatoryHistory/{EscapePath(tag)}/{EscapePath(bucket)}", null, true, cancellationToken);

    /// <summary>POST /panel/setting/all. Returns the full settings JSON.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetAllSettingsAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/setting/all", null, true, cancellationToken);

    /// <summary>POST /panel/setting/defaultSettings. Returns computed default settings.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetDefaultSettingsAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/setting/defaultSettings", null, true, cancellationToken);

    /// <summary>GET /panel/setting/getDefaultJsonConfig. Returns built-in default Xray JSON config.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetDefaultJsonConfigAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, "/panel/setting/getDefaultJsonConfig", null, true, cancellationToken);

    /// <summary>POST /panel/setting/update. Persists every panel setting at once.</summary>
    public static Task<XuiV3ApiResponse<JToken>> UpdateSettingsAsync(ServerInfo serverInfo, IConfiguration configuration, object settings, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/setting/update", settings, true, cancellationToken);

    /// <summary>POST /panel/setting/updateUser. Changes panel admin username and password.</summary>
    public static Task<XuiV3ApiResponse<JToken>> UpdatePanelUserAsync(ServerInfo serverInfo, IConfiguration configuration, string username, string password, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/setting/updateUser", new { username, password }, true, cancellationToken);

    /// <summary>POST /panel/setting/restartPanel. Restarts the 3x-ui process after a short grace period.</summary>
    public static Task<XuiV3ApiResponse<JToken>> RestartPanelAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/setting/restartPanel", null, true, cancellationToken);

    /// <summary>GET /panel/setting/apiTokens. Lists API token metadata. Plain token values are not returned.</summary>
    public static Task<XuiV3ApiResponse<List<XuiV3ApiTokenInfo>>> GetApiTokensAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<List<XuiV3ApiTokenInfo>>(serverInfo, configuration, HttpMethod.Get, "/panel/setting/apiTokens", null, true, cancellationToken);

    /// <summary>
    /// POST /panel/setting/apiTokens/create. Creates a Bearer token. The plaintext token is returned only once.
    /// </summary>
    /// <remarks>
    /// Token creation is non-idempotent and the plaintext is returned only once, so the request is sent exactly once
    /// with <see cref="XuiV3RequestRetryMode.NoAutomaticRetry"/> to avoid losing or duplicating credentials.
    /// </remarks>
    public static Task<XuiV3ApiResponse<XuiV3ApiTokenCreated>> CreateApiTokenAsync(ServerInfo serverInfo, IConfiguration configuration, string name, CancellationToken cancellationToken = default)
        => SendAsync<XuiV3ApiTokenCreated>(serverInfo, configuration, HttpMethod.Post, "/panel/setting/apiTokens/create", new { name }, true, cancellationToken, retryMode: XuiV3RequestRetryMode.NoAutomaticRetry);

    /// <summary>POST /panel/setting/apiTokens/delete/{id}. Permanently deletes an API token.</summary>
    public static Task<XuiV3ApiResponse<JToken>> DeleteApiTokenAsync(ServerInfo serverInfo, IConfiguration configuration, int id, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/setting/apiTokens/delete/{id}", null, true, cancellationToken);

    /// <summary>POST /panel/setting/apiTokens/setEnabled/{id}. Enables or disables an API token.</summary>
    public static Task<XuiV3ApiResponse<JToken>> SetApiTokenEnabledAsync(ServerInfo serverInfo, IConfiguration configuration, int id, bool enabled, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/setting/apiTokens/setEnabled/{id}", new { enabled }, true, cancellationToken);

    /// <summary>POST /panel/xray/. Returns Xray template, inbound tags, reverse tags and outbound test URL.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetXraySettingsAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/xray/", null, true, cancellationToken);

    /// <summary>GET /panel/xray/getDefaultJsonConfig. Returns built-in default Xray config.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetXrayDefaultJsonConfigAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, "/panel/xray/getDefaultJsonConfig", null, true, cancellationToken);

    /// <summary>GET /panel/xray/getOutboundsTraffic. Returns traffic counters for every outbound.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetOutboundsTrafficAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, "/panel/xray/getOutboundsTraffic", null, true, cancellationToken);

    /// <summary>GET /panel/xray/getXrayResult. Returns recent Xray stdout/stderr output.</summary>
    public static Task<XuiV3ApiResponse<JToken>> GetXrayResultAsync(ServerInfo serverInfo, IConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Get, "/panel/xray/getXrayResult", null, true, cancellationToken);

    /// <summary>POST /panel/xray/update. Saves Xray JSON config and optional outbound test URL as form fields.</summary>
    /// <param name="serverInfo">Required target panel for this administrative write.</param>
    /// <param name="configuration">Host authentication fallback and timeout settings.</param>
    /// <param name="xraySetting">Private configuration JSON. Null submits the legacy empty field.</param>
    /// <param name="outboundTestUrl">Optional private URL. Blank values are omitted.</param>
    /// <param name="cancellationToken">Caller token for the single HTTP attempt.</param>
    /// <returns>Private acknowledgement. Check success before reporting application.</returns>
    /// <remarks>Never replay a form submission after an inconclusive response.</remarks>
    /// <exception cref="XuiV3ApiException">HTTP failure or malformed acknowledgement.</exception>
    /// <example><code>var result = await UpdateXrayConfigAsync(panel, configuration, settings);</code></example>
    public static async Task<XuiV3ApiResponse<JToken>> UpdateXrayConfigAsync(ServerInfo serverInfo, IConfiguration configuration, string xraySetting, string outboundTestUrl = null, CancellationToken cancellationToken = default)
    {
        var fields = new Dictionary<string, string> { ["xraySetting"] = xraySetting ?? "" };
        if (!string.IsNullOrWhiteSpace(outboundTestUrl))
            fields["outboundTestUrl"] = outboundTestUrl;

        var raw = await SendPanelAsync(serverInfo, configuration, HttpMethod.Post, "/panel/xray/update",
            _ => Task.FromResult<HttpContent>(new FormUrlEncodedContent(fields)), true, cancellationToken,
            ReadTextAsync, retryMode: XuiV3RequestRetryMode.NoAutomaticRetry);
        return XuiWire.ParseEnvelope<JToken>(raw);
    }

    /// <summary>POST /panel/xray/warp/{action}. Runs Warp action: data, del, config, reg or license.</summary>
    public static Task<XuiV3ApiResponse<JToken>> ManageWarpAsync(ServerInfo serverInfo, IConfiguration configuration, string action, object request = null, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/xray/warp/{EscapePath(action)}", request, true, cancellationToken);

    /// <summary>POST /panel/xray/nord/{action}. Runs NordVPN action: countries, servers, reg, setKey, data or del.</summary>
    public static Task<XuiV3ApiResponse<JToken>> ManageNordAsync(ServerInfo serverInfo, IConfiguration configuration, string action, object request = null, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, $"/panel/xray/nord/{EscapePath(action)}", request, true, cancellationToken);

    /// <summary>POST /panel/xray/resetOutboundsTraffic. Resets traffic counters for an outbound tag.</summary>
    public static Task<XuiV3ApiResponse<JToken>> ResetOutboundTrafficAsync(ServerInfo serverInfo, IConfiguration configuration, string tag, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/xray/resetOutboundsTraffic", new { tag }, true, cancellationToken);

    /// <summary>POST /panel/xray/testOutbound. Tests an outbound JSON configuration.</summary>
    public static Task<XuiV3ApiResponse<JToken>> TestOutboundAsync(ServerInfo serverInfo, IConfiguration configuration, object request, CancellationToken cancellationToken = default)
        => SendAsync<JToken>(serverInfo, configuration, HttpMethod.Post, "/panel/xray/testOutbound", request, true, cancellationToken);

    /// <summary>GET /{subPath}{subid}. Returns base64 subscription text from the subscription server.</summary>
    public static Task<string> GetSubscriptionAsync(ServerInfo serverInfo, string subId, string subPath = "sub/", CancellationToken cancellationToken = default)
        => SendSubscriptionRawAsync(serverInfo, subPath, subId, "text/plain", cancellationToken);

    /// <summary>GET /{jsonPath}{subid}. Returns JSON subscription array from the subscription server.</summary>
    /// <param name="serverInfo">Required private subscription server descriptor.</param>
    /// <param name="subId">Authorized client's private subscription identifier.</param>
    /// <param name="jsonPath">Configured relative JSON path, defaulting to json/.</param>
    /// <param name="cancellationToken">Caller token for the single read.</param>
    /// <returns>Private subscription data for authorized delivery only.</returns>
    /// <remarks>Never logs credentials or the private JSON on failure.</remarks>
    /// <exception cref="XuiV3ApiException">HTTP error or malformed JSON.</exception>
    /// <example><code>var json = await GetJsonSubscriptionAsync(server, subId);</code></example>
    public static async Task<JToken> GetJsonSubscriptionAsync(ServerInfo serverInfo, string subId, string jsonPath = "json/", CancellationToken cancellationToken = default)
    {
        var raw = await SendSubscriptionRawAsync(serverInfo, jsonPath, subId, "application/json", cancellationToken);
        return XuiWire.ParseSubscription(raw);
    }

    /// <summary>GET /{clashPath}{subid}. Returns Clash/Mihomo YAML subscription from the subscription server.</summary>
    public static Task<string> GetClashSubscriptionAsync(ServerInfo serverInfo, string subId, string clashPath = "clash/", CancellationToken cancellationToken = default)
        => SendSubscriptionRawAsync(serverInfo, clashPath, subId, "text/yaml", cancellationToken);

    /// <summary>GET /ws. Builds the websocket URI. Bearer auth is not supported by this endpoint; use session cookie auth.</summary>
    /// <param name="serverInfo">Required private server address and optional root.</param>
    /// <returns>Private socket URI without credentials for the selected panel.</returns>
    /// <remarks>Constructs the URI without opening a connection.</remarks>
    /// <example><code>var uri = BuildWebSocketUri(server);</code></example>
    public static Uri BuildWebSocketUri(ServerInfo serverInfo)
    {
        var panelUri = XuiTransport.PanelUri(serverInfo.Url, serverInfo.RootPath, "/ws", null);
        var builder = new UriBuilder(panelUri)
        {
            Scheme = panelUri.Scheme == "https" ? "wss" : "ws"
        };
        return builder.Uri;
    }

    /// <summary>
    /// Sends one JSON XUI v3 request and deserializes the standard panel response envelope.
    /// </summary>
    /// <typeparam name="T">Type expected in the response <c>obj</c> field.</typeparam>
    /// <param name="serverInfo">Target panel descriptor containing endpoint and authentication metadata.</param>
    /// <param name="configuration">Runtime timeout and retry configuration.</param>
    /// <param name="method">HTTP method required by the panel endpoint.</param>
    /// <param name="relativePath">Panel-relative API path; it must not contain secrets.</param>
    /// <param name="body">Optional JSON request body.</param>
    /// <param name="authenticate">Whether bearer or session authentication is required.</param>
    /// <param name="cancellationToken">Token that cancels the request and any permitted retry delay.</param>
    /// <param name="query">Optional query values encoded into the request URI.</param>
    /// <param name="retryMode">Replay semantics; non-idempotent mutations must use <c>NoAutomaticRetry</c>.</param>
    /// <param name="executionPolicy">
    /// Execution boundary for the logical request. <see cref="XuiV3RequestExecutionPolicy.ForegroundRead"/> applies one
    /// overall wall-clock budget across every attempt, backoff, and response read and raises
    /// <see cref="XuiV3ForegroundReadTimeoutException"/> on expiry. Mutation policies prohibit replay.
    /// No policy makes a write eligible for read retries.
    /// </param>
    /// <returns>The deserialized XUI response envelope.</returns>
    /// <remarks>
    /// A successful HTTP status can still contain <c>success=false</c>; callers remain responsible for checking the
    /// panel envelope. Reconcile ambiguous writes through the original workflow using read-only evidence.
    /// JSON conversion is measured independently as xui_response_parse after the transport has finished.
    /// </remarks>
    /// <exception cref="XuiV3ApiException">HTTP failure or invalid acknowledgement.</exception>
    /// <exception cref="HttpRequestException">Transport failed without a usable response.</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled or the attempt timed out.</exception>
    /// <example><code>var result = await SendAsync&lt;JToken&gt;(panel, config, HttpMethod.Get, "/panel/api/clients/list");</code></example>
    public static async Task<XuiV3ApiResponse<T>> SendAsync<T>(
        ServerInfo serverInfo,
        IConfiguration configuration,
        HttpMethod method,
        string relativePath,
        object body = null,
        bool authenticate = true,
        CancellationToken cancellationToken = default,
        IDictionary<string, string> query = null,
        XuiV3RequestRetryMode retryMode = XuiV3RequestRetryMode.ReadOnly,
        XuiV3RequestExecutionPolicy executionPolicy = XuiV3RequestExecutionPolicy.BackgroundRead)
    {
        var raw = await SendPanelAsync(serverInfo, configuration, method, relativePath,
            _ => Task.FromResult(XuiWire.BuildContent(body)), authenticate, cancellationToken,
            ReadTextAsync, query, body is HttpContent ? XuiV3RequestRetryMode.NoAutomaticRetry : retryMode, executionPolicy);
        using var parsing = TelegramUpdateLatencyScope.Current?.Measure(TelegramUpdateStage.XuiResponseParsing) ?? default;
        return XuiWire.ParseEnvelope<T>(raw);
    }

    /// <summary>Buffers private text for decoding after the transport finishes.</summary>
    /// <param name="content">Required successful response owned by the adapter.</param>
    /// <param name="token">Effective attempt token including any interactive deadline.</param>
    /// <returns>Possibly empty sensitive text for local parsing only.</returns>
    /// <remarks>Does not dispose the adapter's response or log its contents.</remarks>
    /// <example><code>var raw = await ReadTextAsync(content, token);</code></example>
    private static Task<string> ReadTextAsync(HttpContent content, CancellationToken token)
        => content.ReadAsStringAsync(token);

    /// <summary>Bridges host settings and ambient update timing to one infrastructure operation.</summary>
    /// <typeparam name="T">Buffered response type for the selected endpoint.</typeparam>
    /// <param name="server">Required private panel resolved for the current owned or tenant operation.</param>
    /// <param name="configuration">Optional host settings for timeouts and fallback authentication.</param>
    /// <param name="method">Required HTTP verb.</param>
    /// <param name="path">Required route with private identifiers escaped as individual segments.</param>
    /// <param name="content">Optional per-attempt request body factory.</param>
    /// <param name="authenticate">Whether to use the server token or its configured fallback.</param>
    /// <param name="token">Current request or worker cancellation.</param>
    /// <param name="read">Required buffer reader with no business effects.</param>
    /// <param name="query">Optional private query fields, encoded by the adapter.</param>
    /// <param name="retryMode">Caller restriction on transient read retries.</param>
    /// <param name="executionPolicy">Timing and mutation constraints of the host operation.</param>
    /// <returns>Private response buffered once for the calling endpoint.</returns>
    /// <remarks>Captures settings once per operation. Both bot types keep their own caller-supplied server
    /// and timing scopes. No authorization, persistence or financial decisions are made here.</remarks>
    /// <exception cref="XuiV3ApiException">Panel returned an HTTP failure.</exception>
    /// <exception cref="HttpRequestException">No usable response after the permitted attempts.</exception>
    /// <example><code>var raw = await SendPanelAsync(server, config, HttpMethod.Get, path, null, true, token, ReadTextAsync);</code></example>
    private static async Task<T> SendPanelAsync<T>(ServerInfo server, IConfiguration configuration, HttpMethod method,
        string path, Func<CancellationToken, Task<HttpContent>> content, bool authenticate, CancellationToken token,
        Func<HttpContent, CancellationToken, Task<T>> read, IDictionary<string, string> query = null,
        XuiV3RequestRetryMode retryMode = XuiV3RequestRetryMode.ReadOnly,
        XuiV3RequestExecutionPolicy executionPolicy = XuiV3RequestExecutionPolicy.BackgroundRead)
    {
        ArgumentNullException.ThrowIfNull(server);
        var stage = XuiTransport.IsRead(method, path) ? TelegramUpdateStage.XuiRead : TelegramUpdateStage.XuiMutation;
        using var latency = TelegramUpdateLatencyScope.Current?.Measure(stage) ?? default;
        using var timing = XuiOperationTiming.BeginCurrentPanelCall();
        var config = configuration?.Get<AppConfig>() ?? new AppConfig();
        var transport = new XuiTransport(config.XuiV3RequestTimeoutSeconds, config.XuiV3TransientRetryCount,
            config.XuiV3TransientRetryBaseDelayMs, config.XuiV3TransientRetryMaxDelayMs, ResolveForegroundReadOverallBudget(config));

        // Never substitute another panel's credential for an explicit per-server token.
        var bearer = string.IsNullOrWhiteSpace(server.ApiToken) ? config.XuiV3ApiToken : server.ApiToken;
        return await transport.SendAsync(server.Url, server.RootPath, method, path, query, authenticate ? bearer : null,
            content, read, retryMode, executionPolicy,
            (retry, safe) => DailyErrorFileLoggerProvider.WriteExternalDiagnostic(configuration,
                retry ? LogLevel.Warning : LogLevel.Error, nameof(ApiServicev3), safe), token);
    }


    /// <summary>
    /// Resolves the configured overall foreground XUI read budget, clamped to the documented hard cap.
    /// </summary>
    /// <param name="appConfig">Runtime application settings; a missing or non-positive value keeps the default.</param>
    /// <returns>
    /// The overall wall-clock budget for one foreground logical read, never exceeding
    /// <see cref="ForegroundReadOverallHardCap"/> and never below one millisecond.
    /// </returns>
    /// <remarks>
    /// The configured value is expressed in fractional seconds so tests can inject sub-second budgets deterministically.
    /// A null configuration, or one whose <see cref="AppConfig.XuiV3ForegroundReadTimeoutSeconds"/> is absent, zero, or
    /// negative, falls back to <see cref="DefaultForegroundReadOverallBudget"/> rather than to a near-zero window.
    /// </remarks>
    public static TimeSpan ResolveForegroundReadOverallBudget(AppConfig appConfig)
    {
        // Fall back to the documented default whenever configuration cannot supply a positive budget, so a missing or
        // misconfigured value can never collapse an interactive read into an immediate timeout.
        var configuredSeconds = appConfig?.XuiV3ForegroundReadTimeoutSeconds ?? 0;
        var seconds = configuredSeconds > 0 ? configuredSeconds : DefaultForegroundReadOverallBudget.TotalSeconds;
        var clamped = Math.Clamp(seconds * 1000.0, 1.0, ForegroundReadOverallHardCap.TotalMilliseconds);
        return TimeSpan.FromMilliseconds(clamped);
    }


    /// <summary>
    /// Downloads one raw subscription representation while contributing its HTTP duration to the current XUI audit.
    /// </summary>
    /// <param name="serverInfo">
    /// XUI server descriptor supplying the subscription base URL. Authentication secrets are resolved internally and
    /// must never be embedded in log output.
    /// </param>
    /// <param name="pathPrefix">Configured relative subscription path such as <c>sub/</c> or <c>clash/</c>.</param>
    /// <param name="subId">Required panel subscription identifier. It is sensitive and must never be logged.</param>
    /// <param name="accept">HTTP Accept media type expected by the caller.</param>
    /// <param name="cancellationToken">Token that cancels the outbound subscription request.</param>
    /// <returns>The raw UTF-8 response body; it may be empty when the panel returns an empty successful response.</returns>
    /// <remarks>
    /// The complete request is measured only when a surrounding <see cref="XuiOperationTiming"/> scope exists. This
    /// method does not create an operation scope by itself, so read-only subscription requests outside audited account
    /// activities do not produce timing logs.
    /// When an update latency scope exists, the complete awaited subscription read is also attributed to xui_read,
    /// without retaining its subscription identifier or endpoint.
    /// </remarks>
    /// <exception cref="ArgumentException">Thrown when the configured base URL or path cannot form a valid URI.</exception>
    /// <exception cref="XuiV3ApiException">The endpoint returned an unsuccessful status.</exception>
    /// <exception cref="HttpRequestException">The subscription read failed before a response arrived.</exception>
    /// <example><code>var raw = await SendSubscriptionRawAsync(server, "sub/", subId, "text/plain", token);</code></example>
    private static async Task<string> SendSubscriptionRawAsync(
        ServerInfo serverInfo,
        string pathPrefix,
        string subId,
        string accept,
        CancellationToken cancellationToken)
    {
        using var panelMeasurement = XuiOperationTiming.BeginCurrentPanelCall();
        using var latencyMeasurement = TelegramUpdateLatencyScope.Current?.Measure(TelegramUpdateStage.XuiRead) ?? default;
        var baseUrl = string.IsNullOrWhiteSpace(serverInfo.SubLinkUrl)
            ? serverInfo.Url
            : serverInfo.SubLinkUrl;

        // Subscription reads use the original 100-second HttpClient default and never carry a panel token.
        var transport = new XuiTransport(100, 0, 0, 0, DefaultForegroundReadOverallBudget);
        var path = "/" + (pathPrefix ?? "sub/").Trim('/') + "/" + EscapePath(subId);
        return await transport.SendAsync(baseUrl, null, HttpMethod.Get, path, null, null, null, ReadTextAsync,
            XuiV3RequestRetryMode.NoAutomaticRetry, XuiV3RequestExecutionPolicy.BackgroundRead,
            static (_, _) => { }, cancellationToken, accept);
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
    /// <example><code>var transient = IsTransientXuiTransportException(error, token);</code></example>
    public static bool IsTransientXuiTransportException(Exception exception, CancellationToken cancellationToken = default)
        => XuiTransport.IsTransientXuiTransportException(exception, cancellationToken);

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
    /// <example><code>if (ApiServicev3.IsTlsRecordIntegrityFailure(ex)) markOutcomeAmbiguous();</code></example>
    public static bool IsTlsRecordIntegrityFailure(Exception exception)
        => XuiTransport.IsTlsRecordIntegrityFailure(exception);

    private static string EscapePath(string value)
    {
        return Uri.EscapeDataString(value ?? "");
    }

    /// <summary>
    /// Builds the client object that is sent to the XUI v3 <c>addClient</c> API.
    /// </summary>
    /// <param name="accountDto">
    /// User-facing account request from the bot flow. It supplies Telegram owner id, selected period, service key,
    /// traffic fallback, generated email counter, and target panel information.
    /// </param>
    /// <param name="options">
    /// Resolved v3 creation options from the purchase service, including traffic bytes, duration, IP limit, comment
    /// metadata, subscription id override, and first-use-expiry behavior.
    /// </param>
    /// <returns>
    /// A panel payload with traffic limit in bytes, expiry time in milliseconds, Telegram id, subscription id, and JSON
    /// comment metadata. The UUID is intentionally left to 3x-ui so the returned result can use the panel's real value.
    /// </returns>
    /// <remarks>
    /// After the add request succeeds, <see cref="CreateUserAccountAsync"/> reads the client back from the panel and
    /// exposes that real panel UUID through <see cref="XuiV3AccountCreationResult.Uuid"/>. Do not generate an arbitrary
    /// UUID here, because the Gozargah website sync must match the account actually stored in 3x-ui.
    /// </remarks>
    private static XuiV3ClientPayload BuildClientPayload(AccountDto accountDto, XuiV3CreateAccountOptions options)
    {
        var trafficGb = options.TrafficGb > 0 ? options.TrafficGb : Convert.ToInt32(accountDto.TotoalGB);
        var trafficBytes = options.TrafficBytes > 0 ? options.TrafficBytes : ApiService.ConvertGBToBytes(trafficGb);
        var durationDays = options.DurationDays
            ?? ApiService.ConvertPeriodToDays(accountDto.SelectedPeriod);

        var email = string.IsNullOrWhiteSpace(options.Email)
            ? AccountGenerator.GenerateRandomAccountName()
            : options.Email;

        if (accountDto.AccountCounter > 0)
            email += "_" + accountDto.AccountCounter;

        var expiryTime = durationDays <= 0
            ? 0
            : DateTimeOffset.UtcNow.AddDays(durationDays).ToUnixTimeMilliseconds();

        if (options.StartExpiryAfterFirstUse && durationDays > 0)
            expiryTime = -(long)TimeSpan.FromDays(durationDays).TotalMilliseconds;

        return new XuiV3ClientPayload
        {
            Email = email,
            TotalGB = trafficBytes,
            ExpiryTime = expiryTime,
            TgId = accountDto.TelegramUserId,
            LimitIp = options.LimitIp,
            Enable = true,
            SubId = string.IsNullOrWhiteSpace(options.SubId) ? email : options.SubId,
            Flow = options.UseVisionFlow ? "xtls-rprx-vision" : null,
            Comment = options.Comment
        };
    }

    /// <summary>
    /// Extracts the real panel UUID from a direct VLESS or VMess link returned by 3x-ui.
    /// </summary>
    /// <param name="configLink">
    /// Direct configuration link returned by <c>GetClientLinksAsync</c>. VLESS links store the UUID before
    /// <c>@</c>; VMess links store it in the decoded JSON <c>id</c> field.
    /// </param>
    /// <param name="uuid">Extracted UUID when the method returns <c>true</c>; otherwise <c>null</c>.</param>
    /// <returns><c>true</c> when a valid UUID was found in the panel-generated link; otherwise <c>false</c>.</returns>
    /// <remarks>
    /// This is a fallback for panels that omit <c>uuid</c> from the client lookup response but still return a valid
    /// direct config link. The value is panel-derived and must not be replaced with a locally generated UUID.
    /// </remarks>
    private static bool TryExtractUuidFromConfigLink(string configLink, out string uuid)
    {
        uuid = null;
        if (string.IsNullOrWhiteSpace(configLink))
            return false;

        var value = configLink.Trim();
        if (value.StartsWith("vless://", StringComparison.OrdinalIgnoreCase))
        {
            var rest = value["vless://".Length..];
            var atIndex = rest.IndexOf('@');
            if (atIndex > 0 && Guid.TryParse(rest[..atIndex], out var parsed))
            {
                uuid = parsed.ToString();
                return true;
            }
        }

        if (value.StartsWith("vmess://", StringComparison.OrdinalIgnoreCase))
        {
            var encoded = value["vmess://".Length..].Trim();
            try
            {
                encoded = encoded.PadRight(encoded.Length + ((4 - encoded.Length % 4) % 4), '=');
                var json = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
                var token = JObject.Parse(json);
                var candidate = token["id"]?.ToString();
                if (Guid.TryParse(candidate, out var parsed))
                {
                    uuid = parsed.ToString();
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    public static string BuildSubscriptionLink(ServerInfo serverInfo, string subId)
    {
        if (serverInfo == null || string.IsNullOrWhiteSpace(subId))
            return null;

        if (!string.IsNullOrWhiteSpace(serverInfo.SubLinkUrl))
            return serverInfo.SubLinkUrl.TrimEnd('/') + "/" + subId;

        if (string.IsNullOrWhiteSpace(serverInfo.Url))
            return null;

        var baseUrl = serverInfo.Url.TrimEnd('/');
        var rootPath = (serverInfo.RootPath ?? string.Empty).Trim('/');
        var subPath = string.IsNullOrWhiteSpace(rootPath)
            ? "sub"
            : rootPath + "/sub";

        return baseUrl + "/" + subPath + "/" + EscapePath(subId);
    }
}

public enum XuiPanelApiVersion
{
    Unknown = 0,
    V2 = 2,
    V3 = 3
}


/// <summary>Resolved provisioning inputs and private persistence dependencies for one XUI v3 account.</summary>
/// <remarks>
/// OperationKey identifies the business intent. Mutable display identifiers and an optional foreground network
/// lifetime never replace its durable reservation. Only positive panel proof authorizes successful delivery/settlement;
/// expiry does not prove rejection, authorize another POST, or release a financial/quota claim.
/// </remarks>
public class XuiV3CreateAccountOptions
{
    /// <summary>Optional internal tenant receipt id checked atomically when admitting a courtesy POST.</summary>
    [JsonIgnore]
    public int? PendingTenantReceiptId { get; set; }

    /// <summary>Optional stable purchase/order-account key; repeated invocations become GET-only recovery.</summary>
    public string OperationKey { get; set; }
    /// <summary>Required durable reservation store when OperationKey is provided; never serialized or logged.</summary>
    [JsonIgnore]
    public XuiV3CreationOperationStore OperationStore { get; set; }
    /// <summary>Optional positive overall network lifetime for a foreground durable creation; null preserves background/provider behavior.</summary>
    /// <remarks>
    /// Starts after identity reservation and is capped at fifteen seconds. The single POST, read-back and optional
    /// links share this lifetime; local proof/state writes do not. Expiry is ambiguous without positive proof and
    /// never grants replay or compensation. Excluded from immutable business identity and serialized payloads.
    /// </remarks>
    [JsonIgnore]
    public TimeSpan? ForegroundNetworkBudget { get; set; }
    /// <summary>
    /// Optional durable identity of the explicit event that authorized a tenant retry generation; persisted on the
    /// reservation and reused only for replay detection. Restricted non-secret value, never customer text.
    /// </summary>
    public string AuthorizedByKey { get; set; }
    /// <summary>Optional nonnegative confirmed catalog price in toman, included in immutable intent comparison; no debit is performed here.</summary>
    public long? PriceToman { get; set; }
    /// <summary>Required positive x-ui inbound identifiers belonging to the selected panel.</summary>
    public IEnumerable<int> InboundIds { get; set; }
    /// <summary>Whether to persist delivery state for the active bot and Telegram owner after creation.</summary>
    public bool SaveUserStatus { get; set; } = true;
    /// <summary>Display quota in GB; zero uses the account request fallback.</summary>
    public int TrafficGb { get; set; }
    /// <summary>Authoritative quota in bytes when positive; otherwise derived from GB.</summary>
    public long TrafficBytes { get; set; }
    /// <summary>Lifetime in whole days; null uses the legacy selected-period value, and zero means unlimited.</summary>
    public int? DurationDays { get; set; }
    /// <summary>Panel IP/device limit; zero leaves the panel's unlimited convention.</summary>
    public int LimitIp { get; set; }
    /// <summary>Optional exact account email; a generated name is durably reserved when absent.</summary>
    public string Email { get; set; }
    /// <summary>Optional private subscription identifier; never log it or include it in diagnostic metadata.</summary>
    public string SubId { get; set; }
    /// <summary>Private ownership and plan JSON sent as the panel comment.</summary>
    public string Comment { get; set; }
    /// <summary>Whether to request the Vision flow for the created client.</summary>
    public bool UseVisionFlow { get; set; }
    /// <summary>Whether the panel should start the duration on first use using its negative-millisecond convention.</summary>
    public bool StartExpiryAfterFirstUse { get; set; }
}

/// <summary>
/// Result returned after the bot creates one XUI v3 client on the configured 3x-ui panel.
/// </summary>
/// <remarks>
/// The object is used both for Telegram delivery and for downstream integrations such as tenant order
/// fulfillment and the Gozargah site sync outbox. Values come from the panel payload that was accepted by
/// 3x-ui, so callers may safely use <see cref="Email"/>, <see cref="Uuid"/>, and <see cref="SubId"/> as
/// idempotency keys for external systems after <see cref="Success"/> is <c>true</c>.
/// </remarks>
public class XuiV3AccountCreationResult
{
    /// <summary>
    /// Indicates whether 3x-ui accepted the client creation request.
    /// </summary>
    public bool Success { get; set; }

    /// <summary>
    /// API version used for the successful or failed panel operation.
    /// </summary>
    public XuiPanelApiVersion ApiVersion { get; set; }

    /// <summary>
    /// Fixed user-safe result message suitable for Telegram. Raw panel responses and exception messages must never
    /// be assigned to this property.
    /// </summary>
    public string Message { get; set; }

    /// <summary>
    /// XUI client email/name generated by the bot and used as the main account identifier.
    /// </summary>
    public string Email { get; set; }

    /// <summary>
    /// UUID assigned to the XUI client. This value is required by VLESS links and by website sync payloads.
    /// </summary>
    public string Uuid { get; set; }

    /// <summary>
    /// Subscription id attached to the client. When empty, callers usually fall back to <see cref="Email"/>.
    /// </summary>
    public string SubId { get; set; }

    /// <summary>
    /// Direct configuration link returned or built for the created account.
    /// </summary>
    public string ConfigLink { get; set; }

    /// <summary>
    /// Subscription URL that can be sent to the Telegram user.
    /// </summary>
    public string SubLink { get; set; }

    /// <summary>
    /// Traffic allowance in gigabytes for display and audit metadata.
    /// </summary>
    public int TrafficGb { get; set; }

    /// <summary>
    /// Traffic allowance in bytes as sent to the 3x-ui panel.
    /// </summary>
    public long TrafficBytes { get; set; }

    /// <summary>
    /// Expiry timestamp in milliseconds, or a negative first-use duration for unlimited accounts.
    /// </summary>
    public long ExpiryTime { get; set; }

    /// <summary>
    /// Duration in days selected by the user, or <c>null</c> when the plan does not have a fixed day count.
    /// </summary>
    public int? DurationDays { get; set; }

    /// <summary>
    /// JSON comment stored on the XUI client. It contains bot, user, service, plan, and audit metadata.
    /// </summary>
    public string Comment { get; set; }

    /// <summary>
    /// XUI inbound ids used when attaching the client to the panel.
    /// </summary>
    public List<int> InboundIds { get; set; } = new List<int>();

    /// <summary>
    /// Raw panel response retained for diagnostics. Do not expose this value directly to Telegram users.
    /// </summary>
    public JToken RawResponse { get; set; }
}


public class XuiV3ClientPageQuery
{
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 25;
    public string Search { get; set; }
    public string Filter { get; set; }
    public string Protocol { get; set; }
    public string Sort { get; set; }
    public string Order { get; set; }
}

public class XuiV3ClientGroup
{
    [JsonProperty("name")]
    public string Name { get; set; }

    [JsonProperty("count")]
    public int Count { get; set; }

    [JsonExtensionData]
    public IDictionary<string, JToken> Extra { get; set; }
}

public class XuiV3Inbound
{
    [JsonProperty("id")]
    public int Id { get; set; }

    [JsonProperty("userId")]
    public int UserId { get; set; }

    [JsonProperty("up")]
    public long Up { get; set; }

    [JsonProperty("down")]
    public long Down { get; set; }

    [JsonProperty("total")]
    public long Total { get; set; }

    [JsonProperty("remark")]
    public string Remark { get; set; }

    [JsonProperty("enable")]
    public bool Enable { get; set; } = true;

    [JsonProperty("expiryTime")]
    public long ExpiryTime { get; set; }

    [JsonProperty("listen")]
    public string Listen { get; set; }

    [JsonProperty("port")]
    public int Port { get; set; }

    [JsonProperty("protocol")]
    public string Protocol { get; set; }

    [JsonProperty("settings")]
    public JToken Settings { get; set; }

    [JsonProperty("streamSettings")]
    public JToken StreamSettings { get; set; }

    [JsonProperty("tag")]
    public string Tag { get; set; }

    [JsonProperty("sniffing")]
    public JToken Sniffing { get; set; }

    [JsonProperty("clientStats")]
    public JToken ClientStats { get; set; }

    [JsonExtensionData]
    public IDictionary<string, JToken> Extra { get; set; }
}

public class XuiV3InboundOption
{
    [JsonProperty("id")]
    public int Id { get; set; }

    [JsonProperty("remark")]
    public string Remark { get; set; }

    [JsonProperty("protocol")]
    public string Protocol { get; set; }

    [JsonProperty("port")]
    public int Port { get; set; }

    [JsonProperty("tlsFlowCapable")]
    public bool TlsFlowCapable { get; set; }
}

public class XuiV3Node
{
    [JsonProperty("id")]
    public int Id { get; set; }

    [JsonProperty("name")]
    public string Name { get; set; }

    [JsonProperty("remark")]
    public string Remark { get; set; }

    [JsonProperty("scheme")]
    public string Scheme { get; set; } = "https";

    [JsonProperty("address")]
    public string Address { get; set; }

    [JsonProperty("port")]
    public int Port { get; set; }

    [JsonProperty("basePath")]
    public string BasePath { get; set; } = "/";

    [JsonProperty("apiToken")]
    public string ApiToken { get; set; }

    [JsonProperty("enable")]
    public bool Enable { get; set; } = true;

    [JsonProperty("allowPrivateAddress")]
    public bool AllowPrivateAddress { get; set; }

    [JsonExtensionData]
    public IDictionary<string, JToken> Extra { get; set; }
}

public class XuiV3CustomGeoSource
{
    [JsonProperty("id")]
    public int Id { get; set; }

    [JsonProperty("type")]
    public string Type { get; set; }

    [JsonProperty("alias")]
    public string Alias { get; set; }

    [JsonProperty("url")]
    public string Url { get; set; }

    [JsonExtensionData]
    public IDictionary<string, JToken> Extra { get; set; }
}

public class XuiV3ServerStatus
{
    [JsonProperty("cpu")]
    public decimal Cpu { get; set; }

    [JsonProperty("mem")]
    public XuiV3SizePair Mem { get; set; }

    [JsonProperty("swap")]
    public XuiV3SizePair Swap { get; set; }

    [JsonProperty("disk")]
    public XuiV3SizePair Disk { get; set; }

    [JsonProperty("netIO")]
    public XuiV3NetIo NetIO { get; set; }

    [JsonProperty("xray")]
    public XuiV3XrayState Xray { get; set; }

    [JsonProperty("tcpCount")]
    public int TcpCount { get; set; }

    [JsonProperty("load")]
    public JToken Load { get; set; }

    [JsonExtensionData]
    public IDictionary<string, JToken> Extra { get; set; }
}

public class XuiV3SizePair
{
    [JsonProperty("current")]
    public long Current { get; set; }

    [JsonProperty("total")]
    public long Total { get; set; }
}

public class XuiV3NetIo
{
    [JsonProperty("up")]
    public long Up { get; set; }

    [JsonProperty("down")]
    public long Down { get; set; }
}

public class XuiV3XrayState
{
    [JsonProperty("state")]
    public string State { get; set; }

    [JsonProperty("version")]
    public string Version { get; set; }
}

public class XuiV3ApiTokenInfo
{
    [JsonProperty("id")]
    public int Id { get; set; }

    [JsonProperty("name")]
    public string Name { get; set; }

    [JsonProperty("enabled")]
    public bool Enabled { get; set; }

    [JsonProperty("createdAt")]
    public long CreatedAt { get; set; }
}

public class XuiV3ApiTokenCreated : XuiV3ApiTokenInfo
{
    [JsonProperty("token")]
    public string Token { get; set; }
}
