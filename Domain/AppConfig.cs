using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace Adminbot.Domain
{
    /// <summary>Global application settings shared by owned bots, storefronts and background services.</summary>
    /// <remarks>Tenant settings live on BotInstance; global gateway credentials and storefront allocation limits are not copied between stores. The six startup sale/renewal flags seed one live IServiceSalesAvailability snapshot shared across all bots.</remarks>
    public class AppConfig
    {
        public AppConfig()
        {

        }
        public List<long> AdminsUserIds { get; set; }

        /// <summary>Global startup storage, selected only by JSON; omitted on legacy SQLite deployments.</summary>
        public DatabaseSettings Database { get; set; }
        public List<BotInstanceConfig> Bots { get; set; } = new();
        /// <summary>Disposable-data retention; financial, wallet, order and XUI operation records are never age-pruned.</summary>
        public DatabaseCleanupOptions DatabaseCleanup { get; set; } = new();
        /// <summary>Startup-bound, payload-free latency telemetry settings shared by all bot families; missing configuration enables bounded collection.</summary>
        /// <remarks>Files live beneath the application's persistent Data/Telemetry directory, never in SQLite. Invalid resource bounds are rejected explicitly; filesystem outages fail soft and recover in the writer.</remarks>
        public Adminbot.Services.Telemetry.LatencyTelemetryOptions LatencyTelemetry { get; set; } = new();
        /// <summary>Startup-bound trusted Telegram endpoint routing policy; existing identities remain Cloud unless explicitly migrated.</summary>
        /// <remarks>Per-bot desired/effective endpoints, generations and migration intent live durably in users.db. Disabling management does not erase Local session state or force an unsafe Cloud login. No API credentials belong in this settings object.</remarks>
        public Adminbot.Services.TelegramEndpoints.TelegramEndpointRoutingOptions TelegramEndpointRouting { get; set; } = new();
        /// <summary>Maximum storefront rows per colleague, including disabled and reset stores. Must be positive.</summary>
        /// <remarks>Lowering this limit prevents new allocation but never disables or deletes existing stores.</remarks>
        public int TenantMaxStoresPerOwner { get; set; } = 5;
        /// <summary>Maximum free three-day test accounts per active colleague per Tehran calendar day in owned bots.</summary>
        /// <remarks>
        /// The optional startup-bound setting defaults to three. All owned bots and both national/normal test types
        /// share one durable allowance per global Telegram user; tenant storefronts keep their existing trial policy.
        /// Must be nonnegative. Zero disables free colleague tests without disabling colleague-priced paid tests.
        /// Changes take effect when the application restarts; already consumed or uncertain grants are not removed.
        /// </remarks>
        public int ColleagueDailyFreeTrialLimit { get; set; } = 3;
        /// <summary>
        /// Minimum readable usable Gozargah website wallet balance, in Iranian toman, that restores the tenant's
        /// saved payment preferences when the shared owner has no positive bot wallet.
        /// </summary>
        /// <remarks>
        /// Financial eligibility remains owner bot balance &gt; 0 OR usable website balance at least this threshold;
        /// neither side requires the other to be positive. Underfunded stores remain accessible with live central
        /// owned-bot gateways, ignoring saved provider opt-outs and excluding new personal-card payments.
        /// Values below zero are rejected at startup. A missing key keeps the 200000-toman default.
        /// Automatic website-to-bot debt repayment and blocked/missing-owner restrictions remain unchanged.
        /// </remarks>
        public long TenantMinimumSiteWalletToman { get; set; } = 200_000;
        /// <summary>Persisted cooldown, in minutes, between owner alerts for customer attempts on an underfunded storefront.</summary>
        /// <remarks>Must be positive. The transition alert is independent and is not suppressed by this cooldown.</remarks>
        public int TenantUnderfundedCustomerAttemptNotificationCooldownMinutes { get; set; } = 15;
        /// <summary>
        /// Days to retain Delivered tenant storefront funding alerts before the delivery worker's bounded cleanup
        /// removes them.
        /// </summary>
        /// <remarks>
        /// Must be positive; the default is 30. Pending, Processing, DeliveryUncertain, ManualReview, and Cancelled
        /// rows are never candidates for cleanup and remain available for diagnostics.
        /// </remarks>
        public int TenantStorefrontFundingAlertRetentionDays { get; set; } = 30;
        /// <summary>
        /// Minutes between read-only tenant storefront funding monitor cycles that detect external Gozargah wallet
        /// changes between customer interactions.
        /// </summary>
        /// <remarks>
        /// Must be positive; the default is 5. Each cycle performs at most one read-only website wallet lookup per
        /// storefront owner and never mutates wallets, debt transfers, orders, payments, or XUI state.
        /// </remarks>
        public bool TenantStorefrontFundingMonitorEnabled { get; set; } = true;
        public int TenantStorefrontFundingMonitorIntervalMinutes { get; set; } = 5;
        /// <summary>
        /// Globally enables latest client software download links in owned and tenant bots.
        /// </summary>
        /// <remarks>
        /// Missing configuration keeps the feature disabled, so the key is optional and never has to exist in
        /// <c>configuration.json</c> for the application to start. This startup value is only the initial state: after
        /// startup, runtime readers must consult <see cref="IClientDownloadAvailability.Snapshot" /> so a super-admin
        /// toggle takes effect immediately without an application restart. The switch is global and is never stored per
        /// tenant, per owned bot, or in users.db.
        /// </remarks>
        public bool LatestClientDownloadEnabled { get; set; }

        /// <summary>Initial global permission for test-account acquisition logs in the Telegram logger channel; defaults off.</summary>
        /// <remarks>Runtime readers use TrialAccountLoggingSettings.Snapshot. Applies to owned and tenant bots; never disables trials, local diagnostics or financial backups.</remarks>
        public bool TrialAccountLoggingEnabled { get; set; }

        /// <summary>Initial phone-verification requirement for all owned sales bots. Defaults to enabled.</summary>
        /// <remarks>Runtime checks use <see cref="PhoneVerificationSettings"/>. Tenant storefronts retain their existing requirements.</remarks>
        public bool OwnedPhoneVerificationRequired { get; set; } = true;

        /// <summary>Initial global permission for new normal-service account sales; missing configuration keeps existing sales open.</summary>
        /// <remarks>Runtime admission must read IServiceSalesAvailability, not this startup value. Existing invoices and funded work remain settleable after closure.</remarks>
        public bool NormalSaleEnabled { get; set; } = true;
        /// <summary>Initial global permission for new normal-service renewals, independent of normal sales; defaults open.</summary>
        /// <remarks>Shared by all owned and tenant bots through IServiceSalesAvailability; never a tenant preference.</remarks>
        public bool NormalRenewalEnabled { get; set; } = true;
        /// <summary>Initial global permission for new national-service account sales; defaults open.</summary>
        /// <remarks>All storefronts use the same live IServiceSalesAvailability snapshot after startup.</remarks>
        public bool NationalSaleEnabled { get; set; } = true;
        /// <summary>Initial global permission for new national-service renewals, independent of national sales; defaults open.</summary>
        /// <remarks>Closing admission does not cancel accepted invoices, committed debits or started renewal recovery.</remarks>
        public bool NationalRenewalEnabled { get; set; } = true;
        /// <summary>Initial global permission for new sales of all unlimited fair-usage plans; defaults open.</summary>
        /// <remarks>Catalog audience restrictions still apply; a tenant owner cannot override this global switch.</remarks>
        public bool UnlimitedSaleEnabled { get; set; } = true;
        /// <summary>Initial global permission for new unlimited-service renewals, independent of unlimited sales; defaults open.</summary>
        /// <remarks>Runtime readers use IServiceSalesAvailability; existing paid/started work retains its settlement path.</remarks>
        public bool UnlimitedRenewalEnabled { get; set; } = true;
        /// <summary>
        /// Globally requests premium visuals (Telegram custom emoji and semantic button colours) for configured owned
        /// bots.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The key is optional and defaults to <c>false</c>, so an older <c>configuration.json</c> keeps the classic
        /// owned-bot UI and never blocks startup. This is a startup-bound value: it is read once when the host is built
        /// and read again after an application restart, so changing production configuration may require a service
        /// restart according to the existing <see cref="AppConfig"/> lifetime. It is deliberately not written back at
        /// runtime by any Telegram failure; a definitive Telegram rejection is recorded only in the ephemeral runtime
        /// capability circuit.
        /// </para>
        /// <para>
        /// This switch is global for owned bots only and is never stored per bot or in users.db. Tenant storefronts have
        /// their own persisted <c>TenantPremiumUiEnabled</c> preference and are never affected by this value.
        /// </para>
        /// </remarks>
        public bool OwnedBotPremiumUiEnabled { get; set; }
        public BotInstanceConfig SalesAssistantBot { get; set; } = new();
        public string BotToken { get; set; }
        public string IpnSecretKey { get; set; }
        public string SupportAccount { get; set; }
        public string MainChannel { get; set; }
        public string LoggerChannel { get; set; }
        public bool UserActivityLogEnabled { get; set; } = true;
        public string UserActivityLogLevel { get; set; } = "Information";
        public string UserActivityLogFilePath { get; set; } = "./Data/Logs/user-activity-{shamsiDate}.jsonl";
        public int UserActivityLogMaxExceptionDepth { get; set; } = 1;
        /// <summary>
        /// Enables the aggregate Saturday 00:01 Tehran usage chart sent to the central logger channel.
        /// </summary>
        /// <remarks>
        /// The default is disabled so older configuration files do not unexpectedly start scheduled delivery.
        /// Manual super-admin weekly and 30-day usage commands remain available regardless of this flag.
        /// </remarks>
        public bool WeeklyUsageReportEnabled { get; set; }
        /// <summary>
        /// Enables the append-only daily diagnostic file that captures warning, error, and critical application logs.
        /// </summary>
        /// <remarks>
        /// This file is independent from the compact user-activity JSONL audit trail. It is intended for operational
        /// troubleshooting and never contains bot tokens, API keys, cookies, or webhook secrets.
        /// </remarks>
        public bool ErrorFileLogEnabled { get; set; } = true;
        /// <summary>
        /// Minimum Microsoft.Extensions.Logging level written to the daily diagnostic file.
        /// </summary>
        /// <remarks>
        /// The default <c>Warning</c> records operational problems without copying normal information-level traffic.
        /// Accepted values use the standard <see cref="Microsoft.Extensions.Logging.LogLevel"/> names.
        /// </remarks>
        public string ErrorFileLogMinimumLevel { get; set; } = "Warning";
        /// <summary>
        /// UTF-8 append-only diagnostic file path. The <c>{shamsiDate}</c> placeholder is expanded using Tehran time.
        /// </summary>
        public string ErrorFileLogFilePath { get; set; } = "./Data/Logs/errors-{shamsiDate}.log";
        public string UserDatabasePath { get; set; } = "./Data/users.db";
        public string CredentialsDatabasePath { get; set; } = "./Data/credentials.db";
        public int BroadcastDelayMs { get; set; } = 250;
        public int BroadcastMaxRetryCount { get; set; } = 3;
        public int BroadcastQueueCapacity { get; set; } = 10000;
        /// <summary>
        /// Global owned-bot referral settings used by registration, settlement, reporting, and reconciliation.
        /// </summary>
        /// <remarks>
        /// Referral relationships are global across every owned bot. Bot identifiers are retained only for
        /// attribution and never partition relationship uniqueness or reward eligibility.
        /// </remarks>
        public ReferralOptions Referral { get; set; } = new();
        /// <summary>
        /// Maximum duration, in seconds, allowed for one Telegram bot startup probe such as <c>getMe</c> or
        /// command-menu configuration.
        /// </summary>
        /// <remarks>
        /// A transient probe timeout does not stop receiver creation. The runtime starts the receiver optimistically
        /// and repeats identity and command initialization in the background. Values are clamped to five through
        /// sixty seconds. Token registration and forced-join capability checks also retain this configured budget;
        /// owner-panel token refresh instead has an independent two-second foreground budget and memory-only cache.
        /// </remarks>
        public int TelegramBotStartupProbeTimeoutSeconds { get; set; } = 12;
        /// <summary>Global maximum simultaneously executing Telegram updates, from 1 to 256.</summary>
        public int TelegramUpdateMaxConcurrency { get; set; } = 16;
        /// <summary>Maximum unfinished durable inbox rows, from 1 to 100000; full admission applies backpressure.</summary>
        public int TelegramUpdateQueueCapacity { get; set; } = 1000;
        /// <summary>Shutdown drain deadline in seconds, from 1 to 600, before cooperative handler cancellation.</summary>
        public int TelegramUpdateShutdownDrainSeconds { get; set; } = 90;
        public bool HttpsEnabled { get; set; } = true;
        public int HttpsPort { get; set; } = 443;
        public int HttpPort { get; set; } = 80;
        public string HttpsCertificatePath { get; set; } = "./Data/tofanservice.ir cf15years/cert.crt";
        public string HttpsCertificateKeyPath { get; set; } = "./Data/tofanservice.ir cf15years/private.key";
        public string HttpsCertificatePfxPath { get; set; }
        public string HttpsCertificatePassword { get; set; }
        public string NowPaymentApiKey { get; set; }
        public string NowPaymentJwtToken { get; set; }
        public string NowPaymentEmail { get; set; }
        public string NowPaymentPassword { get; set; }
        public string NowpaymentPriceCurrency { get; set; } = "usdtbsc";
        public string NowpaymentPayCurrency { get; set; } = "trx";
        public long NowpaymentUsdIrtFallbackPrice { get; set; } = 1800000;
        /// <summary>
        /// Explicit unit for the legacy NOWPayments USDT fallback. The default is Rial so an existing
        /// configuration containing 1800000 without this new key retains its historical 180000 Toman meaning.
        /// </summary>
        public string NowpaymentUsdIrtFallbackPriceUnit { get; set; } = "rial";
        public string XuiApiVersionMode { get; set; } = "auto";
        public string XuiV3ApiBaseUrl { get; set; }
        public string XuiV3ApiRootPath { get; set; } = string.Empty;
        public string XuiV3ApiToken { get; set; }
        public string XuiV3SubLinkBaseUrl { get; set; }
        public string XuiV3ServicePlansPath { get; set; } = "./Data/xui-v3-service-plans.json";
        /// <summary>
        /// Maximum time, in seconds, that one HTTP attempt against the XUI v3 panel may run before it is treated as a
        /// transient panel timeout.
        /// </summary>
        public int XuiV3RequestTimeoutSeconds { get; set; } = 60;

        /// <summary>
        /// Overall wall-clock budget, in fractional seconds, for ONE user-facing foreground XUI v3 read.
        /// </summary>
        /// <remarks>
        /// The budget spans every attempt, all backoff, and response reading for a single logical request, so a slow
        /// panel cannot hold an interactive Telegram lane for the full provider-oriented timeout across four retries.
        /// The transport clamps the effective value to at most fifteen seconds; values that are missing, zero, or
        /// negative keep the twelve-second default. Sub-second values are allowed so tests can exercise the budget
        /// deterministically with millisecond windows (for example <c>0.04</c> equals forty milliseconds).
        /// </remarks>
        public double XuiV3ForegroundReadTimeoutSeconds { get; set; } = 12;
        /// <summary>
        /// Number of additional attempts used for transient XUI v3 transport failures such as TLS record errors,
        /// request timeouts, HTTP 429, and HTTP 5xx gateway errors.
        /// </summary>
        public int XuiV3TransientRetryCount { get; set; } = 3;
        /// <summary>
        /// Initial delay, in milliseconds, before retrying a transient XUI v3 API failure.
        /// </summary>
        public int XuiV3TransientRetryBaseDelayMs { get; set; } = 1500;
        /// <summary>
        /// Maximum retry delay, in milliseconds, used when exponential backoff is applied to transient XUI v3 API
        /// failures.
        /// </summary>
        public int XuiV3TransientRetryMaxDelayMs { get; set; } = 12000;
        /// <summary>
        /// Number of minutes an explicit account link-change confirmation remains valid before it is closed safely.
        /// </summary>
        public int XuiV3LinkChangeConfirmationMinutes { get; set; } = 10;
        /// <summary>
        /// Number of seconds between scans for XUI link-change operations that require automatic recovery.
        /// </summary>
        public int XuiV3LinkChangeRecoveryPollSeconds { get; set; } = 30;
        /// <summary>
        /// Maximum number of foreground and background attempts made for the same saved link-change identity.
        /// </summary>
        public int XuiV3LinkChangeRecoveryMaxAttempts { get; set; } = 12;
        /// <summary>
        /// Maximum exponential-backoff delay, in seconds, before retrying an ambiguous XUI link change.
        /// </summary>
        public int XuiV3LinkChangeRecoveryMaxDelaySeconds { get; set; } = 900;
        /// <summary>
        /// Exclusive processing lease, in seconds, used to prevent concurrent workers from mutating one XUI client.
        /// </summary>
        public int XuiV3LinkChangeLeaseSeconds { get; set; } = 300;
        /// <summary>
        /// Enables the existing once-daily time-expiry reminder for XUI v3 accounts.
        /// </summary>
        public bool AccountExpiryReminderEnabled { get; set; } = true;
        /// <summary>
        /// Tehran-local whole hour, from 0 through 23, at which the time-expiry reminder runs.
        /// </summary>
        public int AccountExpiryReminderHourIran { get; set; } = 8;
        /// <summary>
        /// Positive whole-day offsets before account expiry that should produce the existing time reminder.
        /// </summary>
        public int[] AccountExpiryReminderDays { get; set; } = new[] { 7, 3, 1 };
        /// <summary>
        /// Enables durable 80, 90, and 99 percent XUI v3 traffic-consumption reminders.
        /// </summary>
        /// <remarks>
        /// The default is disabled so older configuration files do not begin sending a new class of customer
        /// notification until the deployment explicitly opts in.
        /// </remarks>
        public bool VolumeExpirationReminderEnabled { get; set; }
        /// <summary>
        /// Number of minutes between complete XUI v3 client-list scans for volume reminders.
        /// </summary>
        /// <remarks>
        /// Valid enabled values are 5 through 1440 minutes. Each scan uses one panel list request rather than one
        /// request per client; 30 minutes is the production default for balancing freshness and panel load.
        /// </remarks>
        public int VolumeExpirationReminderIntervalMinutes { get; set; } = 30;
        /// <summary>
        /// Number of days a missing XUI client reminder row must remain unobserved before safe cleanup may delete it.
        /// </summary>
        /// <remarks>
        /// Cleanup still requires a successful complete panel list proving the numeric client id is absent and never
        /// removes an active or claimed Telegram delivery. The value must be positive; 30 days is the default.
        /// </remarks>
        public int XuiV3VolumeReminderStateRetentionDays { get; set; } = 30;
        public string NowpaymentSuccessUrl { get; set; }
        public string NowpaymentCancelUrl { get; set; }
        public string NowpaymentIpnUrl { get; set; }
        /// <summary>
        /// Enables creation of new NOWPayments cryptocurrency invoices across owned and tenant bots.
        /// </summary>
        /// <remarks>
        /// This startup-bound value initializes the live gateway snapshot. Super-admin changes update that snapshot
        /// and this JSON key without rebinding the options object. Disabling never stops IPN or existing settlement.
        /// </remarks>
        public bool NowPaymentsEnabled { get; set; }
        /// <summary>
        /// Enables creation of new HooshPay rial invoices across owned and tenant bots.
        /// </summary>
        /// <remarks>
        /// This startup-bound value initializes the live gateway snapshot. Super-admin changes update that snapshot
        /// and this JSON key immediately. Existing payment rows remain verifiable and settleable after disablement;
        /// a missing configuration key initializes the gateway as disabled.
        /// </remarks>
        public bool HooshPayEnabled { get; set; }
        public string HooshPayApiKey { get; set; }
        public string HooshPayIpnSecretKey { get; set; }
        public string HooshPayBaseUrl { get; set; } = "https://pay.hooshnet.com";
        public string HooshPayIpnUrl { get; set; }
        public string HooshPayReturnUrl { get; set; }
        /// <summary>
        /// Enables creation of new Tetraminator rial invoices across owned and tenant bots.
        /// </summary>
        /// <remarks>
        /// This startup-bound value initializes the live gateway snapshot. Super-admin changes update that snapshot
        /// and this JSON key immediately. Existing payment rows remain verifiable and settleable after disablement.
        /// </remarks>
        public bool TetraminatorEnabled { get; set; }
        /// <summary>
        /// Base API URL used for Tetraminator invoice creation and payment inquiry requests.
        /// </summary>
        public string TetraminatorApiBaseUrl { get; set; } = "https://api.tetraminator.com/v1";
        /// <summary>
        /// Secret Tetraminator API key sent through the <c>X-API-KEY</c> header.
        /// </summary>
        /// <remarks>This value must never be included in Telegram messages, logs, or persisted raw request JSON.</remarks>
        public string TetraminatorApiKey { get; set; }
        /// <summary>
        /// Public callback endpoint called by Tetraminator after a successful payment.
        /// </summary>
        public string TetraminatorCallbackUrl { get; set; }
        /// <summary>
        /// Maximum duration in seconds for one Tetraminator HTTP request.
        /// </summary>
        public int TetraminatorRequestTimeoutSeconds { get; set; } = 30;
        /// <summary>
        /// Number of additional retries for read-only Tetraminator payment inquiries.
        /// </summary>
        /// <remarks>Invoice creation is never retried because that provider operation has no idempotency key.</remarks>
        public int TetraminatorInquiryRetryCount { get; set; } = 3;
        /// <summary>
        /// Minimum invoice amount in Iranian toman offered through Tetraminator.
        /// </summary>
        public long TetraminatorMinimumAmountToman { get; set; } = 50000;
        /// <summary>
        /// Enables creation of new UniquePay toman invoices across owned and tenant bots.
        /// </summary>
        /// <remarks>
        /// This startup-bound value initializes the live gateway snapshot. Super-admin changes update that snapshot
        /// and this JSON key immediately. Existing invoices remain eligible for polling and settlement while disabled;
        /// a missing key initializes the gateway as disabled.
        /// </remarks>
        public bool AtlasPayEnabled { get; set; } = false;
        public string AtlasPayApiKey { get; set; }
        /// <summary>
        /// Secret returned once by AtlasPay when the optional merchant webhook is registered.
        /// </summary>
        /// <remarks>
        /// The value authenticates <c>POST /atlaspay-webhook</c> with HMAC-SHA256. Configure it from the one-time
        /// <c>POST /webhook</c> response before setting <see cref="AtlasPayWebhookUrl"/> for per-order delivery.
        /// Signed receipts wake the authoritative inquiry; bounded periodic polling remains the fallback because
        /// AtlasPay does not retry callbacks. Never log, send to Telegram, or commit the secret to source control.
        /// </remarks>
        public string AtlasPayWebhookSecret { get; set; }
        /// <summary>
        /// Public HTTPS URL of this application's <c>POST /atlaspay-webhook</c> endpoint, sent as the optional
        /// per-order <c>webhookUrl</c> on every new AtlasPay wallet-charge or tenant invoice.
        /// </summary>
        /// <remarks>
        /// Leave empty to use the account-wide URL registered directly with AtlasPay (or polling if none exists).
        /// When set, <see cref="AtlasPayWebhookSecret"/> must hold the merchant's previously registered signing
        /// secret; the order override does not generate a new secret. Use the externally reachable HTTPS host.
        /// </remarks>
        public string AtlasPayWebhookUrl { get; set; }
        public string AtlasPayBaseUrl { get; set; } = "https://api.atlaspay.space/api/v1";
        public int AtlasPayRequestTimeoutSeconds { get; set; } = 15;
        public int AtlasPayInquiryRetryCount { get; set; } = 3;
        public int AtlasPayReconciliationIntervalSeconds { get; set; } = 30;
        public int AtlasPayReconciliationMaxAttempts { get; set; } = 50;
        public int AtlasPayReconciliationBatchSize { get; set; } = 50;

        /// <summary>
        /// Gets or sets the minimum number of seconds between two provider requests for the same AtlasPay payment when
        /// the customer presses the check button.
        /// </summary>
        /// <remarks>
        /// Admitted customer checks inquire the provider even when a signed webhook is configured. Callback receipts
        /// also trigger immediate inquiries, while bounded automatic polling recovers notifications that AtlasPay never
        /// retries. The cooldown is measured from the last inquiry so repeated button presses cannot bypass the
        /// provider rate limit. Values are clamped to 0..3600 seconds; 0 disables the cooldown. While active, the
        /// customer sees local state and no financial state changes.
        /// </remarks>
        public int AtlasPayManualCheckMinIntervalSeconds { get; set; } = 10;

        /// <summary>
        /// Gets or sets whether tenant card-to-card PURCHASES immediately receive a temporary 1 GB / 1 day account
        /// while the owner still reviews the payment receipt.
        /// </summary>
        /// <remarks>
        /// Defaults to <c>false</c>, so deploying this change does not alter production behavior until an operator
        /// explicitly enables it. When disabled, tenant card-to-card receipts follow the original flow exactly: the
        /// owner approves, and only then is the purchased account created.
        ///
        /// Only <c>PaymentProvider == "tenant_card"</c> with <see cref="TenantBotOrderKinds.Purchase"/> is affected.
        /// Renewals and every automatic gateway (AtlasPay, HooshPay, Tetraminator, UniquePay, NOWPayments) and owned-bot
        /// wallet payments are never affected, because a provisional downgrade of an existing account would be
        /// destructive.
        /// </remarks>
        public bool TenantCardProvisionalDeliveryEnabled { get; set; } = false;
        public bool UniquePayEnabled { get; set; }
        /// <summary>
        /// Official UniquePay API host used for generic invoice creation and inquiry endpoints.
        /// </summary>
        public string UniquePayBaseUrl { get; set; } = "https://uniquepay.top";
        /// <summary>
        /// Secret UniquePay business bearer token.
        /// </summary>
        /// <remarks>This value must never be displayed, partially masked, stored on payment rows, or written to logs.</remarks>
        public string UniquePayBusinessToken { get; set; }
        /// <summary>
        /// Public platform return endpoint given to UniquePay for redirecting a customer after payment.
        /// </summary>
        /// <remarks>
        /// This browser-return URL is separate from <see cref="UniquePayCallbackUrl"/>. It is only a lookup trigger;
        /// the application always calls <c>/api/check-invoice</c> before applying a financial change.
        /// </remarks>
        public string UniquePayReturnUrl { get; set; }
        /// <summary>
        /// Public HTTPS endpoint that receives UniquePay's bot-gateway payment notification.
        /// </summary>
        /// <remarks>
        /// The callback is an unsigned trigger and is never accepted as payment proof. The application locates the
        /// saved invoice by its merchant hash and performs an authoritative <c>/api/check-invoice</c> request before
        /// any wallet credit or tenant fulfillment.
        /// </remarks>
        public string UniquePayCallbackUrl { get; set; }
        /// <summary>
        /// UniquePay fee percentage displayed to customers and verified against provider inquiry data.
        /// </summary>
        /// <remarks>
        /// The provider business setting decides whether the buyer (<c>user</c>/<c>buyer</c>) or <c>owner</c> pays
        /// this fee. The public create-invoice API has no fee-payer field, so changing that party must be done in the
        /// UniquePay panel.
        /// </remarks>
        public decimal UniquePayFeePercent { get; set; } = 12m;
        /// <summary>
        /// Maximum duration, in seconds, for one UniquePay HTTP attempt.
        /// </summary>
        public int UniquePayRequestTimeoutSeconds { get; set; } = 30;
        /// <summary>
        /// Number of additional attempts allowed for transient, read-only UniquePay invoice inquiries.
        /// </summary>
        /// <remarks>UniquePay invoice creation is never retried automatically.</remarks>
        public int UniquePayInquiryRetryCount { get; set; } = 3;
        /// <summary>
        /// Number of seconds between background scans for due pending UniquePay invoices.
        /// </summary>
        public int UniquePayReconciliationIntervalSeconds { get; set; } = 30;
        /// <summary>
        /// Maximum number of automatic background inquiries allowed for one UniquePay invoice.
        /// </summary>
        /// <remarks>
        /// Callback, browser-return, customer-check, and super-admin checks remain available after this limit. The
        /// bound prevents abandoned invoices from being queried indefinitely.
        /// </remarks>
        public int UniquePayReconciliationMaxAttempts { get; set; } = 12;
        /// <summary>
        /// Maximum exponential-backoff delay, in seconds, between automatic UniquePay inquiries.
        /// </summary>
        public int UniquePayReconciliationMaxDelaySeconds { get; set; } = 900;
        /// <summary>
        /// Maximum number of due UniquePay rows processed during one reconciliation scan.
        /// </summary>
        public int UniquePayReconciliationBatchSize { get; set; } = 50;
        /// <summary>
        /// Enables synchronization of XUI v3 account lifecycle events with the Gozargah website API.
        /// </summary>
        public bool GozargahSiteSyncEnabled { get; set; }
        /// <summary>Days to retain terminal website outbox history; positive, default 30. Latest successful account state is always kept.</summary>
        public int GozargahSiteSyncRetentionDays { get; set; } = 30;
        /// <summary>
        /// Days to retain Delivered tenant-order notification rows before the maintenance cleanup removes them.
        /// </summary>
        /// <remarks>
        /// Must be positive; the default is 30. Pending, Processing, DeliveryUncertain, ManualReview, and
        /// FailedPermanent rows are never candidates for cleanup and remain available for diagnostics.
        /// </remarks>
        public int TenantOrderNotificationRetentionDays { get; set; } = 30;
        /// <summary>
        /// API endpoint used for all Gozargah website actions. The API expects the action name in the JSON body.
        /// </summary>
        public string GozargahSiteApiBaseUrl { get; set; } = "https://api.gozargah.network/api.php";
        /// <summary>
        /// Bearer token used when calling the Gozargah website API. This secret must never be written to logs.
        /// </summary>
        public string GozargahSiteApiKey { get; set; }
        /// <summary>
        /// Enables the "Gozargah site wallet" payment method inside bot account purchase and renewal flows.
        /// </summary>
        public bool GozargahSiteWalletPaymentsEnabled { get; set; }
        /// <summary>
        /// Enables realtime create-order sync events after XUI v3 account creation succeeds.
        /// </summary>
        public bool GozargahSiteRealtimeCreateSyncEnabled { get; set; } = true;
        /// <summary>
        /// Enables realtime update-order sync events after XUI v3 renewal, edit, or link-change succeeds.
        /// </summary>
        public bool GozargahSiteRealtimeUpdateSyncEnabled { get; set; } = true;
        /// <summary>
        /// Enables realtime delete-order sync events after XUI v3 account deletion succeeds.
        /// </summary>
        public bool GozargahSiteRealtimeDeleteSyncEnabled { get; set; } = true;
        public string Iransocks5 { get; set; }
        public string AbanTetherTrxUrl { get; set; }
        public string AbanTetherUsdtUrl { get; set; }

        public string ZibalMerchantCode { get; set; }
        public long BackupChannel { get; set; }
        public string[] IosTutorial { get; set; }
        public string[] AndroidTutorial { get; set; }
        public string[] WindowsTutorial { get; set; }

        public List<string> ChannelIds { get; set; }

        public List<PriceConfig> PriceColleagues { get; set; }
        public List<PriceConfig> PriceCommon { get; set; }

        public List<PriceConfig> Price { get; set; }
    }

    public class PriceConfig
    {
        public string DurationName { get; set; }
        public int Traffic { get; set; }
        public int Price { get; set; }
        public string Duration { get; set; }
        public string FakeDescription { get; set; }

    }

}
