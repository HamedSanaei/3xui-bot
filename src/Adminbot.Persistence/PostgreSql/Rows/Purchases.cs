namespace Adminbot.Persistence.PostgreSql.Rows;

/// <summary>Daily grant for a colleague. Keep paid fallback evidence distinct from the free reservation.</summary>
/// <remarks>Storage only: users.db/ColleagueTrialGrants to app.colleague_trial_grants. Keep this row inside Persistence.</remarks>
internal sealed class ColleagueTrialGrantRow
{
    /// <summary>Id in the colleague_trial_grants primary key.</summary>
    public required string Id { get; set; }
    /// <summary>Positive global Telegram sender id sharing one daily cap across every owned bot and trial service.</summary>
    public long TelegramUserId { get; set; }
    /// <summary>Internal originating owned-bot runtime id; neither a Telegram bot id nor a tenant quota boundary.</summary>
    public required string BotId { get; set; }
    /// <summary>Service key from ColleagueTrialGrants.ServiceKey.</summary>
    public required string ServiceKey { get; set; }
    /// <summary>Globally unique credential-free delivery identity including bot/chat/message or durable inbox event.</summary>
    public required string DeliveryRequestKey { get; set; }
    /// <summary>Stable business key retained across attempts and process restarts.</summary>
    public required string OperationKey { get; set; }
    /// <summary>Tehran calendar day at midnight; no time-zone conversion.</summary>
    public DateTime GrantDateIran { get; set; }
    /// <summary>Free creation started from ColleagueTrialGrants.FreeCreationStarted.</summary>
    public bool FreeCreationStarted { get; set; }
    /// <summary>Quota lifecycle; Reserved, Uncertain and Consumed occupy capacity, while Released and Denied do not.</summary>
    public int State { get; set; }
    /// <summary>Paid quote in whole Iranian toman; preserve the recorded sign.</summary>
    public long? PaidQuoteToman { get; set; }
    /// <summary>Paid creation state from ColleagueTrialGrants.PaidCreationState.</summary>
    public int PaidCreationState { get; set; }
    /// <summary>Paid refund recorded at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? PaidRefundRecordedAtUtc { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime UpdatedAtUtc { get; set; }
    /// <summary>Consumed at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ConsumedAtUtc { get; set; }
    /// <summary>Released at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ReleasedAtUtc { get; set; }
}

/// <summary>Frozen creation attempt. Preserve prior authorization and panel evidence without replay.</summary>
/// <remarks>Storage only: users.db/XuiV3CreationOperations to app.xui_creation_operations. Keep this row inside Persistence.</remarks>
internal sealed class XuiV3CreationOperationRow
{
    /// <summary>Stable purchase/order and account-index key; immutable and globally unique.</summary>
    public required string OperationKey { get; set; }
    /// <summary>Credential-free hash of the panel endpoint; prevents cross-panel reuse.</summary>
    public string? PanelKey { get; set; }
    /// <summary>Telegram account owner, globally identified.</summary>
    public long TelegramUserId { get; set; }
    /// <summary>Private immutable client payload, persisted before the first POST.</summary>
    public string? ClientJson { get; set; }
    /// <summary>Immutable ordered inbound ids supplied to the only permitted creation attempt.</summary>
    public string? InboundIdsJson { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Applied at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? AppliedAtUtc { get; set; }
    /// <summary>Immutable quota, duration, IP-limit and flow inputs; excludes generated identities and timestamps.</summary>
    public string? BusinessParametersJson { get; set; }
    /// <summary>Optional provenance in the prunable update inbox, not an idempotency key.</summary>
    public long? InboxSequence { get; set; }
    /// <summary>Durable mutation outcome; historical unknown attempts migrate to Ambiguous.</summary>
    public int Outcome { get; set; }
    /// <summary>Post started at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? PostStartedAtUtc { get; set; }
    /// <summary>Authorized by key from XuiV3CreationOperations.AuthorizedByKey.</summary>
    public string? AuthorizedByKey { get; set; }
    /// <summary>Verified panel uuid preserved verbatim; keep out of diagnostics.</summary>
    public string? VerifiedPanelUuid { get; set; }
}
