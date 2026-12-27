using System.Text.Json;
using System.Threading;
using Adminbot.Domain.Conversations;
using Telegram.Bot;

namespace Adminbot.Domain
{
    /// <summary>
    /// In-memory runtime configuration for one Telegram bot instance.
    /// Instances are loaded from configuration for owned brand bots and from users.db for tenant storefront bots.
    /// </summary>
    public class BotInstanceConfig
    {
        public string Id { get; set; }
        public string Username { get; set; }
        public string Token { get; set; }
        public string BrandName { get; set; }
        public List<string> ChannelIds { get; set; } = new();
        public string SupportAccount { get; set; }
        public string LoggerChannel { get; set; }
        public string BackupChannel { get; set; }
        public string[] IosTutorial { get; set; }
        public string[] AndroidTutorial { get; set; }
        public string[] WindowsTutorial { get; set; }
        public string Type { get; set; } = BotInstanceTypes.Owned;
        public bool IsDefault { get; set; }
        public bool Enabled { get; set; } = true;
        public long? OwnerTelegramUserId { get; set; }
        public int TenantPriceMarkupPercent { get; set; }
        /// <summary>Pricing scheme for this bot's tenant storefront; percent is the legacy default.</summary>
        /// <remarks>Manual rates apply only in manual mode; an unknown stored mode is invalid, not a request for public prices.</remarks>
        public string TenantPricingMode { get; set; } = TenantPricingModes.Percent;
        /// <summary>Optional normal-service sale price per GB in whole toman, scoped to this storefront.</summary>
        /// <remarks>Null means unconfigured; manual mode takes precedence over the percentage markup.</remarks>
        public long? TenantNormalPricePerGbToman { get; set; }
        /// <summary>Optional normal-service sale price per day in whole toman, scoped to this storefront.</summary>
        /// <remarks>Null means unconfigured; it is not a zero-priced day in manual mode.</remarks>
        public long? TenantNormalPricePerDayToman { get; set; }
        /// <summary>Optional national-service sale price per GB in whole toman, scoped to this storefront.</summary>
        /// <remarks>Null means unconfigured; it is not a zero-priced GB in manual mode.</remarks>
        public long? TenantNationalPricePerGbToman { get; set; }
        /// <summary>Optional storefront-specific fixed unlimited plan prices in whole toman as service-key/plan-key JSON.</summary>
        /// <remarks>Null means unconfigured. Nested exact catalog keys, not Telegram display names, identify plans; lookup is ordinal case-insensitive.</remarks>
        public string TenantUnlimitedPlanPricesJson { get; set; }
        public string TenantWelcomeText { get; set; }
        public bool TenantMandatoryJoinEnabled { get; set; }
        /// <summary>Allows platform super-admin posts in this active Tenant store's associated public channels.</summary>
        /// <remarks>New stores default enrolled. The exact storefront owner may opt out independently of other stores;
        /// resets and token changes preserve that choice. Ignored for Owned bots. This never authorizes private-customer
        /// delivery and is independent of customer forced-join enforcement.</remarks>
        public bool TenantPublicChannelPostsEnabled { get; set; } = true;
        public List<string> TenantChannelIds { get; set; } = new();
        public bool TenantCardPaymentEnabled { get; set; }
        public string TenantCardNumber { get; set; }
        public string TenantCardHolderName { get; set; }
        public bool TenantHooshPayEnabled { get; set; } = true;
        public bool TenantNowPaymentsEnabled { get; set; } = true;
        /// <summary>
        /// Allows this tenant storefront to offer Tetraminator while the global gateway switch is enabled.
        /// </summary>
        public bool TenantTetraminatorEnabled { get; set; } = true;
        /// <summary>
        /// Allows this tenant storefront to offer UniquePay while the global gateway switch is enabled.
        /// </summary>
        public bool TenantUniquePayEnabled { get; set; } = true;
        public bool TenantAtlasPayEnabled { get; set; } = true;
        /// <summary>
        /// Tenant-scoped persisted request for premium visuals (Telegram custom emoji and semantic button colours) in
        /// this exact storefront bot.
        /// </summary>
        /// <remarks>
        /// Defaults to <c>false</c>, so an existing storefront keeps the classic UI after the migration. The value is
        /// only ever set to <c>true</c> after the storefront owner's exact Telegram identity, the owner's Telegram Premium
        /// status, and a successful capability probe through this storefront's own bot token have all been verified. It
        /// may be cleared back to <c>false</c> at any time without a Telegram round trip.
        /// </remarks>
        public bool TenantPremiumUiEnabled { get; set; }
        public string TenantOwnerNotificationBotId { get; set; }
        /// <summary>
        /// JSON array of tenant-owned tutorial links shown to storefront customers.
        /// Each item contains a user-facing title and a Telegram or web URL owned by the tenant.
        /// </summary>
        public string TenantTutorialsJson { get; set; }
        public bool IsSalesAssistant { get; set; }
    }

    /// <summary>
    /// Supported bot ownership modes.
    /// Owned bots are controlled by the project config; tenant bots are created by colleagues at runtime.
    /// </summary>
    public static class BotInstanceTypes
    {
        public const string Owned = "owned";
        public const string Tenant = "tenant";
        public const string SalesAssistant = "sales_assistant";
    }

    /// <summary>Persisted pricing mode identifiers for one tenant storefront.</summary>
    public static class TenantPricingModes
    {
        /// <summary>Legacy sale calculation: public price at zero markup, otherwise colleague cost plus percentage.</summary>
        public const string Percent = "percent";
        /// <summary>Use configured per-unit or per-plan storefront sale prices instead of percentage markup.</summary>
        public const string Manual = "manual";
    }

    /// <summary>
    /// Persisted representation of a bot instance in users.db.
    /// This lets runtime-created tenant bots survive application restarts without changing credentials.db.
    /// </summary>
    public class BotInstance
    {
        /// <summary>Super-admin grant allowing this storefront owner to opt in to the global customer wallet; defaults false.</summary>
        /// <remarks>This is platform trust, not the owner's activation choice. Revocation blocks new work immediately.</remarks>
        public bool TenantCustomerWalletEnabled { get; set; }
        /// <summary>Storefront owner's explicit opt-in after the super-admin grant; defaults false.</summary>
        /// <remarks>Wallet admission requires this flag and a still-valid identity-bound super-admin grant.</remarks>
        public bool TenantCustomerWalletOwnerEnabled { get; set; }
        /// <summary>UTC approval time, cleared when permission is revoked or storefront identity changes.</summary>
        public DateTime? TenantCustomerWalletApprovedAtUtc { get; set; }
        /// <summary>Configured super administrator's Telegram user id that granted this permission.</summary>
        public long? TenantCustomerWalletApprovedByTelegramUserId { get; set; }
        /// <summary>Exact BotFather numeric bot identity approved; mismatches fail closed even during concurrent identity replacement.</summary>
        public long? TenantCustomerWalletApprovedBotId { get; set; }
        /// <summary>Exact global owner Telegram id approved; reassignment requires fresh approval.</summary>
        public long? TenantCustomerWalletApprovedOwnerId { get; set; }
        /// <summary>Stable one-based storefront number within OwnerTelegramUserId; null for non-tenant bots.</summary>
        /// <remarks>Unique with the owner. Resetting a store retains its number, id, orders and financial history.</remarks>
        public int? TenantStoreNumber { get; set; }
        /// <summary>Original add-button nonce; retained on reset so Telegram redelivery cannot allocate another store.</summary>
        public string TenantCreationKey { get; set; }
        /// <summary>Unique numeric Telegram bot identity reserved for this token; tenant registration verifies it with getMe.</summary>
        /// <remarks>Historical/configured rows derive it from the token prefix before receivers start. It is not a credential.</remarks>
        public long? TelegramBotId { get; set; }
        public string Id { get; set; }
        public string Username { get; set; }
        public string Token { get; set; }
        public string BrandName { get; set; }
        public string Type { get; set; } = BotInstanceTypes.Owned;
        public bool IsDefault { get; set; }
        public bool Enabled { get; set; } = true;
        public long? OwnerTelegramUserId { get; set; }
        public string ChannelIdsJson { get; set; }
        public string SupportAccount { get; set; }
        public string LoggerChannel { get; set; }
        public string BackupChannel { get; set; }
        public string IosTutorialJson { get; set; }
        public string AndroidTutorialJson { get; set; }
        public string WindowsTutorialJson { get; set; }
        public int TenantPriceMarkupPercent { get; set; }
        /// <summary>Selected tenant pricing mode; existing and new rows default to percent.</summary>
        /// <remarks>Only <see cref="TenantPricingModes.Percent"/> and <see cref="TenantPricingModes.Manual"/> are valid. An unknown persisted value must not be treated as public or percentage pricing.</remarks>
        public string TenantPricingMode { get; set; } = TenantPricingModes.Percent;
        /// <summary>Optional normal-service sale rate per GB in whole toman for this storefront.</summary>
        /// <remarks>Null is not configured; this rate supersedes markup only in manual mode. Other storefronts have independent rates.</remarks>
        public long? TenantNormalPricePerGbToman { get; set; }
        /// <summary>Optional normal-service sale rate per day in whole toman for this storefront.</summary>
        /// <remarks>Null is not configured; this rate supersedes markup only in manual mode.</remarks>
        public long? TenantNormalPricePerDayToman { get; set; }
        /// <summary>Optional national-service sale rate per GB in whole toman for this storefront.</summary>
        /// <remarks>Null is not configured; this rate supersedes markup only in manual mode.</remarks>
        public long? TenantNationalPricePerGbToman { get; set; }
        /// <summary>Optional nested JSON map of fixed sale prices per unlimited service and plan in whole toman.</summary>
        /// <remarks>Keys are exact catalog service and plan keys, never display names. Null means unconfigured; lookups are case-insensitive and these prices take priority only in manual mode.</remarks>
        public string TenantUnlimitedPlanPricesJson { get; set; }
        public string TenantWelcomeText { get; set; }
        public bool TenantMandatoryJoinEnabled { get; set; }
        /// <summary>Persists this Tenant storefront owner's participation in platform public-channel posts.</summary>
        /// <remarks>Defaults true for existing and new stores. Only active bots deliver, exclusively to their associated
        /// public channels through their own bot. An explicit false survives full reset and token cleanup/rotation;
        /// another store of the same owner has independent consent. Ignored for Owned bots and unrelated to
        /// TenantMandatoryJoinEnabled or private-customer broadcasts.</remarks>
        public bool TenantPublicChannelPostsEnabled { get; set; } = true;
        public string TenantChannelIdsJson { get; set; }
        public bool TenantCardPaymentEnabled { get; set; }
        public string TenantCardNumber { get; set; }
        public string TenantCardHolderName { get; set; }
        public bool TenantHooshPayEnabled { get; set; } = true;
        public bool TenantNowPaymentsEnabled { get; set; } = true;
        /// <summary>
        /// Tenant-scoped preference for the Tetraminator gateway; the global configuration remains the final gate.
        /// </summary>
        public bool TenantTetraminatorEnabled { get; set; } = true;
        /// <summary>
        /// Tenant-scoped preference for UniquePay; the live global switch remains the final invoice-creation gate.
        /// </summary>
        public bool TenantUniquePayEnabled { get; set; } = true;
        public bool TenantAtlasPayEnabled { get; set; } = true;
        /// <summary>
        /// Persisted premium-visual preference of this storefront, scoped to this exact bot instance.
        /// </summary>
        /// <remarks>
        /// Stored in users.db as a non-null integer defaulting to 0, so existing tenant rows stay opted out after the
        /// migration. The value is independent per storefront: enabling or disabling it for one store can never change
        /// another store, even when both belong to the same owner. Configuration-owned bot synchronization deliberately
        /// does not write this column, because it is only ever owned by a tenant storefront.
        /// </remarks>
        public bool TenantPremiumUiEnabled { get; set; }
        public string TenantOwnerNotificationBotId { get; set; }
        /// <summary>
        /// Stores tenant-owned tutorial links as JSON in users.db.
        /// The value is scoped to this bot instance and is never shared with owned bots or other tenants.
        /// </summary>
        public string TenantTutorialsJson { get; set; }
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAtUtc { get; set; }
    }

    /// <summary>
    /// Purpose values stored on HooshPayPaymentInfo so settlement can route the payment correctly.
    /// </summary>
    public static class TenantBotPaymentPurposes
    {
        public const string WalletCharge = "wallet_charge";
        public const string TenantOrder = "tenant_order";
    }

    /// <summary>
    /// Local order states for a tenant storefront sale.
    /// These states are independent from the external HooshPay status.
    /// </summary>
    public static class TenantBotOrderStatuses
    {
        public const string Pending = "pending";
        public const string AwaitingReceipt = "awaiting_receipt";
        public const string ReceiptSubmitted = "receipt_submitted";
        public const string ReceiptApproved = "receipt_approved";
        public const string ReceiptRejected = "receipt_rejected";
        public const string Paid = "paid";
        public const string Fulfilled = "fulfilled";
        public const string Failed = "failed";
        /// <summary>Discounted unpaid card order without a timely receipt, or renewal without a selected payment method, expired.</summary>
        public const string DiscountExpired = "discount_expired";
    }

    /// <summary>
    /// Tenant order kinds used to distinguish new account purchases from renewals of existing XUI clients.
    /// </summary>
    public static class TenantBotOrderKinds
    {
        /// <summary>
        /// A tenant storefront order that creates a new XUI account after payment settlement.
        /// </summary>
        public const string Purchase = "purchase";

        /// <summary>
        /// A tenant storefront order that renews an existing XUI account after payment settlement.
        /// </summary>
        public const string Renew = "renew";

        /// <summary>
        /// A manual tenant card-to-card payment that increases the customer's shared wallet after owner approval.
        /// It never creates or renews an XUI account and never credits the tenant owner's wallet.
        /// </summary>
        public const string WalletCharge = "wallet_charge";
    }

    /// <summary>
    /// Stable evidence modes persisted for tenant renewal service-category authorization.
    /// </summary>
    /// <remarks>
    /// These values separate an authoritative metadata decision from a deterministic legacy fallback and an explicit
    /// customer choice for a legacy client whose shared inbounds cannot distinguish normal from unlimited service.
    /// They grant renewal permission only when the current email, UUID, and compatible live services are revalidated.
    /// </remarks>
    public static class TenantRenewalServiceResolutionModes
    {
        /// <summary>The service was read from identity-checked structured XUI client metadata.</summary>
        public const string Metadata = "metadata";

        /// <summary>The service was uniquely determined from legacy national inbound, first-use expiry, or one compatible service.</summary>
        public const string LegacyDeterministic = "legacy_deterministic";

        /// <summary>The customer explicitly selected one currently compatible service for an otherwise ambiguous legacy client.</summary>
        public const string CustomerSelectedLegacy = "customer_selected_legacy";
    }

    /// <summary>
    /// Durable lifecycle markers for the provisional 1 GB / 1 day delivery granted to tenants' card-to-card purchase
    /// customers while their receipt is still under owner review.
    /// </summary>
    /// <remarks>
    /// The provisional account is a temporary courtesy, not a completed sale. These values live on the immutable
    /// <see cref="TenantBotOrder"/> so the exact XUI client can be found again after a restart and upgraded in place
    /// instead of being recreated.
    ///
    /// Scope: only <c>PaymentProvider == "tenant_card"</c> with <see cref="TenantBotOrderKinds.Purchase"/> may use
    /// these states. Renewals and every automatic gateway keep their existing behavior.
    ///
    /// <see cref="TenantBotOrder.IsFulfilled"/> must stay <c>false</c> for every state except <see cref="Finalized"/>,
    /// because fulfillment continues to mean "the customer holds the full purchased entitlement and the owner
    /// settlement succeeded".
    /// </remarks>
    public static class TenantCardProvisionalStates
    {
        /// <summary>No provisional delivery was ever requested for this order.</summary>
        public const string None = "none";

        /// <summary>A provisional creation attempt is durably claimed but not yet proven applied.</summary>
        public const string Provisioning = "provisioning";

        /// <summary>The 1 GB / 1 day account exists and the customer has been told about it.</summary>
        public const string Delivered = "delivered";

        /// <summary>The receipt was approved and the same client is being upgraded to the purchased entitlement.</summary>
        public const string Finalizing = "finalizing";

        /// <summary>The purchased entitlement is proven applied and the normal settlement boundary completed.</summary>
        public const string Finalized = "finalized";

        /// <summary>The receipt was rejected and provisional access is being revoked.</summary>
        public const string Revoking = "revoking";

        /// <summary>The provisional client is proven disabled; the customer no longer has access.</summary>
        public const string Revoked = "revoked";

        /// <summary>An external outcome is ambiguous and a human must reconcile it before any further XUI mutation.</summary>
        public const string ManualReview = "manual_review";
    }

    /// <summary>
    /// Represents one direct-sale order made inside a colleague tenant bot.
    /// The order links customer, owner, selected XUI plan, payment provider, fulfillment result, and owner profit.
    /// Owner bot-wallet balances and optional Gozargah website-wallet observations are retained for settlement audits.
    /// </summary>
    public class TenantBotOrder
    {
        /// <summary>Unique storefront/customer/confirmation identity for wallet admission; null on historical and gateway orders.</summary>
        public string CustomerWalletAdmissionKey { get; set; }
        /// <summary>Customer funding state: admitted, paid, refund_pending or refunded; null for non-wallet orders.</summary>
        /// <remarks>Refund authorization is terminal for provisioning. The credentials receipt, not this marker, proves payment.</remarks>
        public string CustomerWalletState { get; set; }
        public int Id { get; set; }
        public string OrderId { get; set; }
        public string TenantBotId { get; set; }
        public string TenantBotUsername { get; set; }
        public long OwnerTelegramUserId { get; set; }
        public long CustomerTelegramUserId { get; set; }
        public long CustomerChatId { get; set; }
        public string CustomerUsername { get; set; }
        public string CustomerFirstName { get; set; }
        public string CustomerLastName { get; set; }
        /// <summary>
        /// Business kind of this order, for example a new purchase or a renewal.
        /// Fulfillment uses this value to decide whether to create a new XUI client or update an existing one.
        /// </summary>
        public string OrderKind { get; set; } = TenantBotOrderKinds.Purchase;
        /// <summary>
        /// Existing XUI client email that should be renewed when <see cref="OrderKind"/> is <c>renew</c>.
        /// This field is tenant-scoped through <see cref="TenantBotId"/> and must be empty for normal purchases.
        /// </summary>
        public string TargetAccountEmail { get; set; }
        /// <summary>
        /// Normalized XUI client UUID that pins a tenant renewal order to the exact account selected.
        /// </summary>
        /// <remarks>
        /// Every newly created safely lockable renewal order stores the panel-derived UUID regardless of whether the
        /// account belongs to the payer. Fulfillment must match it with <see cref="TargetAccountEmail"/> before any
        /// panel or wallet effect. Null is retained for old orders and owned legacy clients whose panel row has no valid
        /// UUID; those remain owner-checked. The value must not enter callbacks, messages, or operational logs.
        /// </remarks>
        public string TargetAccountUuid { get; set; }
        /// <summary>
        /// Gets or sets the evidence mode that authorized <see cref="ServiceKey" /> for a tenant renewal order.
        /// </summary>
        /// <remarks>
        /// This value is null for historical orders. New renewals persist one value from
        /// <see cref="TenantRenewalServiceResolutionModes" /> before payment-provider creation. A customer-selected
        /// legacy mode is valid only while a fresh identity-checked panel read still lists the stored service among the
        /// compatible candidates. It never transfers account ownership or management access.
        /// </remarks>
        public string RenewalServiceResolutionMode { get; set; }
        public string ServiceKey { get; set; }
        public int? TrafficGb { get; set; }
        public string DurationKey { get; set; }
        public string UnlimitedPlanKey { get; set; }
        public int AccountCount { get; set; } = 1;
        public string UserComment { get; set; }
        public long SalePriceToman { get; set; }
        /// <summary>Undiscounted storefront price, null for historical orders without a discount snapshot.</summary>
        public long? OriginalSalePriceToman { get; set; }
        /// <summary>Actual profit-floored whole-toman reduction; null on historical orders.</summary>
        public long? DiscountAmountToman { get; set; }
        /// <summary>Original selected code identity, retained even after owner deletion.</summary>
        public int? TenantDiscountCodeId { get; set; }
        /// <summary>Canonical code snapshot shown on receipts; null for historical or undiscounted orders.</summary>
        public string AppliedDiscountCode { get; set; }
        /// <summary>First-method invoice attempt state for quoted purchase and discounted renewal; null on historical orders.</summary>
        public string DiscountInvoiceAttemptState { get; set; }
        /// <summary>UTC start of the frozen provider creation attempt, if one has been claimed.</summary>
        public DateTime? DiscountInvoiceAttemptedAtUtc { get; set; }
        public long BaseCostToman { get; set; }
        public long ProfitToman { get; set; }
        public string PaymentProvider { get; set; } = "hooshpay";
        public string PaymentStatus { get; set; } = TenantBotOrderStatuses.Pending;
        public int? HooshPayPaymentInfoId { get; set; }
        public int? NowPaymentsPaymentInfoId { get; set; }
        /// <summary>
        /// Optional users.db identifier of the Tetraminator payment that funds this tenant order.
        /// </summary>
        public int? TetraminatorPaymentInfoId { get; set; }
        /// <summary>
        /// Optional users.db identifier of the UniquePay payment that funds this tenant purchase or renewal.
        /// </summary>
        public int? UniquePayPaymentInfoId { get; set; }
        public int? AtlasPayPaymentInfoId { get; set; }
        public int? ManualReceiptId { get; set; }
        public string HooshPayInvoiceUid { get; set; }
        public string PaymentUrl { get; set; }
        public bool IsFulfilled { get; set; }
        public bool IsOwnerCredited { get; set; }
        public string FulfillmentSource { get; set; }
        public long OwnerWalletDelta { get; set; }
        public long? OwnerBalanceBefore { get; set; }
        public long? OwnerBalanceAfter { get; set; }
        /// <summary>
        /// Whether website-wallet observations were captured during this order's owner settlement.
        /// </summary>
        /// <remarks>
        /// False on historical orders, so a later payment-audit replay never presents today's website balance as
        /// the balance at fulfillment. The website wallet is not changed by a platform-gateway profit credit.
        /// </remarks>
        public bool OwnerSiteWalletSnapshotRecorded { get; set; }

        /// <summary>Observed Gozargah website-wallet balance in toman before owner settlement, if available.</summary>
        /// <remarks>Null with a recorded snapshot means the read was unavailable; null on historical orders is unknown.</remarks>
        public long? OwnerSiteBalanceBefore { get; set; }

        /// <summary>Observed Gozargah website-wallet balance in toman after owner settlement, if available.</summary>
        /// <remarks>These values are audit observations, not proof of a website-wallet debit for gateway sales.</remarks>
        public long? OwnerSiteBalanceAfter { get; set; }
        public string CreatedAccountEmail { get; set; }
        public string CreatedSubLink { get; set; }
        public string CreatedAccountJson { get; set; }
        public string ErrorMessage { get; set; }

        /// <summary>
        /// Gets or sets the durable provisional-delivery lifecycle state. See <see cref="TenantCardProvisionalStates"/>.
        /// </summary>
        /// <remarks>
        /// Defaults to <see cref="TenantCardProvisionalStates.None"/> so every historical order and every non
        /// card-to-card order keeps its current behavior after the migration. This column, together with the unique
        /// provisional creation operation key, is what guarantees at most one temporary account per order: a second
        /// receipt photo can never re-enter <see cref="TenantCardProvisionalStates.None"/>.
        /// </remarks>
        public string ProvisionalDeliveryState { get; set; } = TenantCardProvisionalStates.None;

        /// <summary>Gets or sets the UTC time the provisional XUI client was proven created.</summary>
        public DateTime? ProvisionalCreatedAtUtc { get; set; }

        /// <summary>Gets or sets the UTC time the provisional account details were handed to the customer.</summary>
        /// <remarks>
        /// Deliberately separate from <see cref="ProvisionalCreatedAtUtc"/>: a failed Telegram send must never look like a
        /// failed provisioning, and provisioning success must never depend on the send succeeding.
        /// </remarks>
        public DateTime? ProvisionalDeliveredAtUtc { get; set; }

        /// <summary>
        /// Gets or sets the normalized XUI client email of the provisional account, used to locate the same client at
        /// finalization and revocation time.
        /// </summary>
        public string ProvisionalAccountEmail { get; set; }

        /// <summary>
        /// Gets or sets the XUI client UUID of the provisional account, which is the strongest identity available and is
        /// revalidated against the live panel record before any update.
        /// </summary>
        public string ProvisionalAccountUuid { get; set; }

        /// <summary>Gets or sets the optional XUI subscription identity recorded as supporting evidence during finalization.</summary>
        public string ProvisionalSubId { get; set; }

        /// <summary>Gets or sets the UTC time the provisional account was upgraded to the purchased entitlement.</summary>
        public DateTime? ProvisionalFinalizedAtUtc { get; set; }

        /// <summary>Gets or sets the UTC time provisional access was proven revoked after receipt rejection.</summary>
        public DateTime? ProvisionalRevokedAtUtc { get; set; }

        /// <summary>
        /// Gets or sets a stable, secret-free provisional failure reason code.
        /// </summary>
        /// <remarks>Never stores panel response bodies, credentials, or customer text.</remarks>
        public string ProvisionalErrorCode { get; set; }
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAtUtc { get; set; }
        public DateTime? PaidAtUtc { get; set; }
        public DateTime? FulfilledAtUtc { get; set; }
    }

    /// <summary>
    /// Append-only ledger entry created when a tenant order profit is credited to the owner balance.
    /// It is used for accounting and audit; it should not be edited after creation.
    /// </summary>
    public class TenantBotLedgerEntry
    {
        public int Id { get; set; }
        public string TenantBotId { get; set; }
        public string TenantBotUsername { get; set; }
        public int TenantBotOrderId { get; set; }
        public string OrderId { get; set; }
        public long OwnerTelegramUserId { get; set; }
        public long CustomerTelegramUserId { get; set; }
        public long SalePriceToman { get; set; }
        public long BaseCostToman { get; set; }
        public long ProfitToman { get; set; }
        public long? OwnerBalanceBefore { get; set; }
        public long? OwnerBalanceAfter { get; set; }
        public string Description { get; set; }
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Direction values used by <see cref="WalletLedgerEntry.Direction" />.
    /// </summary>
    public static class WalletLedgerDirections
    {
        public const string Credit = "credit";
        public const string Debit = "debit";
    }

    /// <summary>
    /// Business reason values used to classify wallet ledger rows for user history and admin audit.
    /// </summary>
    public static class WalletLedgerReasons
    {
        public const string WalletCharge = "wallet_charge";
        /// <summary>Positive campaign gift linked to an officially settled wallet-charge payment, separate from principal.</summary>
        public const string WalletChargeBonus = "wallet_charge_bonus";
        public const string AccountPurchase = "account_purchase";
        /// <summary>Positive exact-amount compensation of an owned colleague's paid test after durable non-creation proof.</summary>
        /// <remarks>Links to the original debit and grant through receipt keys; never used for an ambiguous or applied panel attempt.</remarks>
        public const string ColleagueTrialRefund = "colleague_trial_refund";
        public const string AccountRenew = "account_renew";
        public const string AdminAdjustment = "admin_adjustment";
        public const string TenantGatewayProfit = "tenant_gateway_profit";
        /// <summary>Credit mirrored to a tenant owner after a customer funds the shared wallet through a central platform gateway.</summary>
        public const string TenantWalletTopUpMirror = "tenant_wallet_topup_mirror";
        /// <summary>Strict local owner-wallet debit backing a tenant customer-wallet purchase or renewal.</summary>
        public const string TenantCustomerWalletBaseCost = "tenant_customer_wallet_base_cost";
        /// <summary>Compensation of a reserved owner base cost when the customer-wallet order is safely refunded.</summary>
        public const string TenantCustomerWalletBaseCostRefund = "tenant_customer_wallet_base_cost_refund";
        public const string TenantCardBaseCost = "tenant_card_base_cost";
        /// <summary>Credit generated by the global owned-bot referral program.</summary>
        public const string ReferralReward = "referral_reward";
        /// <summary>Debit reserved for an explicit future reversal of a previously applied referral reward.</summary>
        public const string ReferralRewardReversal = "referral_reward_reversal";
    }

    /// <summary>
    /// Append-only audit row for one wallet balance change.
    /// </summary>
    /// <remarks>
    /// The actual wallet balance remains in <c>credentials.db</c>. This entity is stored in <c>users.db</c>
    /// after the balance mutation and records before/after values so credits and debits can be shown to users.
    /// </remarks>
    public class WalletLedgerEntry
    {
        public int Id { get; set; }
        public string BotId { get; set; }
        public string BotUsername { get; set; }
        public string BotType { get; set; }
        public long? OwnerTelegramUserId { get; set; }
        public long TelegramUserId { get; set; }
        public long? CounterpartyTelegramUserId { get; set; }
        public string Direction { get; set; }
        public long AmountToman { get; set; }
        public long BalanceBefore { get; set; }
        public long BalanceAfter { get; set; }
        public string Reason { get; set; }
        public string Provider { get; set; }
        public string ReferenceType { get; set; }
        public string ReferenceId { get; set; }
        public string OrderId { get; set; }
        public string Description { get; set; }
        /// <summary>
        /// Optional globally unique financial mutation key used to make ledger persistence retry-safe.
        /// </summary>
        public string IdempotencyKey { get; set; }
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Review statuses for tenant card-to-card receipts handled by the sales assistant bot.
    /// </summary>
    public static class TenantManualPaymentReceiptStatuses
    {
        public const string Pending = "pending";
        public const string Approved = "approved";
        public const string Rejected = "rejected";
    }

    /// <summary>
    /// Pending or reviewed card-to-card receipt submitted by a tenant storefront customer.
    /// </summary>
    /// <remarks>
    /// A receipt links one customer photo to one tenant order. Approval is two-step in the sales assistant bot;
    /// final approval fulfills the order and debits the tenant owner's base cost from the shared wallet.
    /// </remarks>
    public class TenantManualPaymentReceipt
    {
        public int Id { get; set; }
        public int TenantBotOrderId { get; set; }
        public string OrderId { get; set; }
        public string TenantBotId { get; set; }
        public string TenantBotUsername { get; set; }
        public long OwnerTelegramUserId { get; set; }
        public long CustomerTelegramUserId { get; set; }
        public long CustomerChatId { get; set; }
        public string PhotoFileId { get; set; }
        public long AmountToman { get; set; }
        public string Status { get; set; } = TenantManualPaymentReceiptStatuses.Pending;
        public long? ReviewerTelegramUserId { get; set; }
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAtUtc { get; set; }
        public DateTime? ApprovedAtUtc { get; set; }
        public DateTime? RejectedAtUtc { get; set; }
        public DateTime? FinalConfirmedAtUtc { get; set; }
        public string ErrorMessage { get; set; }
    }

    /// <summary>
    /// Bot-scoped conversation state.
    /// It mirrors the legacy User state shape while adding BotId to prevent cross-brand state collisions.
    /// </summary>
    public class BotUserState
    {
        /// <summary>Selected storefront database id for owner input in this owned-bot/user conversation.</summary>
        /// <remarks>Not an authorization grant: every handler rechecks the owner. Switching stores clears pending input.</remarks>
        public string OwnerStoreId { get; set; }
        /// <summary>Store-bound owner edit draft JSON, canceled when the bot-scoped conversation is cleared.</summary>
        public string OwnerDiscountDraftJson { get; set; }
        /// <summary>Pricing editor draft JSON for the selected storefront in this owned-bot/user conversation.</summary>
        /// <remarks>Never grants owner access; selection changes or clearing this bot's conversation cancels the draft without touching another bot's state.</remarks>
        public string OwnerPricingDraftJson { get; set; }
        /// <summary>Tenant renewal discount selection JSON, revalidated against live price before admission.</summary>
        public string RenewalDiscountSelectionJson { get; set; }
        /// <summary>Purchase quote awaiting customer code input in this bot-scoped conversation.</summary>
        public int? PurchaseDiscountQuoteId { get; set; }
        public string BotId { get; set; }
        public long TelegramUserId { get; set; }
        public string SelectedCountry { get; set; }
        public string SelectedPeriod { get; set; }
        public string Type { get; set; }
        public string Flow { get; set; }
        public string LastStep { get; set; }
        public string TotoalGB { get; set; }
        public string ConfigLink { get; set; }
        public string SubLink { get; set; }
        public string Email { get; set; }
        public string _ConfigPrice { get; set; }
        public DateTime LastFreeAcc { get; set; } = DateTime.MinValue;
        public string PaymentMethod { get; set; } = "credit";
        /// <summary>
        /// Normalized panel UUID that locks the exact account selected for renewal.
        /// </summary>
        /// <remarks>
        /// Every safely lockable owned or tenant renewal stores this value independently from <see cref="PaymentMethod"/>,
        /// whether or not the payer owns the account. Preview, order, and completion compare it with saved email and
        /// fresh panel data. Empty values are accepted for old state and owned legacy clients whose panel row lacks a
        /// valid UUID; those remain owner-checked. This lock grants no management or configuration permission.
        /// </remarks>
        public string RenewTargetUuid { get; set; }
        /// <summary>
        /// Stable confirmation-session identity used as the exactly-once renewal operation key.
        /// </summary>
        /// <remarks>
        /// The value is generated once when the renewal flow enters the confirm step and stays stable across
        /// Telegram redelivery, repeated confirm presses, and process restarts. It is cleared with the conversation
        /// when the renewal finishes, so a later legitimate renewal starts a brand-new session and a new operation.
        /// </remarks>
        public string RenewalSessionId { get; set; }
        /// <summary>Owned purchase session id scoped by BotId and TelegramUserId; cleared with transient conversation state.</summary>
        public string PurchaseSessionId { get; set; }
        /// <summary>
        /// Gets or sets the internal <c>users.db</c> id of the tenant card-to-card order whose receipt upload the
        /// customer just requested.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This is the durable binding between the <c>TN:receipt:{orderDbId}</c> callback and the image that arrives
        /// afterwards. It exists because a receipt used to be attached to the newest eligible card order, so a second
        /// order becoming newest in the same chat could silently receive the first order's receipt.
        /// </para>
        /// <para>
        /// Scope is the composite <see cref="BotId" /> plus <see cref="TelegramUserId" /> key, so the same Telegram user
        /// can hold independent receipt targets in different storefront bots and never in a global user-keyed table.
        /// </para>
        /// <para>
        /// Deliberately not cleared by <see cref="Clear" />: the customer may press the receipt button and then send the
        /// image after any other navigation, and dropping the target in between would reintroduce the guessing bug. It is
        /// cleared explicitly once the image is persisted or once the target is proven no longer eligible.
        /// </para>
        /// </remarks>
        public int? PendingReceiptOrderDbId { get; set; }
        /// <summary>
        /// Gets or sets the evidence mode for the temporary owned or tenant renewal service family.
        /// </summary>
        /// <remarks>
        /// The value is scoped by <see cref="BotId" /> plus <see cref="TelegramUserId" /> and is cleared with the
        /// conversation. Both flows revalidate the exact target and compatible family. A tenant renewal order also
        /// retains this evidence for payment activation and fulfillment.
        /// </remarks>
        public string RenewalServiceResolutionMode { get; set; }
        public int AccountCounter { get; set; }
        public int PendingAccountCount { get; set; }
        public string PendingUserComment { get; set; }
        public DateTime LastFreeNationalAcc { get; set; } = DateTime.MinValue;
        public DateTime LastFreeNormalAcc { get; set; } = DateTime.MinValue;
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAtUtc { get; set; }

        /// <summary>
        /// Creates a bot-scoped state row from the legacy User flow object.
        /// </summary>
        /// <param name="botId">Runtime bot id that owns this conversation state.</param>
        /// <param name="user">Legacy User state object collected by existing call sites.</param>
        /// <returns>A new BotUserState that can be inserted into users.db.</returns>
        /// <remarks>
        /// The conversion carries owner-store selection and both owner drafts into this one bot/user scope
        /// alongside discount selections and renewal account locks. It performs no account, wallet, order, or
        /// panel operation; callers persist the returned row and authorize every owner edit separately.
        /// </remarks>
        public static BotUserState FromUser(string botId, User user)
        {
            return new BotUserState
            {
                BotId = string.IsNullOrWhiteSpace(botId) ? BotContextAccessor.DefaultBotId : botId,
                TelegramUserId = user.Id,
                OwnerStoreId = user.OwnerStoreId,
                OwnerDiscountDraftJson = user.OwnerDiscountDraftJson,
                OwnerPricingDraftJson = user.OwnerPricingDraftJson,
                RenewalDiscountSelectionJson = user.RenewalDiscountSelectionJson,
                PurchaseDiscountQuoteId = user.PurchaseDiscountQuoteId,
                SelectedCountry = user.SelectedCountry,
                SelectedPeriod = user.SelectedPeriod,
                Type = user.Type,
                Flow = user.Flow,
                LastStep = user.LastStep,
                TotoalGB = user.TotoalGB,
                ConfigLink = user.ConfigLink,
                SubLink = user.SubLink,
                Email = user.Email,
                _ConfigPrice = user._ConfigPrice,
                LastFreeAcc = user.LastFreeAcc,
                PaymentMethod = user.PaymentMethod ?? "credit",
                RenewTargetUuid = user.RenewTargetUuid,
                RenewalSessionId = user.RenewalSessionId,
                PurchaseSessionId = user.PurchaseSessionId,
                RenewalServiceResolutionMode = user.RenewalServiceResolutionMode,
                AccountCounter = user.AccountCounter,
                PendingAccountCount = user.PendingAccountCount,
                PendingUserComment = user.PendingUserComment,
                LastFreeNationalAcc = user.LastFreeNationalAcc,
                LastFreeNormalAcc = user.LastFreeNormalAcc,
                CreatedAtUtc = DateTime.UtcNow
            };
        }

        /// <summary>
        /// Converts this bot-scoped state back to the legacy User shape expected by existing flow code.
        /// </summary>
        /// <returns>A User object with the same conversation fields and Telegram user id.</returns>
        /// <remarks>
        /// The owner store, both owner drafts, customer discount selections and renewal account locks survive restart
        /// in this bot/user scope. The returned compatibility DTO is detached and authorizes no action by itself.
        /// </remarks>
        public User ToUser()
        {
            return new User
            {
                Id = TelegramUserId,
                OwnerStoreId = OwnerStoreId,
                OwnerDiscountDraftJson = OwnerDiscountDraftJson,
                OwnerPricingDraftJson = OwnerPricingDraftJson,
                RenewalDiscountSelectionJson = RenewalDiscountSelectionJson,
                PurchaseDiscountQuoteId = PurchaseDiscountQuoteId,
                SelectedCountry = SelectedCountry,
                SelectedPeriod = SelectedPeriod,
                Type = Type,
                Flow = Flow,
                LastStep = LastStep,
                TotoalGB = TotoalGB,
                ConfigLink = ConfigLink,
                SubLink = SubLink,
                Email = Email,
                _ConfigPrice = _ConfigPrice,
                LastFreeAcc = LastFreeAcc,
                PaymentMethod = PaymentMethod ?? "credit",
                RenewTargetUuid = RenewTargetUuid,
                RenewalSessionId = RenewalSessionId,
                PurchaseSessionId = PurchaseSessionId,
                RenewalServiceResolutionMode = RenewalServiceResolutionMode,
                AccountCounter = AccountCounter,
                PendingAccountCount = PendingAccountCount,
                PendingUserComment = PendingUserComment,
                LastFreeNationalAcc = LastFreeNationalAcc,
                LastFreeNormalAcc = LastFreeNormalAcc
            };
        }

        /// <summary>
        /// Projects this persisted row into the pure domain <see cref="ConversationStateSnapshot"/> used by
        /// <see cref="ConversationStateTransition"/>.
        /// </summary>
        /// <returns>An immutable snapshot of all transient and long-lived fields on this bot/user row.</returns>
        /// <remarks>
        /// Used internally so persisted EF transitions and pure domain rules share one single source of truth.
        /// </remarks>
        public ConversationStateSnapshot ToConversationSnapshot() => new()
        {
            OwnerStoreId = OwnerStoreId,
            OwnerDiscountDraftJson = OwnerDiscountDraftJson,
            OwnerPricingDraftJson = OwnerPricingDraftJson,
            RenewalDiscountSelectionJson = RenewalDiscountSelectionJson,
            PurchaseDiscountQuoteId = PurchaseDiscountQuoteId,
            SelectedCountry = SelectedCountry,
            SelectedPeriod = SelectedPeriod,
            Type = Type,
            Flow = Flow,
            LastStep = LastStep,
            TotalGb = TotoalGB,
            ConfigLink = ConfigLink,
            SubLink = SubLink,
            Email = Email,
            ConfigPrice = _ConfigPrice,
            LastFreeAcc = LastFreeAcc,
            PaymentMethod = PaymentMethod,
            RenewTargetUuid = RenewTargetUuid,
            RenewalSessionId = RenewalSessionId,
            PurchaseSessionId = PurchaseSessionId,
            RenewalServiceResolutionMode = RenewalServiceResolutionMode,
            AccountCounter = AccountCounter,
            PendingAccountCount = PendingAccountCount,
            PendingUserComment = PendingUserComment,
            LastFreeNationalAcc = LastFreeNationalAcc,
            LastFreeNormalAcc = LastFreeNormalAcc,
            PendingReceiptOrderDbId = PendingReceiptOrderDbId
        };

        /// <summary>
        /// Applies every non-null field from a legacy User object while preserving omitted partial values.
        /// </summary>
        /// <param name="user">Partial legacy state update.</param>
        /// <remarks>
        /// Delegates transition rules to <see cref="ConversationStateTransition.ApplyPartial"/>. Null preserves stored
        /// nullable legacy fields; an explicit empty string clears string fields. Store switching cancels both owner
        /// drafts even if the partial input also supplies a draft. A nullable quote id cannot be cleared by a partial
        /// update; use <see cref="Clear"/> or an explicit tracked state update. Callers persist this merge and
        /// independently revalidate renewal locks, discount selections and owner authorization.
        /// </remarks>
        public void ApplyPartial(User user)
        {
            var partial = new ConversationStateSnapshot
            {
                OwnerStoreId = user.OwnerStoreId,
                OwnerDiscountDraftJson = user.OwnerDiscountDraftJson,
                OwnerPricingDraftJson = user.OwnerPricingDraftJson,
                RenewalDiscountSelectionJson = user.RenewalDiscountSelectionJson,
                PurchaseDiscountQuoteId = user.PurchaseDiscountQuoteId,
                SelectedCountry = user.SelectedCountry,
                SelectedPeriod = user.SelectedPeriod,
                Type = user.Type,
                Flow = user.Flow,
                LastStep = user.LastStep,
                TotalGb = user.TotoalGB,
                ConfigLink = user.ConfigLink,
                SubLink = user.SubLink,
                Email = user.Email,
                ConfigPrice = user._ConfigPrice,
                LastFreeAcc = user.LastFreeAcc,
                PaymentMethod = user.PaymentMethod,
                RenewTargetUuid = user.RenewTargetUuid,
                RenewalSessionId = user.RenewalSessionId,
                PurchaseSessionId = user.PurchaseSessionId,
                RenewalServiceResolutionMode = user.RenewalServiceResolutionMode,
                AccountCounter = user.AccountCounter,
                PendingAccountCount = user.PendingAccountCount,
                PendingUserComment = user.PendingUserComment,
                LastFreeNationalAcc = user.LastFreeNationalAcc,
                LastFreeNormalAcc = user.LastFreeNormalAcc
            };
            ApplySnapshot(ConversationStateTransition.ApplyPartial(ToConversationSnapshot(), partial));
        }

        /// <summary>
        /// Clears transient flow fields while keeping the bot/user row and long-lived counters.
        /// </summary>
        /// <remarks>
        /// Delegates reset semantics to <see cref="ConversationStateTransition.ClearTransient"/>. Renewal account locks,
        /// discount selections, both owner drafts and payment choice are cleared with the conversation. Wallets, tenant
        /// orders, account metadata, <see cref="PendingReceiptOrderDbId"/>, and state rows belonging to other bots are
        /// untouched; the selected owner store is also cleared, canceling pending settings input.
        /// </remarks>
        public void Clear()
        {
            ApplySnapshot(ConversationStateTransition.ClearTransient(ToConversationSnapshot()));
        }

        /// <summary>
        /// Writes a pure domain <see cref="ConversationStateSnapshot"/> back onto this tracked EF row and updates
        /// <see cref="UpdatedAtUtc"/>.
        /// </summary>
        /// <param name="snapshot">Validated next state snapshot produced by <see cref="ConversationStateTransition"/>.</param>
        private void ApplySnapshot(ConversationStateSnapshot snapshot)
        {
            OwnerStoreId = snapshot.OwnerStoreId;
            OwnerDiscountDraftJson = snapshot.OwnerDiscountDraftJson;
            OwnerPricingDraftJson = snapshot.OwnerPricingDraftJson;
            RenewalDiscountSelectionJson = snapshot.RenewalDiscountSelectionJson;
            PurchaseDiscountQuoteId = snapshot.PurchaseDiscountQuoteId;
            SelectedCountry = snapshot.SelectedCountry;
            SelectedPeriod = snapshot.SelectedPeriod;
            Type = snapshot.Type;
            Flow = snapshot.Flow;
            LastStep = snapshot.LastStep;
            TotoalGB = snapshot.TotalGb;
            ConfigLink = snapshot.ConfigLink;
            SubLink = snapshot.SubLink;
            Email = snapshot.Email;
            _ConfigPrice = snapshot.ConfigPrice;
            LastFreeAcc = snapshot.LastFreeAcc;
            PaymentMethod = snapshot.PaymentMethod;
            RenewTargetUuid = snapshot.RenewTargetUuid;
            RenewalSessionId = snapshot.RenewalSessionId;
            PurchaseSessionId = snapshot.PurchaseSessionId;
            RenewalServiceResolutionMode = snapshot.RenewalServiceResolutionMode;
            AccountCounter = snapshot.AccountCounter;
            PendingAccountCount = snapshot.PendingAccountCount;
            PendingUserComment = snapshot.PendingUserComment;
            LastFreeNationalAcc = snapshot.LastFreeNationalAcc;
            LastFreeNormalAcc = snapshot.LastFreeNormalAcc;
            UpdatedAtUtc = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// Runtime context attached to one incoming Telegram update.
    /// It carries both the bot config and the concrete Telegram client that received the update.
    /// </summary>
    public class BotRuntimeContext
    {
        public BotInstanceConfig Config { get; init; }
        public ITelegramBotClient Client { get; init; }
        public string BotId => Config?.Id ?? BotContextAccessor.DefaultBotId;
        public string Username => Config?.Username;
    }

    /// <summary>
    /// AsyncLocal accessor for the current bot context.
    /// Services that were originally single-bot can use this to resolve the correct BotId, username, client, and tenant owner.
    /// </summary>
    public class BotContextAccessor
    {
        public const string DefaultBotId = "vpnetiranbot";
        // AsyncLocal scopes state/payment/log resolution to the bot currently handling an update.
        private static readonly AsyncLocal<BotRuntimeContext> CurrentContext = new();

        public BotRuntimeContext Current => CurrentContext.Value;
        public static string CurrentBotId => CurrentContext.Value?.BotId ?? DefaultBotId;
        public static string CurrentBotUsername => CurrentContext.Value?.Username ?? DefaultBotId;
        public static string CurrentBotType => CurrentContext.Value?.Config?.Type ?? BotInstanceTypes.Owned;
        public static long? CurrentBotOwnerTelegramUserId => CurrentContext.Value?.Config?.OwnerTelegramUserId;

        /// <summary>
        /// Sets the current bot context for the lifetime of a using block.
        /// </summary>
        /// <param name="context">Bot runtime context for the update currently being processed.</param>
        /// <returns>An IDisposable that restores the previous context when disposed.</returns>
        public IDisposable Push(BotRuntimeContext context)
        {
            var previous = CurrentContext.Value;
            CurrentContext.Value = context;
            return new PopWhenDisposed(previous);
        }

        private sealed class PopWhenDisposed : IDisposable
        {
            private readonly BotRuntimeContext _previous;
            private bool _disposed;

            public PopWhenDisposed(BotRuntimeContext previous)
            {
                _previous = previous;
            }

            public void Dispose()
            {
                if (_disposed)
                    return;

                CurrentContext.Value = _previous;
                _disposed = true;
            }
        }
    }

    /// <summary>
    /// Helper methods for BotInstanceConfig values shared by payment and persistence code.
    /// </summary>
    public static class BotInstanceConfigExtensions
    {
        /// <summary>
        /// Builds a Telegram deep-link for the current bot username.
        /// </summary>
        /// <param name="bot">Bot configuration that contains the Telegram username.</param>
        /// <param name="start">The payload passed to /start.</param>
        /// <returns>A t.me start URL scoped to the bot.</returns>
        public static string BuildTelegramStartUrl(this BotInstanceConfig bot, string start)
        {
            var username = string.IsNullOrWhiteSpace(bot?.Username)
                ? BotContextAccessor.DefaultBotId
                : bot.Username.Trim().TrimStart('@');

            return $"https://t.me/{username}?start={Uri.EscapeDataString(start ?? string.Empty)}";
        }

        /// <summary>
        /// Serializes a string collection for storing bot config arrays in users.db.
        /// Empty and whitespace-only entries are ignored.
        /// </summary>
        /// <param name="values">Values to persist.</param>
        /// <returns>A JSON array string.</returns>
        public static string SerializeStringArray(IEnumerable<string> values)
        {
            return JsonSerializer.Serialize(values?.Where(v => !string.IsNullOrWhiteSpace(v)).ToArray() ?? Array.Empty<string>());
        }
    }
}
