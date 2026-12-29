namespace Adminbot.Persistence.PostgreSql.Rows;

/// <summary>Durable Telegram inbox. Sequence orders admitted work; update IDs deduplicate within a bot only.</summary>
/// <remarks>Storage only: users.db/TelegramUpdateInbox to app.telegram_update_inbox. Keep this row inside Persistence.</remarks>
internal sealed class TelegramUpdateInboxEntryRow
{
    /// <summary>Sequence in the telegram_update_inbox primary key.</summary>
    public long Sequence { get; set; }
    /// <summary>Required runtime bot identity, independent of user id and excluding credentials.</summary>
    public required string BotId { get; set; }
    /// <summary>Telegram update id, unique within this bot.</summary>
    public int UpdateId { get; set; }
    /// <summary>Telegram actor id, or zero for the bot-scoped no-actor fallback lane.</summary>
    public long TelegramUserId { get; set; }
    /// <summary>Telegram update type label for payload-free diagnostics.</summary>
    public string? UpdateType { get; set; }
    /// <summary>Payload preserved verbatim; keep out of diagnostics.</summary>
    public string? Payload { get; set; }
    /// <summary>Execution state: queued, running, completed, completed_with_error, or completed_with_review.</summary>
    public required string Status { get; set; }
    /// <summary>Accepted at as a UTC instant with exact .NET ticks.</summary>
    public DateTime AcceptedAtUtc { get; set; }
    /// <summary>Started at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? StartedAtUtc { get; set; }
    /// <summary>Completed at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? CompletedAtUtc { get; set; }
    /// <summary>Coarse failure classification only; never an exception message or customer payload.</summary>
    public string? FailureCode { get; set; }
    /// <summary>Restricted review-N numeric ticket reference; never arbitrary operator text.</summary>
    public string? ReviewReference { get; set; }
    /// <summary>Reviewed at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? ReviewedAtUtc { get; set; }
    /// <summary>Authenticated super-admin Telegram id that explicitly reviewed this row; null until reviewed.</summary>
    public long? ReviewedByTelegramUserId { get; set; }
}

/// <summary>Endpoint control state for a specific bot identity. Revision fences concurrent updates.</summary>
/// <remarks>Storage only: users.db/TelegramEndpointStates to app.telegram_endpoint_states. Keep this row inside Persistence.</remarks>
internal sealed class TelegramEndpointStateRow
{
    /// <summary>Exact internal registry identifier, at most 64 characters.</summary>
    public required string BotId { get; set; }
    /// <summary>Positive numeric BotFather identity; token rotation does not change this key.</summary>
    public long TelegramBotId { get; set; }
    /// <summary>Operator-selected destination or a new tenant's Local-first preference, preserved during automatic fallback.</summary>
    public int DesiredEndpoint { get; set; }
    /// <summary>Last activated endpoint; not proof that ordinary admissions are currently open.</summary>
    public int EffectiveEndpoint { get; set; }
    /// <summary>Durable control protocol phase.</summary>
    public int MigrationState { get; set; }
    /// <summary>Monotonic route generation; ordinary requests must retain their admission generation.</summary>
    public long Generation { get; set; } = 1;
    /// <summary>CAS version incremented by every durable state save.</summary>
    public long Revision { get; set; }
    /// <summary>Operator-control version; health-only writes do not invalidate confirmation panels.</summary>
    public long ControlRevision { get; set; }
    /// <summary>Whether Local outages may request automatic Cloud fallback.</summary>
    public bool AutoFailoverEnabled { get; set; } = true;
    /// <summary>Last successful health at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? LastSuccessfulHealthAtUtc { get; set; }
    /// <summary>Last health check at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? LastHealthCheckAtUtc { get; set; }
    /// <summary>Last failure at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? LastFailureAtUtc { get; set; }
    /// <summary>Closed safe failure category; never provider descriptions or exception messages.</summary>
    public string? LastFailureCategory { get; set; }
    /// <summary>Last migration at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? LastMigrationAtUtc { get; set; }
    /// <summary>Cloud reuse eligible at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? CloudReuseEligibleAtUtc { get; set; }
    /// <summary>Consecutive relevant health failures.</summary>
    public int ConsecutiveFailures { get; set; }
    /// <summary>Consecutive relevant health successes.</summary>
    public int ConsecutiveSuccesses { get; set; }
    /// <summary>Secret-free 32-hex migration operation identity.</summary>
    public string? OperationId { get; set; }
    /// <summary>Global superadmin Telegram user id, or null for automatic operations.</summary>
    public long? ActorTelegramUserId { get; set; }
    /// <summary>Trigger from TelegramEndpointStates.Trigger.</summary>
    public string? Trigger { get; set; }
    /// <summary>Migration started at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? MigrationStartedAtUtc { get; set; }
    /// <summary>Logout attempted at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? LogoutAttemptedAtUtc { get; set; }
    /// <summary>Endpoint whose session cleanup was attempted.</summary>
    public int? LogoutEndpoint { get; set; }
    /// <summary>Logout acknowledged at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? LogoutAcknowledgedAtUtc { get; set; }
    /// <summary>Next attempt at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? NextAttemptAtUtc { get; set; }
    /// <summary>Number of safe bounded recovery attempts.</summary>
    public int RecoveryAttempts { get; set; }
    /// <summary>Secret-free 32-hex identity of the current Local outage.</summary>
    public string? OutageId { get; set; }
    /// <summary>Last outage notified at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? LastOutageNotifiedAtUtc { get; set; }
}

/// <summary>Historical endpoint transition for an internal route and numeric Telegram bot identity.</summary>
/// <remarks>Storage only: users.db/TelegramEndpointHistory to app.telegram_endpoint_history. Keep this row inside Persistence.</remarks>
internal sealed class TelegramEndpointHistoryRow
{
    /// <summary>Database-generated increasing receipt identity.</summary>
    public long Id { get; set; }
    /// <summary>Exact internal bot identifier.</summary>
    public required string BotId { get; set; }
    /// <summary>Immutable numeric BotFather identity.</summary>
    public long TelegramBotId { get; set; }
    /// <summary>Optional migration operation identity.</summary>
    public string? OperationId { get; set; }
    /// <summary>Optional global operator Telegram user id.</summary>
    public long? ActorTelegramUserId { get; set; }
    /// <summary>Desired endpoint before the transition.</summary>
    public int FromDesiredEndpoint { get; set; }
    /// <summary>Desired endpoint after the transition.</summary>
    public int ToDesiredEndpoint { get; set; }
    /// <summary>Effective endpoint before the transition.</summary>
    public int FromEffectiveEndpoint { get; set; }
    /// <summary>Effective endpoint after the transition.</summary>
    public int ToEffectiveEndpoint { get; set; }
    /// <summary>Durable migration phase after the transition.</summary>
    public int MigrationState { get; set; }
    /// <summary>Closed internal transition reason; never an HTTP body or exception message.</summary>
    public required string Reason { get; set; }
    /// <summary>Closed migration-state name for successful/requested transitions, or the validated secret-free failure category for failed/refused/uncertain/admission/safe-retry receipts. Legacy state-only outcomes have no inferred precise failure stage.</summary>
    public required string Outcome { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Committed state CAS revision.</summary>
    public long Revision { get; set; }
}

/// <summary>Endpoint incident delivery claim. A send in progress is separate from migration success.</summary>
/// <remarks>Storage only: users.db/TelegramEndpointAlerts to app.telegram_endpoint_alerts. Keep this row inside Persistence.</remarks>
internal sealed class TelegramEndpointAlertRow
{
    /// <summary>Database-generated notification identity.</summary>
    public long Id { get; set; }
    /// <summary>Stable bot/identity/incident/category deduplication identity.</summary>
    public required string IncidentKey { get; set; }
    /// <summary>Exact internal bot identifier affected by the incident.</summary>
    public required string BotId { get; set; }
    /// <summary>BotFather identity affected by the incident.</summary>
    public long TelegramBotId { get; set; }
    /// <summary>Destination chat id from TelegramEndpointAlerts.DestinationChatId.</summary>
    public long? DestinationChatId { get; set; }
    /// <summary>Closed safe notification category.</summary>
    public required string Category { get; set; }
    /// <summary>Incident migration phase, frozen at creation.</summary>
    public int MigrationState { get; set; }
    /// <summary>Incident desired endpoint.</summary>
    public int DesiredEndpoint { get; set; }
    /// <summary>Incident effective endpoint.</summary>
    public int EffectiveEndpoint { get; set; }
    /// <summary>Incident route generation.</summary>
    public long Generation { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Current durable delivery phase.</summary>
    public int Status { get; set; }
    /// <summary>32-hex exclusive worker claim, cleared only on terminal or safe retry transitions.</summary>
    public string? ClaimId { get; set; }
    /// <summary>UTC lease deadline at tick precision. Expiry alone does not authorize replay.</summary>
    public DateTime? LeaseUntilUtc { get; set; }
    /// <summary>Send started at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? SendStartedAtUtc { get; set; }
    /// <summary>Send deadline at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? SendDeadlineAtUtc { get; set; }
    /// <summary>Count of budgeted claims; missing sender/channel prerequisites refund their pre-send claim.</summary>
    public int Attempts { get; set; }
    /// <summary>Next attempt at as a UTC instant with exact .NET ticks.</summary>
    public DateTime NextAttemptAtUtc { get; set; }
    /// <summary>Closed diagnostic category; raw errors are never persisted.</summary>
    public string? ErrorCategory { get; set; }
    /// <summary>Delivered at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? DeliveredAtUtc { get; set; }
}

/// <summary>Durable incident deduplication key that can outlive the corresponding endpoint alert.</summary>
/// <remarks>Storage only: users.db/TelegramEndpointAlertReceipts to app.telegram_endpoint_alert_receipts. Keep this row inside Persistence.</remarks>
internal sealed class TelegramEndpointAlertReceiptRow
{
    /// <summary>Stable affected-bot identity, incident, and category key.</summary>
    public required string IncidentKey { get; set; }
}
