using Adminbot.Domain.Renewals;
using Adminbot.Domain;
using Newtonsoft.Json;

/// <summary>
/// Calculates replacement payloads for XUI v3 account renewals while preserving the client's identity,
/// ownership, access limits, protocol fields, and metadata.
/// </summary>
/// <remarks>
/// Metered and unlimited services share this policy so owned bots, tenant storefronts, and super-admin flows
/// apply identical traffic and expiry rules. Unlimited renewals add the selected plan's exact traffic and days
/// while an account is active. Once expired, they reset traffic and restart the selected duration from the first
/// connection by writing a negative expiry duration.
/// </remarks>
public static class XuiV3RenewalPolicy
{
    private const long BytesPerGb = 1024L * 1024L * 1024L;

    /// <summary>
    /// Calculates a customer or tenant renewal from a fully resolved service-plan selection.
    /// </summary>
    /// <param name="client">
    /// Current XUI v3 client read from the panel. The value is required and may have a null traffic object;
    /// identity fields and panel-specific extension data are preserved in the resulting payload.
    /// </param>
    /// <param name="resolved">
    /// Purchase-service result containing the exact renewal traffic in bytes, duration in days, price in toman,
    /// service type, and selected plan. The value must come from <see cref="XuiV3PurchaseService.ResolvePurchase"/>.
    /// </param>
    /// <param name="action">
    /// Audit action stored in client metadata, such as <c>user-renew</c> or <c>tenant-renew</c>. It must not
    /// contain secrets and may be shown in administrative diagnostics.
    /// </param>
    /// <param name="actorTelegramUserId">
    /// Numeric Telegram user id of the customer or administrator initiating the renewal. Pass zero only when the
    /// actor is unknown; the existing account owner is then used for metadata where possible.
    /// </param>
    /// <param name="allowActorAsOwnerFallback">
    /// <c>true</c> to retain legacy behavior that assigns the actor when the client has no owner metadata;
    /// <c>false</c> for every renewal protected by an exact email-plus-UUID target lock so paying for an ownerless
    /// account cannot transfer ownership to the payer and existing panel/metadata owner fields remain unchanged.
    /// </param>
    /// <returns>
    /// A detached renewal calculation containing the complete XUI replacement payload, reset requirement,
    /// exact traffic added, final quota, expiry, and duration. The caller must send the payload to the panel and
    /// invoke the traffic-reset API when <see cref="XuiV3RenewalCalculation.ShouldResetTraffic"/> is true.
    /// </returns>
    /// <remarks>
    /// This method does not call XUI, reset traffic, charge a wallet, or persist a database record. For unlimited
    /// accounts it never derives a new quota from the final duration; it uses the selected plan's exact traffic.
    /// </remarks>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="client"/> or <paramref name="resolved"/> is null.
    /// </exception>
    /// <example>
    /// <code>
    /// var renewal = XuiV3RenewalPolicy.Calculate(client, resolved, "user-renew", telegramUserId);
    /// var response = await ApiServicev3.UpdateClientAsync(
    ///     serverInfo, configuration, client.Email, renewal.Payload, cancellationToken);
    /// </code>
    /// </example>
    public static XuiV3RenewalCalculation Calculate(
        XuiV3Client client,
        XuiV3ResolvedPurchase resolved,
        string action,
        long actorTelegramUserId = 0,
        bool allowActorAsOwnerFallback = true)
    {
        if (client == null)
            throw new ArgumentNullException(nameof(client));
        if (resolved == null)
            throw new ArgumentNullException(nameof(resolved));

        return CalculateCore(
            client,
            resolved.Service,
            resolved.IsUnlimited,
            resolved.TrafficGb,
            resolved.TrafficBytes > 0 ? resolved.TrafficBytes : GbToBytes(resolved.TrafficGb),
            resolved.DurationDays,
            resolved.LimitIp,
            resolved.PriceToman,
            resolved.IsUnlimited ? resolved.UnlimitedPlan?.Key : resolved.Duration?.Key,
            resolved.IsUnlimited ? resolved.UnlimitedPlan?.DisplayName : resolved.Duration?.DisplayName,
            action,
            actorTelegramUserId,
            allowActorAsOwnerFallback);
    }

    /// <summary>
    /// Calculates a super-admin renewal from explicitly entered traffic and day values.
    /// </summary>
    /// <param name="client">
    /// Current XUI v3 client read from the panel. The value is required; UUID, password, subId, Telegram owner,
    /// IP limit, protocol fields, and extension data are preserved in the returned payload.
    /// </param>
    /// <param name="service">
    /// Service definition resolved for the target account. Its kind determines whether unlimited or metered
    /// renewal rules apply. A null value is tolerated for legacy metered accounts but cannot mark an account unlimited.
    /// </param>
    /// <param name="addTrafficGb">
    /// Exact traffic to add in binary gigabytes. Negative values are normalized to zero. For expired accounts this
    /// becomes the new total quota after traffic counters are reset.
    /// </param>
    /// <param name="addDays">
    /// Exact duration to add in days. Negative values are normalized to zero. For expired unlimited accounts this
    /// becomes a first-connection duration rather than being added to the expired timestamp.
    /// </param>
    /// <param name="action">
    /// Audit action written to the client's JSON metadata. It must not contain credentials or payment secrets.
    /// </param>
    /// <param name="actorTelegramUserId">
    /// Numeric Telegram id of the super-admin performing the renewal. It is recorded for audit but does not replace
    /// the account owner's Telegram id.
    /// </param>
    /// <returns>
    /// A detached calculation and replacement payload. The caller remains responsible for updating XUI and resetting
    /// counters when requested by <see cref="XuiV3RenewalCalculation.ShouldResetTraffic"/>.
    /// </returns>
    /// <remarks>
    /// No wallet is charged by this method. It applies the same active-versus-expired unlimited policy used by customer
    /// and tenant renewals so admin actions cannot produce a different quota or expiry shape.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="client"/> is null.</exception>
    /// <example>
    /// <code>
    /// var renewal = XuiV3RenewalPolicy.CalculateAdmin(
    ///     client, service, addTrafficGb: 100, addDays: 31, action: "admin-renew", actorTelegramUserId);
    /// if (renewal.ShouldResetTraffic)
    ///     await ApiServicev3.ResetClientTrafficAsync(serverInfo, configuration, client.Email, cancellationToken);
    /// </code>
    /// </example>
    public static XuiV3RenewalCalculation CalculateAdmin(
        XuiV3Client client,
        XuiV3ServiceDefinition service,
        int addTrafficGb,
        int addDays,
        string action,
        long actorTelegramUserId = 0)
    {
        if (client == null)
            throw new ArgumentNullException(nameof(client));

        return CalculateCore(
            client,
            service,
            service?.IsUnlimited == true,
            Math.Max(0, addTrafficGb),
            GbToBytes(Math.Max(0, addTrafficGb)),
            Math.Max(0, addDays),
            client.LimitIp,
            0,
            null,
            null,
            action,
            actorTelegramUserId,
            allowActorAsOwnerFallback: true);
    }

    /// <summary>
    /// Applies the shared renewal arithmetic and assembles the complete replacement client payload.
    /// </summary>
    /// <param name="client">Current panel client whose identity and settings must be preserved.</param>
    /// <param name="service">Resolved service definition used to refresh service metadata.</param>
    /// <param name="isUnlimited">Whether unlimited renewal rules apply to this account.</param>
    /// <param name="renewedTrafficGb">Exact traffic selected for this renewal in binary gigabytes.</param>
    /// <param name="renewedTrafficBytes">Exact traffic selected for this renewal in bytes.</param>
    /// <param name="addedDurationDays">Exact plan duration added by this renewal in days.</param>
    /// <param name="fallbackLimitIp">Plan IP limit used only when metadata lacks a value; the panel limit is preserved.</param>
    /// <param name="priceToman">Price paid for this renewal in Iranian toman, stored for audit metadata.</param>
    /// <param name="planKey">Selected plan key, or null for an admin-entered renewal without a catalog plan.</param>
    /// <param name="planName">Selected plan display name, or null when no catalog plan was selected.</param>
    /// <param name="action">Audit action stored in the client's metadata.</param>
    /// <param name="actorTelegramUserId">Numeric Telegram id of the actor performing the renewal.</param>
    /// <param name="allowActorAsOwnerFallback">
    /// Whether an actor may become the metadata owner only when the existing client has no owner identity.
    /// </param>
    /// <returns>
    /// The calculated payload and operational facts needed by XUI update, traffic reset, logging, website sync,
    /// and customer notification callers.
    /// </returns>
    /// <remarks>
    /// Active unlimited accounts receive direct addition: <c>TotalGB += renewedTrafficBytes</c>, and their current
    /// expiry representation is extended by the selected days. Expired unlimited accounts receive
    /// <c>TotalGB = renewedTrafficBytes</c>, negative first-connection expiry, and a required counter reset.
    /// No nearest-plan or duration-to-fair-usage interpretation occurs here.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Invalid duration, counters or panel date.</exception>
    /// <exception cref="OverflowException">The quota or duration would wrap. Do not submit a mutation.</exception>
    /// <example><code>var change = Calculate(client, selected, "customer-renew", payer, false);</code></example>
    private static XuiV3RenewalCalculation CalculateCore(
        XuiV3Client client,
        XuiV3ServiceDefinition service,
        bool isUnlimited,
        int renewedTrafficGb,
        long renewedTrafficBytes,
        int addedDurationDays,
        int fallbackLimitIp,
        long priceToman,
        string planKey,
        string planName,
        string action,
        long actorTelegramUserId,
        bool allowActorAsOwnerFallback)
    {
        var metadata = TryReadMetadata(client.Comment);
        var hadExistingMetadata = metadata != null;
        var ownerTelegramUserId = GetOwnerTelegramUserId(
            client,
            metadata,
            actorTelegramUserId,
            allowActorAsOwnerFallback);
        var currentTotalBytes = GetTotalBytes(client);
        var usedBytes = GetUsedBytes(client);
        var currentExpiryTime = GetExpiryTime(client);
        var now = DateTimeOffset.UtcNow;
        var target = RenewalTarget.Calculate(isUnlimited, currentTotalBytes, usedBytes, currentExpiryTime,
            renewedTrafficBytes, addedDurationDays, now);
        var remainingDays = target.RemainingDays;
        var isExpired = target.Expired;
        var shouldResetTraffic = target.Expired;
        var updatedTotalBytes = target.TotalBytes;
        var updatedExpiryTime = target.ExpiryTime;
        var targetAvailableBytes = target.AvailableBytes;
        var targetAvailableGb = isUnlimited ? BytesToRoundedGb(targetAvailableBytes) : renewedTrafficGb;
        var finalDurationDays = target.FinalDays;

        metadata ??= new XuiV3ClientMetadata
        {
            TelegramUserId = ownerTelegramUserId,
            ServiceKey = service?.Key ?? "unknown",
            ServiceName = service?.DisplayName ?? "unknown"
        };

        // A payer using an exact renewal target lock is an audit actor, not an owner. Preserve an existing metadata
        // owner independently from panel TgId; only legacy owner-based states retain the historical fallback repair.
        if (allowActorAsOwnerFallback || !hadExistingMetadata)
            metadata.TelegramUserId = ownerTelegramUserId;
        if (service != null)
        {
            metadata.ServiceKey = service.Key;
            metadata.ServiceName = service.DisplayName;
            metadata.ServiceKind = service.Kind;
        }

        if (!string.IsNullOrWhiteSpace(planKey))
            metadata.PlanKey = planKey;
        if (!string.IsNullOrWhiteSpace(planName))
            metadata.PlanName = planName;

        metadata.LimitIp = client.LimitIp > 0 ? client.LimitIp : fallbackLimitIp;
        metadata.PriceToman = priceToman > 0 ? priceToman : metadata.PriceToman;
        metadata.LastUpdatedByTelegramUserId = actorTelegramUserId > 0 ? actorTelegramUserId : ownerTelegramUserId;
        metadata.LastAction = action;
        metadata.LastRenewedAtUtc = now.UtcDateTime;
        metadata.DurationDays = finalDurationDays;
        metadata.TrafficBytes = updatedTotalBytes;
        metadata.TrafficGb = BytesToRoundedGb(metadata.TrafficBytes);
        metadata.Renewals ??= new List<XuiV3ClientRenewalRecord>();
        metadata.Renewals.Add(new XuiV3ClientRenewalRecord
        {
            ActorTelegramUserId = actorTelegramUserId > 0 ? actorTelegramUserId : ownerTelegramUserId,
            AddedTrafficGb = renewedTrafficGb,
            AddedDurationDays = addedDurationDays,
            TotalBytesAfter = updatedTotalBytes,
            ExpiryTimeAfter = updatedExpiryTime
        });

        var payload = CopyClientPayload(client);
        payload.TotalGB = updatedTotalBytes;
        payload.ExpiryTime = updatedExpiryTime;
        payload.TgId = allowActorAsOwnerFallback ? ownerTelegramUserId : client.TgId;
        payload.LimitIp = client.LimitIp;
        payload.Enable = true;
        payload.Comment = JsonConvert.SerializeObject(metadata, Formatting.None);

        return new XuiV3RenewalCalculation
        {
            Payload = payload,
            IsUnlimited = isUnlimited,
            IsExpiredBeforeRenew = isExpired,
            ShouldResetTraffic = shouldResetTraffic,
            CurrentTotalBytes = currentTotalBytes,
            UsedBytes = usedBytes,
            RenewedTrafficGb = renewedTrafficGb,
            RenewedTrafficBytes = renewedTrafficBytes,
            TargetAvailableTrafficGb = targetAvailableGb,
            TargetAvailableTrafficBytes = targetAvailableBytes,
            TotalBytesAfterRenew = updatedTotalBytes,
            CurrentExpiryTime = currentExpiryTime,
            UpdatedExpiryTime = updatedExpiryTime,
            RemainingDaysBeforeRenew = remainingDays,
            AddedDurationDays = addedDurationDays,
            FinalDurationDays = finalDurationDays
        };
    }

    private static XuiV3ClientPayload CopyClientPayload(XuiV3Client client)
    {
        return new XuiV3ClientPayload
        {
            Email = client.Email,
            Uuid = client.Uuid,
            Password = client.Password,
            TotalGB = GetTotalBytes(client),
            ExpiryTime = GetExpiryTime(client),
            TgId = client.TgId,
            LimitIp = client.LimitIp,
            Enable = client.Enable,
            SubId = client.SubId,
            Flow = client.Flow,
            Comment = client.Comment,
            Group = client.Group,
            Reverse = client.Reverse,
            Extra = client.Extra
        };
    }

    /// <summary>
    /// Resolves the account owner without allowing a target-locked renewal payer to take ownership of an ownerless client.
    /// </summary>
    /// <param name="client">Current panel client whose positive <c>TgId</c> has first priority.</param>
    /// <param name="metadata">Parsed account metadata whose owner is used when panel <c>TgId</c> is absent.</param>
    /// <param name="actorTelegramUserId">Numeric Telegram id of the renewal actor.</param>
    /// <param name="allowActorAsOwnerFallback">Whether the actor may fill a genuinely missing owner identity.</param>
    /// <returns>Existing owner id, allowed actor fallback, or zero when ownership must remain unknown.</returns>
    /// <remarks>This method performs no persistence and never changes the supplied client or metadata.</remarks>
    private static long GetOwnerTelegramUserId(
        XuiV3Client client,
        XuiV3ClientMetadata metadata,
        long actorTelegramUserId,
        bool allowActorAsOwnerFallback)
    {
        if (client?.TgId > 0)
            return client.TgId;

        if (metadata?.TelegramUserId > 0)
            return metadata.TelegramUserId;

        return allowActorAsOwnerFallback && actorTelegramUserId > 0 ? actorTelegramUserId : 0;
    }

    private static XuiV3ClientMetadata TryReadMetadata(string comment)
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

    private static long GetUsedBytes(XuiV3Client client)
    {
        if (client == null)
            return 0;

        return (client.Traffic?.Up ?? ReadLongExtra(client, "up")) +
               (client.Traffic?.Down ?? ReadLongExtra(client, "down"));
    }

    /// <summary>Resolves the panel quota consistently for freezing and comparing a renewal.</summary>
    /// <param name="client">Current panel DTO, optionally missing traffic information.</param>
    /// <returns>Quota in bytes from the client, traffic row or extension data; zero if absent.</returns>
    /// <remarks>No conversion to GiB occurs and the client is not modified.</remarks>
    internal static long GetTotalBytes(XuiV3Client client)
    {
        if (client == null)
            return 0;

        if (client.TotalGB > 0)
            return client.TotalGB;

        if (client.Traffic?.TotalGB > 0)
            return client.Traffic.TotalGB;

        if (client.Traffic?.Total > 0)
            return client.Traffic.Total;

        return ReadLongExtra(client, "totalGB");
    }

    /// <summary>Resolves signed expiry with the same precedence at admission and during delayed read-back.</summary>
    /// <param name="client">Panel client with optional traffic and extension values.</param>
    /// <returns>Milliseconds: positive Unix instant, negative first-use duration, or zero for no time limit.</returns>
    /// <remarks>Absence of a traffic row must not mask extension data.</remarks>
    internal static long GetExpiryTime(XuiV3Client client)
    {
        if (client == null)
            return 0;

        if (client.ExpiryTime != 0)
            return client.ExpiryTime;

        var trafficExpiryTime = client.Traffic?.ExpiryTime ?? 0;
        if (trafficExpiryTime != 0)
            return trafficExpiryTime;

        return ReadLongExtra(client, "expiryTime");
    }

    private static long ReadLongExtra(XuiV3Client client, string key)
    {
        if (client?.Extra == null || !client.Extra.TryGetValue(key, out var token) || token == null)
            return 0;

        try
        {
            return token.ToObject<long>();
        }
        catch
        {
            return 0;
        }
    }

    private static long GbToBytes(int gigabytes)
    {
        return Math.Max(0, gigabytes) * BytesPerGb;
    }

    private static int BytesToRoundedGb(long bytes)
    {
        if (bytes <= 0)
            return 0;

        return (int)Math.Ceiling(bytes / (double)BytesPerGb);
    }

}

/// <summary>
/// Describes the complete result of a renewal calculation before the payload is sent to XUI v3.
/// </summary>
/// <remarks>
/// This object is detached and has no database side effects. Callers use it to perform the panel update, decide
/// whether traffic counters must be reset, write audit logs, and build customer-facing renewal summaries.
/// </remarks>
public sealed class XuiV3RenewalCalculation
{
    /// <summary>Complete replacement payload that preserves the current XUI client identity and settings.</summary>
    public XuiV3ClientPayload Payload { get; set; }

    /// <summary>Indicates whether unlimited renewal arithmetic was applied.</summary>
    public bool IsUnlimited { get; set; }

    /// <summary>Indicates whether the account had already expired before this renewal was calculated.</summary>
    public bool IsExpiredBeforeRenew { get; set; }

    /// <summary>Indicates that traffic counters must be reset after a successful panel update.</summary>
    public bool ShouldResetTraffic { get; set; }

    /// <summary>Total quota in bytes before renewal, as reported by the panel.</summary>
    public long CurrentTotalBytes { get; set; }

    /// <summary>Uploaded plus downloaded bytes before renewal; missing panel counters are treated as zero.</summary>
    public long UsedBytes { get; set; }

    /// <summary>Exact traffic selected by the user or admin for this renewal in binary gigabytes.</summary>
    public int RenewedTrafficGb { get; set; }

    /// <summary>Exact traffic selected for this renewal in bytes.</summary>
    public long RenewedTrafficBytes { get; set; }

    /// <summary>Estimated usable quota after renewal in rounded-up binary gigabytes.</summary>
    public int TargetAvailableTrafficGb { get; set; }

    /// <summary>
    /// Estimated usable quota after renewal in bytes. For a reset it equals the selected traffic; otherwise it is
    /// the updated total quota minus already consumed traffic.
    /// </summary>
    public long TargetAvailableTrafficBytes { get; set; }

    /// <summary>Exact XUI total quota in bytes after direct addition or expired-account replacement.</summary>
    public long TotalBytesAfterRenew { get; set; }

    /// <summary>Panel expiry value before renewal, in milliseconds or negative first-connection duration.</summary>
    public long CurrentExpiryTime { get; set; }

    /// <summary>Panel expiry value after renewal, in milliseconds or negative first-connection duration.</summary>
    public long UpdatedExpiryTime { get; set; }

    /// <summary>Whole rounded-up days remaining before renewal; zero indicates no positive remaining duration.</summary>
    public int RemainingDaysBeforeRenew { get; set; }

    /// <summary>Exact duration added by the selected renewal plan in days.</summary>
    public int AddedDurationDays { get; set; }

    /// <summary>Rounded-up remaining duration after renewal in days.</summary>
    public int FinalDurationDays { get; set; }
}
