namespace Adminbot.Persistence.PostgreSql.Rows;

/// <summary>Owned bot or tenant store. Preserve its owner, Telegram identity and scoped settings; never expose credentials.</summary>
/// <remarks>Storage only: users.db/BotInstances to app.bot_instances. Keep this row inside Persistence.</remarks>
internal sealed class BotInstanceRow
{
    /// <summary>Id in the bot_instances primary key.</summary>
    public required string Id { get; set; }
    /// <summary>Username from BotInstances.Username.</summary>
    public string? Username { get; set; }
    /// <summary>Brand name from BotInstances.BrandName.</summary>
    public string? BrandName { get; set; }
    /// <summary>Type from BotInstances.Type.</summary>
    public string? Type { get; set; }
    /// <summary>Is default from BotInstances.IsDefault.</summary>
    public bool IsDefault { get; set; }
    /// <summary>Enabled from BotInstances.Enabled.</summary>
    public bool Enabled { get; set; }
    /// <summary>Telegram identity of the store owner at the recorded operation.</summary>
    public long? OwnerTelegramUserId { get; set; }
    /// <summary>Channel ids json preserved verbatim; keep out of diagnostics.</summary>
    public string? ChannelIdsJson { get; set; }
    /// <summary>Support account from BotInstances.SupportAccount.</summary>
    public string? SupportAccount { get; set; }
    /// <summary>Logger channel from BotInstances.LoggerChannel.</summary>
    public string? LoggerChannel { get; set; }
    /// <summary>Backup channel from BotInstances.BackupChannel.</summary>
    public string? BackupChannel { get; set; }
    /// <summary>Ios tutorial json preserved verbatim; keep out of diagnostics.</summary>
    public string? IosTutorialJson { get; set; }
    /// <summary>Android tutorial json preserved verbatim; keep out of diagnostics.</summary>
    public string? AndroidTutorialJson { get; set; }
    /// <summary>Windows tutorial json preserved verbatim; keep out of diagnostics.</summary>
    public string? WindowsTutorialJson { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? UpdatedAtUtc { get; set; }
    /// <summary>Private bot credential. Never expose in diagnostics or delivery payloads.</summary>
    public string? Token { get; set; }
    /// <summary>Tenant price markup percent from BotInstances.TenantPriceMarkupPercent.</summary>
    public int TenantPriceMarkupPercent { get; set; }
    /// <summary>Tenant welcome text from BotInstances.TenantWelcomeText.</summary>
    public string? TenantWelcomeText { get; set; }
    /// <summary>Tenant mandatory join enabled from BotInstances.TenantMandatoryJoinEnabled.</summary>
    public bool TenantMandatoryJoinEnabled { get; set; }
    /// <summary>Tenant channel ids json preserved verbatim; keep out of diagnostics.</summary>
    public string? TenantChannelIdsJson { get; set; }
    /// <summary>Tenant card payment enabled from BotInstances.TenantCardPaymentEnabled.</summary>
    public bool TenantCardPaymentEnabled { get; set; }
    /// <summary>Tenant card number preserved verbatim; keep out of diagnostics.</summary>
    public string? TenantCardNumber { get; set; }
    /// <summary>Tenant card holder name from BotInstances.TenantCardHolderName.</summary>
    public string? TenantCardHolderName { get; set; }
    /// <summary>Tenant hoosh pay enabled from BotInstances.TenantHooshPayEnabled.</summary>
    public bool TenantHooshPayEnabled { get; set; } = true;
    /// <summary>Tenant now payments enabled from BotInstances.TenantNowPaymentsEnabled.</summary>
    public bool TenantNowPaymentsEnabled { get; set; } = true;
    /// <summary>Tenant tutorials json preserved verbatim; keep out of diagnostics.</summary>
    public string? TenantTutorialsJson { get; set; }
    /// <summary>Tenant-scoped preference for the Tetraminator gateway; the global configuration remains the final gate.</summary>
    public bool TenantTetraminatorEnabled { get; set; } = true;
    /// <summary>Tenant-scoped preference for UniquePay; the live global switch remains the final invoice-creation gate.</summary>
    public bool TenantUniquePayEnabled { get; set; } = true;
    /// <summary>Numeric Telegram bot identity, distinct from the internal route.</summary>
    public long? TelegramBotId { get; set; }
    /// <summary>Original add-button nonce; retained on reset so Telegram redelivery cannot allocate another store.</summary>
    public string? TenantCreationKey { get; set; }
    /// <summary>Tenant store number from BotInstances.TenantStoreNumber.</summary>
    public int? TenantStoreNumber { get; set; }
    /// <summary>Tenant atlas pay enabled from BotInstances.TenantAtlasPayEnabled.</summary>
    public bool TenantAtlasPayEnabled { get; set; } = true;
    /// <summary>Tenant owner notification bot id from BotInstances.TenantOwnerNotificationBotId.</summary>
    public string? TenantOwnerNotificationBotId { get; set; }
    /// <summary>Tenant premium ui enabled from BotInstances.TenantPremiumUiEnabled.</summary>
    public bool TenantPremiumUiEnabled { get; set; }
    /// <summary>Tenant customer wallet approved at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? TenantCustomerWalletApprovedAtUtc { get; set; }
    /// <summary>Exact BotFather numeric bot identity approved; mismatches fail closed even during concurrent identity replacement.</summary>
    public long? TenantCustomerWalletApprovedBotId { get; set; }
    /// <summary>Configured super administrator's Telegram user id that granted this permission.</summary>
    public long? TenantCustomerWalletApprovedByTelegramUserId { get; set; }
    /// <summary>Exact global owner Telegram id approved; reassignment requires fresh approval.</summary>
    public long? TenantCustomerWalletApprovedOwnerId { get; set; }
    /// <summary>Tenant customer wallet enabled from BotInstances.TenantCustomerWalletEnabled.</summary>
    public bool TenantCustomerWalletEnabled { get; set; }
    /// <summary>Tenant customer wallet owner enabled from BotInstances.TenantCustomerWalletOwnerEnabled.</summary>
    public bool TenantCustomerWalletOwnerEnabled { get; set; }
    /// <summary>Tenant pricing mode from BotInstances.TenantPricingMode.</summary>
    public required string TenantPricingMode { get; set; }
    /// <summary>Tenant normal price per gb in whole Iranian toman; preserve the recorded sign.</summary>
    public long? TenantNormalPricePerGbToman { get; set; }
    /// <summary>Tenant normal price per day in whole Iranian toman; preserve the recorded sign.</summary>
    public long? TenantNormalPricePerDayToman { get; set; }
    /// <summary>Tenant national price per gb in whole Iranian toman; preserve the recorded sign.</summary>
    public long? TenantNationalPricePerGbToman { get; set; }
    /// <summary>Tenant unlimited plan prices json preserved verbatim; keep out of diagnostics.</summary>
    public string? TenantUnlimitedPlanPricesJson { get; set; }
    /// <summary>Tenant public channel posts enabled from BotInstances.TenantPublicChannelPostsEnabled.</summary>
    public bool TenantPublicChannelPostsEnabled { get; set; } = true;
}

/// <summary>Conversation snapshot isolated by internal bot and Telegram sender, not by mutable username.</summary>
/// <remarks>Storage only: users.db/BotUserStates to app.bot_user_states. Keep this row inside Persistence.</remarks>
internal sealed class BotUserStateRow
{
    /// <summary>Internal routing key of the originating bot, not the Telegram bot number.</summary>
    public required string BotId { get; set; }
    /// <summary>Numeric Telegram user identity; bot and store permissions require separate checks.</summary>
    public long TelegramUserId { get; set; }
    /// <summary>Selected country from BotUserStates.SelectedCountry.</summary>
    public string? SelectedCountry { get; set; }
    /// <summary>Selected period from BotUserStates.SelectedPeriod.</summary>
    public string? SelectedPeriod { get; set; }
    /// <summary>Type from BotUserStates.Type.</summary>
    public string? Type { get; set; }
    /// <summary>Flow from BotUserStates.Flow.</summary>
    public string? Flow { get; set; }
    /// <summary>Last step from BotUserStates.LastStep.</summary>
    public string? LastStep { get; set; }
    /// <summary>Unparsed conversation input, not a validated byte count.</summary>
    public string? TotalGbText { get; set; }
    /// <summary>Config link preserved verbatim; keep out of diagnostics.</summary>
    public string? ConfigLink { get; set; }
    /// <summary>Sub link preserved verbatim; keep out of diagnostics.</summary>
    public string? SubLink { get; set; }
    /// <summary>Email preserved verbatim; keep out of diagnostics.</summary>
    public string? Email { get; set; }
    /// <summary>Legacy text draft preserved independently of any calculated numeric price.</summary>
    public string? ConfigPriceText { get; set; }
    /// <summary>Last free acc as a legacy wall clock without an assumed offset.</summary>
    public DateTime LastFreeAcc { get; set; }
    /// <summary>Payment method from BotUserStates.PaymentMethod.</summary>
    public string? PaymentMethod { get; set; }
    /// <summary>Account counter from BotUserStates.AccountCounter.</summary>
    public int AccountCounter { get; set; }
    /// <summary>Pending account count from BotUserStates.PendingAccountCount.</summary>
    public int PendingAccountCount { get; set; }
    /// <summary>Pending user comment preserved verbatim; keep out of diagnostics.</summary>
    public string? PendingUserComment { get; set; }
    /// <summary>Last free national acc as a legacy wall clock without an assumed offset.</summary>
    public DateTime LastFreeNationalAcc { get; set; }
    /// <summary>Last free normal acc as a legacy wall clock without an assumed offset.</summary>
    public DateTime LastFreeNormalAcc { get; set; }
    /// <summary>Created at as a UTC instant with exact .NET ticks.</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>Updated at as a UTC instant with exact .NET ticks.</summary>
    public DateTime? UpdatedAtUtc { get; set; }
    /// <summary>Private renewal identity lock; never use as proof of account ownership.</summary>
    public string? RenewTargetUuid { get; set; }
    /// <summary>Renewal session id from BotUserStates.RenewalSessionId.</summary>
    public string? RenewalSessionId { get; set; }
    /// <summary>Renewal service resolution mode from BotUserStates.RenewalServiceResolutionMode.</summary>
    public string? RenewalServiceResolutionMode { get; set; }
    /// <summary>Owned purchase session id scoped by BotId and TelegramUserId; cleared with transient conversation state.</summary>
    public string? PurchaseSessionId { get; set; }
    /// <summary>Owner store id from BotUserStates.OwnerStoreId.</summary>
    public string? OwnerStoreId { get; set; }
    /// <summary>Pending receipt order db id from BotUserStates.PendingReceiptOrderDbId.</summary>
    public int? PendingReceiptOrderDbId { get; set; }
    /// <summary>Store-bound owner edit draft JSON, canceled when the bot-scoped conversation is cleared.</summary>
    public string? OwnerDiscountDraftJson { get; set; }
    /// <summary>Tenant renewal discount selection JSON, revalidated against live price before admission.</summary>
    public string? RenewalDiscountSelectionJson { get; set; }
    /// <summary>Purchase quote awaiting customer code input in this bot-scoped conversation.</summary>
    public int? PurchaseDiscountQuoteId { get; set; }
    /// <summary>Owner pricing draft json preserved verbatim; keep out of diagnostics.</summary>
    public string? OwnerPricingDraftJson { get; set; }
}

/// <summary>Independent legacy conversation data. Its numeric identifier is not the global profile key.</summary>
/// <remarks>Storage only: users.db/Users to app.legacy_user_states. Keep this row inside Persistence.</remarks>
internal sealed class LegacyUserStateRow
{
    /// <summary>Independent legacy identity. Do not correlate with the global profile by number.</summary>
    public long Id { get; set; }
    /// <summary>Selected country from Users.SelectedCountry.</summary>
    public string? SelectedCountry { get; set; }
    /// <summary>Selected period from Users.SelectedPeriod.</summary>
    public string? SelectedPeriod { get; set; }
    /// <summary>Type from Users.Type.</summary>
    public string? Type { get; set; }
    /// <summary>Flow from Users.Flow.</summary>
    public string? Flow { get; set; }
    /// <summary>Last step from Users.LastStep.</summary>
    public string? LastStep { get; set; }
    /// <summary>Unparsed conversation input, not a validated byte count.</summary>
    public string? TotalGbText { get; set; }
    /// <summary>Config link preserved verbatim; keep out of diagnostics.</summary>
    public string? ConfigLink { get; set; }
    /// <summary>Sub link preserved verbatim; keep out of diagnostics.</summary>
    public string? SubLink { get; set; }
    /// <summary>Email preserved verbatim; keep out of diagnostics.</summary>
    public string? Email { get; set; }
    /// <summary>Legacy text draft preserved independently of any calculated numeric price.</summary>
    public string? ConfigPriceText { get; set; }
    /// <summary>Config price from Users.ConfigPrice.</summary>
    public long ConfigPrice { get; set; }
    /// <summary>Last free acc as a legacy wall clock without an assumed offset.</summary>
    public DateTime LastFreeAcc { get; set; }
    /// <summary>Payment method from Users.PaymentMethod.</summary>
    public string? PaymentMethod { get; set; }
    /// <summary>Account counter from Users.AccountCounter.</summary>
    public int AccountCounter { get; set; }
    /// <summary>Pending account count from Users.PendingAccountCount.</summary>
    public int PendingAccountCount { get; set; }
    /// <summary>Pending user comment preserved verbatim; keep out of diagnostics.</summary>
    public string? PendingUserComment { get; set; }
    /// <summary>Last free national acc as a legacy wall clock without an assumed offset.</summary>
    public DateTime LastFreeNationalAcc { get; set; }
    /// <summary>Last free normal acc as a legacy wall clock without an assumed offset.</summary>
    public DateTime LastFreeNormalAcc { get; set; }
    /// <summary>Purchase session id from Users.PurchaseSessionId.</summary>
    public string? PurchaseSessionId { get; set; }
}

/// <summary>Private session cookie with original offset. Not a user identity or a reusable authorization decision.</summary>
/// <remarks>Storage only: users.db/Cookies to app.cookies. Keep this row inside Persistence.</remarks>
internal sealed class CookieDataRow
{
    /// <summary>Id in the cookies primary key.</summary>
    public Guid Id { get; set; }
    /// <summary>Url preserved verbatim; keep out of diagnostics.</summary>
    public string? Url { get; set; }
    /// <summary>Session cookie preserved verbatim; keep out of diagnostics.</summary>
    public string? SessionCookie { get; set; }
    /// <summary>Expiration with the original UTC offset and full tick precision.</summary>
    public DateTimeOffset ExpirationDate { get; set; }
}

/// <summary>One release announcement decision per internal bot, recipient and commercial version.</summary>
/// <remarks>Storage only: users.db/ReleaseNoticeReceipts to app.release_notice_receipts. Keep this row inside Persistence.</remarks>
internal sealed class ReleaseNoticeReceiptRow
{
    /// <summary>Stable internal owned or tenant bot key from the authenticated update context, not a token.</summary>
    public required string BotId { get; set; }
    /// <summary>Positive Telegram sender id, scoped by BotId; not an order or tenant-owner id.</summary>
    public long TelegramUserId { get; set; }
    /// <summary>Fixed-width sortable release key; neither SHA nor CI attempt participates in deduplication.</summary>
    public required string VersionKey { get; set; }
    /// <summary>Uncertain before send; delivered on success, rejected on definite refusal, silent for no relevant news.</summary>
    public required string Status { get; set; }
}
