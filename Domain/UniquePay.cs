using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Adminbot.Domain.Logging;
using Adminbot.Domain.Payments;
using Adminbot.Infrastructure.Payments;
using Adminbot.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Telegram.Bot;

namespace Adminbot.Domain;

/// <summary>
/// Durable users.db record for one UniquePay owned-wallet charge or tenant storefront invoice.
/// </summary>
/// <remarks>
/// <see cref="HashId"/> is the merchant idempotency and lookup identity sent to UniquePay. The bearer token is never
/// persisted. Settlement requires a fresh authoritative inquiry whose identity, toman amount, configured fee-payer
/// contract, and paid flag pass <see cref="UniquePayPaymentVerifier"/>.
/// </remarks>
public sealed class UniquePayPaymentInfo
{
    /// <summary>Internal users.db primary key.</summary>
    [Key]
    public int Id { get; set; }

    /// <summary>Globally unique merchant hash sent to both UniquePay create and check operations.</summary>
    public string HashId { get; set; }

    /// <summary>Provider reference returned after invoice creation; stored as text because the API returns numeric and string forms.</summary>
    public string RefId { get; set; }

    /// <summary>UniquePay-hosted payment URL delivered only to the intended customer.</summary>
    public string PaymentLink { get; set; }

    /// <summary>Local source-of-truth wallet credit or tenant order amount in Iranian toman, excluding gateway fees.</summary>
    public long BaseAmountToman { get; set; }

    /// <summary>Invoice amount most recently reported by UniquePay in Iranian toman.</summary>
    public long? ProviderAmountToman { get; set; }

    /// <summary>Gateway fee in Iranian toman most recently reported by UniquePay.</summary>
    public long? ProviderFeeToman { get; set; }

    /// <summary>Fee percentage snapshotted when the invoice was created; expected to be 12 for current business rules.</summary>
    public decimal FeePercent { get; set; } = 12m;

    /// <summary>
    /// Provider fee payer; verified responses may report buyer aliases <c>user</c>/<c>buyer</c> or <c>owner</c>.
    /// </summary>
    public string FeePayer { get; set; }

    /// <summary>Provider invoice currency; verified responses may use <c>IRT</c> or <c>toman</c>.</summary>
    public string Currency { get; set; }

    /// <summary>Latest local provider payment state: pending, paid, or failed verification.</summary>
    public string PaymentStatus { get; set; } = UniquePayStatuses.Pending;

    /// <summary>
    /// Durable lifecycle state of the single allowed mutating create-invoice attempt.
    /// </summary>
    /// <remarks>
    /// This state is independent of <see cref="PaymentStatus"/>. In particular, an ambiguous HTTP 5xx or transport
    /// result remains read-only-inquiry eligible while never authorizing another create POST.
    /// </remarks>
    public string CreationState { get; set; } = UniquePayCreationStates.Ambiguous;

    /// <summary>
    /// Number of create-invoice POST attempts reserved for this merchant hash; safe rows must never exceed one.
    /// </summary>
    public int CreationAttemptCount { get; set; }

    /// <summary>UTC time persisted before the one permitted create-invoice POST can reach the provider.</summary>
    public DateTime? CreationAttemptedAtUtc { get; set; }

    /// <summary>
    /// UTC time when creation became definitively created or failed; null means the POST outcome remains ambiguous.
    /// </summary>
    public DateTime? CreationResolvedAtUtc { get; set; }

    /// <summary>
    /// Sanitized create-only result code retained even when later inquiry attempts update <see cref="ErrorCode"/>.
    /// </summary>
    public string CreationErrorCode { get; set; }

    /// <summary>Latest value of UniquePay's informational <c>isVerified</c> field.</summary>
    public bool IsProviderVerified { get; set; }

    /// <summary>Telegram user id of the owned-wallet payer or tenant customer.</summary>
    public long TelegramUserId { get; set; }

    /// <summary>Telegram chat id used for invoice and best-effort settlement notifications.</summary>
    public long ChatId { get; set; }

    /// <summary>Optional Telegram message id containing the payment buttons.</summary>
    public long? TelMsgId { get; set; }

    /// <summary>Internal owned or tenant bot id that originated the invoice.</summary>
    /// <summary>Immutable wallet-charge origin type; historical rows default to owned. Tenant origin never grants owned referral rewards.</summary>
    public string WalletOriginBotType { get; set; } = BotInstanceTypes.Owned;
    /// <summary>Immutable numeric BotFather identity of a tenant-origin wallet invoice; null for legacy or owned rows.</summary>
    public long? WalletOriginTelegramBotId { get; set; }
    public string BotId { get; set; } = BotContextAccessor.DefaultBotId;

    /// <summary>Originating bot username captured for safe audit attribution.</summary>
    public string BotUsername { get; set; } = BotContextAccessor.DefaultBotId;

    /// <summary>Payment target: owned wallet charge or tenant purchase/renew order.</summary>
    public string PaymentPurpose { get; set; } = TenantBotPaymentPurposes.WalletCharge;

    /// <summary>Nullable users.db tenant order primary key used only for tenant storefront payments.</summary>
    public int? TenantBotOrderId { get; set; }

    /// <summary>Nullable Telegram id of the tenant owner whose profit is credited after fulfillment.</summary>
    public long? TenantOwnerTelegramUserId { get; set; }

    /// <summary>
    /// Sanitized bot-gateway form payload retained for audit, including merchant hash, amount, return, and callback
    /// URLs; it never contains the bearer token.
    /// </summary>
    public string RawRequestJson { get; set; }

    /// <summary>Latest provider JSON response retained for protected diagnostics.</summary>
    public string RawResponseJson { get; set; }

    /// <summary>UTC time of the latest authoritative <c>check-invoice</c> attempt.</summary>
    public DateTime? LastInquiryAtUtc { get; set; }

    /// <summary>
    /// UTC time when bounded recovery polling should next inspect this pending row; null means automatic polling has
    /// stopped while explicit callback, return, customer, and admin checks remain allowed.
    /// </summary>
    public DateTime? NextInquiryAtUtc { get; set; }

    /// <summary>
    /// Total number of read-only provider inquiries recorded for the invoice across worker and explicit triggers; the
    /// configured recovery cap uses this value only to stop future automatic scans.
    /// </summary>
    public int InquiryAttemptCount { get; set; }

    /// <summary>UTC time when the local payment row was first persisted.</summary>
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    /// <summary>UTC time of the latest local payment state change.</summary>
    public DateTime? UpdatedAtUtc { get; set; }

    /// <summary>UTC time when an authoritative UniquePay inquiry first passed all paid checks.</summary>
    public DateTime? PaidAtUtc { get; set; }

    /// <summary>UTC time when owned-wallet credit or tenant fulfillment completed.</summary>
    public DateTime? SettledAtUtc { get; set; }

    /// <summary>Exactly-once settlement marker; for tenant rows it represents successful shared fulfillment.</summary>
    public bool IsAddedToBalance { get; set; }

    /// <summary>
    /// Whether a configured super-admin credited this owned wallet before UniquePay officially confirmed payment.
    /// Tenant orders can never set this flag.
    /// </summary>
    public bool IsProvisionallyApproved { get; set; }

    /// <summary>UTC time when the owned-wallet provisional credit was durably recorded.</summary>
    public DateTime? ProvisionalApprovedAtUtc { get; set; }

    /// <summary>Telegram user id of the configured super-admin who approved the provisional wallet credit.</summary>
    public long? ProvisionalApprovedByTelegramUserId { get; set; }

    /// <summary>
    /// UTC time when an authoritative inquiry later confirmed a provisionally credited payment without applying a
    /// second wallet or ledger mutation.
    /// </summary>
    public DateTime? ProviderConfirmedAfterProvisionalAtUtc { get; set; }

    /// <summary>
    /// Durable settlement claim state used to prevent concurrent worker, return, and customer-check processors from
    /// repeating wallet credit or tenant fulfillment.
    /// </summary>
    public string SettlementState { get; set; } = UniquePaySettlementStates.Pending;

    /// <summary>Non-secret unique id of the current settlement attempt, retained for crash and operator diagnosis.</summary>
    public string SettlementAttemptId { get; set; }

    /// <summary>UTC time when the current durable settlement claim was acquired.</summary>
    public DateTime? SettlementStartedAtUtc { get; set; }

    /// <summary>Wallet balance in toman before owned credit or tenant-owner profit settlement.</summary>
    public long? BalanceBefore { get; set; }

    /// <summary>Wallet balance in toman after owned credit or tenant-owner profit settlement.</summary>
    public long? BalanceAfter { get; set; }

    /// <summary>Stable, non-secret provider or verification error code.</summary>
    public string ErrorCode { get; set; }

    /// <summary>Protected operational error detail that must not be copied verbatim to customer messages.</summary>
    public string ErrorMessage { get; set; }

    /// <summary>UTC time when the current repeated reconciliation error was last sent to the logger channel.</summary>
    public DateTime? LastErrorLoggedAtUtc { get; set; }

    /// <summary>UTC time when successful payment settlement was reported to the central payment logger.</summary>
    public DateTime? SuccessLoggedAtUtc { get; set; }

    /// <summary>
    /// Creates an unsaved pending UniquePay row for an owned-bot wallet charge.
    /// </summary>
    /// <param name="telegramUserId">Numeric Telegram id of the shared wallet owner.</param>
    /// <param name="chatId">Telegram chat id to receive the payment link and settlement message.</param>
    /// <param name="baseAmountToman">Wallet credit amount in Iranian toman, excluding the 12% gateway fee; must be positive.</param>
    /// <param name="feePercent">Fee percentage snapshotted from global configuration, normally 12.</param>
    /// <returns>An unsaved row with a unique merchant hash and no provider credential.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when amount or fee is outside its valid financial range.</exception>
    public static UniquePayPaymentInfo CreateWalletCharge(
        long telegramUserId,
        long chatId,
        long baseAmountToman,
        decimal feePercent)
    {
        if (baseAmountToman <= 0)
            throw new ArgumentOutOfRangeException(nameof(baseAmountToman), "UniquePay wallet charge must be positive.");
        if (feePercent < 0 || feePercent > 100)
            throw new ArgumentOutOfRangeException(nameof(feePercent), "UniquePay fee percent must be between zero and 100.");

        var payment = new UniquePayPaymentInfo
        {
            HashId = CreateHashId(telegramUserId),
            TelegramUserId = telegramUserId,
            ChatId = chatId,
            BaseAmountToman = baseAmountToman,
            FeePercent = feePercent,
            PaymentPurpose = TenantBotPaymentPurposes.WalletCharge,
            BotId = BotContextAccessor.CurrentBotId,
            BotUsername = BotContextAccessor.CurrentBotUsername,
            PaymentStatus = UniquePayStatuses.Pending,
            NextInquiryAtUtc = DateTime.UtcNow,
            CreatedAtUtc = DateTime.UtcNow
        };
        payment.BeginCreationAttempt(payment.CreatedAtUtc);
        return payment;
    }

    /// <summary>
    /// Generates the merchant hash used as UniquePay's create/check identity.
    /// </summary>
    /// <param name="telegramUserId">Telegram payer id used only for operational correlation, never authentication.</param>
    /// <returns>A globally unique, non-secret ASCII hash id.</returns>
    public static string CreateHashId(long telegramUserId)
        => $"TelBotUnique-{DateTime.UtcNow:yyyyMMddHHmmss}-{telegramUserId}-{Guid.NewGuid():N}";

    /// <summary>
    /// Applies a successful create response without marking the invoice paid.
    /// </summary>
    /// <param name="response">UniquePay response containing the matching hash, reference, and hosted link.</param>
    public void Apply(UniquePayCreateInvoiceResponse response)
    {
        if (response == null)
            return;
        RefId = response.RefId ?? RefId;
        PaymentLink = response.PaymentLink ?? PaymentLink;
        RawResponseJson = response.RawResponseJson ?? RawResponseJson;
        var now = DateTime.UtcNow;
        CreationState = UniquePayCreationStates.Created;
        CreationResolvedAtUtc = now;
        CreationErrorCode = null;
        UpdatedAtUtc = now;
    }

    /// <summary>
    /// Records one authoritative inquiry observation and schedules the next pending scan.
    /// </summary>
    /// <param name="response">UniquePay check response, which may represent pending or paid state.</param>
    /// <param name="nextInquiryAtUtc">
    /// Optional UTC time for the next bounded recovery inquiry. Pass <c>null</c> after the configured automatic-attempt
    /// limit; callback, browser-return, and explicit customer/admin checks can still inspect the invoice.
    /// </param>
    /// <remarks>
    /// This method records provider observations only. It never credits a wallet or fulfills a tenant order; callers
    /// must run <see cref="UniquePayPaymentVerifier"/> and the appropriate idempotent settlement service afterward.
    /// </remarks>
    /// <example>
    /// <code>
    /// payment.Apply(checkResponse, nextInquiryAtUtc: null);
    /// </code>
    /// </example>
    public void Apply(UniquePayCheckInvoiceResponse response, DateTime? nextInquiryAtUtc)
    {
        InquiryAttemptCount++;
        LastInquiryAtUtc = DateTime.UtcNow;
        NextInquiryAtUtc = nextInquiryAtUtc;
        RawResponseJson = response?.RawResponseJson ?? RawResponseJson;
        if (response?.Invoice != null)
        {
            // A hash-addressed GET that returns a concrete invoice proves that the earlier ambiguous POST committed.
            CreationState = UniquePayCreationStates.Created;
            CreationResolvedAtUtc ??= DateTime.UtcNow;
            CreationErrorCode = null;
            // Public check-invoice responses normally identify the invoice through invoice.id, not root refId.
            RefId ??= !string.IsNullOrWhiteSpace(response.RefId)
                ? response.RefId
                : response.Invoice.InvoiceId;
            ProviderAmountToman = response.Invoice.Amount;
            ProviderFeeToman = response.Invoice.Fee;
            Currency = response.Invoice.Currency;
            FeePayer = response.Invoice.FeePayer;
            IsProviderVerified = response.Invoice.IsVerified;
            PaymentStatus = response.Invoice.IsPaid ? UniquePayStatuses.Paid : UniquePayStatuses.Pending;
        }
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>
    /// Durably reserves the one permitted create-invoice mutation before any provider network call can begin.
    /// </summary>
    /// <param name="attemptedAtUtc">
    /// UTC time recorded in users.db before the POST. The caller must save the payment row before invoking UniquePay.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a create attempt was already reserved for this payment, preventing accidental mutation replay.
    /// </exception>
    /// <remarks>
    /// A crash after this state is saved but before bytes reach the provider is intentionally treated as ambiguous.
    /// Recovery may use only <c>check-invoice</c>; it must never guess that the POST was not sent.
    /// </remarks>
    /// <example>
    /// <code>
    /// payment.BeginCreationAttempt(DateTime.UtcNow);
    /// context.Add(payment);
    /// await context.SaveChangesAsync(cancellationToken);
    /// // Only now may the single create-invoice POST be called.
    /// </code>
    /// </example>
    public void BeginCreationAttempt(DateTime attemptedAtUtc)
    {
        if (CreationAttemptCount != 0 || CreationAttemptedAtUtc.HasValue)
            throw new InvalidOperationException("UniquePay create-invoice mutation has already been reserved.");

        CreationState = UniquePayCreationStates.Attempting;
        CreationAttemptCount = 1;
        CreationAttemptedAtUtc = attemptedAtUtc;
        CreationResolvedAtUtc = null;
        CreationErrorCode = null;
        UpdatedAtUtc = attemptedAtUtc;
    }

    /// <summary>
    /// Records the result classification of the one create-invoice POST without ever scheduling another POST.
    /// </summary>
    /// <param name="definitiveFailure">
    /// <c>true</c> only when local configuration or an authoritative non-transient provider rejection proves that no
    /// usable invoice was created; <c>false</c> for timeout, disconnect, 5xx, rate limit, or malformed success data.
    /// </param>
    /// <param name="sanitizedErrorCode">
    /// Credential-free HTTP/provider or local error category. Response bodies, hashes, and tokens must not be passed.
    /// </param>
    /// <param name="observedAtUtc">UTC time when the single attempt returned or failed locally.</param>
    /// <remarks>
    /// Ambiguous results remain locked to GET-only reconciliation and keep <see cref="CreationResolvedAtUtc"/> null.
    /// Definitive failures terminate automatic reconciliation through the caller's payment/schedule transition.
    /// </remarks>
    public void RecordCreationFailure(
        bool definitiveFailure,
        string sanitizedErrorCode,
        DateTime observedAtUtc)
    {
        CreationState = definitiveFailure
            ? UniquePayCreationStates.Failed
            : UniquePayCreationStates.Ambiguous;
        CreationErrorCode = string.IsNullOrWhiteSpace(sanitizedErrorCode)
            ? (definitiveFailure ? "create_failed" : "create_ambiguous")
            : sanitizedErrorCode.Trim();
        CreationResolvedAtUtc = definitiveFailure ? observedAtUtc : null;
        UpdatedAtUtc = observedAtUtc;
    }

    /// <summary>Records a single failed UniquePay create attempt for a wallet top-up or direct tenant order.</summary>
    /// <param name="failure">Exception from creation only, never delivery; its raw message and response body are not logged or copied.</param>
    /// <param name="intervalSeconds">Configured read-only inquiry interval in seconds, clamped to 10–3600.</param>
    /// <param name="observedAtUtc">UTC time of the failed attempt, used as the inquiry scheduling anchor.</param>
    /// <returns>True only for a definitive rejection. Otherwise the original hash is eligible for bounded read-only checks.</returns>
    /// <exception cref="InvalidOperationException">The create attempt has already resolved or was never reserved.</exception>
    /// <remarks>Save this state on the original payment before reporting failure. Does not change amount, issue an invoice,
    /// authorize delivery or credit either wallet. A Telegram failure after invoice creation is not a provider failure.</remarks>
    /// <example><code>var rejected = payment.RecordCreateException(error, config.UniquePayReconciliationIntervalSeconds, DateTime.UtcNow);</code></example>
    internal bool RecordCreateException(Exception failure, int intervalSeconds, DateTime observedAtUtc)
    {
        if (CreationState != UniquePayCreationStates.Attempting || IsAddedToBalance)
            throw new InvalidOperationException("Only a reserved, unresolved invoice can record a create failure.");
        var rejected = UniquePay.IsDefinitiveCreateFailure(failure);
        var code = failure is UniquePayApiException { StatusCode: > 0 } api
            ? api.StatusCode.ToString(CultureInfo.InvariantCulture)
            : rejected ? "create_failed" : "create_ambiguous";
        RecordCreationFailure(rejected, code, observedAtUtc);
        ErrorCode = code;
        ErrorMessage = rejected ? "UniquePay rejected invoice creation." : "UniquePay invoice creation unconfirmed; inquiry only.";
        PaymentStatus = rejected ? UniquePayStatuses.Failed : UniquePayStatuses.Pending;
        NextInquiryAtUtc = rejected ? null : observedAtUtc.AddSeconds(Math.Clamp(intervalSeconds, 10, 3600));
        return rejected;
    }
}

/// <summary>
/// Durable lifecycle values for the exactly-once UniquePay invoice-creation mutation.
/// </summary>
/// <remarks>
/// These values describe only the create POST. Payment proof remains exclusively in authoritative inquiry data and
/// <see cref="UniquePayStatuses"/>; a <see cref="Created"/> value does not mean paid.
/// </remarks>
public static class UniquePayCreationStates
{
    /// <summary>The single POST was reserved durably and may have reached the provider.</summary>
    public const string Attempting = "attempting";

    /// <summary>A valid create response or a later hash inquiry proved that the provider invoice exists.</summary>
    public const string Created = "created";

    /// <summary>The single POST had a timeout, disconnect, 5xx, rate-limit, or malformed/incomplete success result.</summary>
    public const string Ambiguous = "ambiguous";

    /// <summary>An authoritative non-transient rejection proved that automatic inquiry should stop.</summary>
    public const string Failed = "failed";

    /// <summary>GET-only reconciliation exhausted its configured budget without proving invoice existence.</summary>
    public const string ManualReview = "manual_review";

    /// <summary>
    /// Determines whether an explicit read-only inquiry is safe for a creation lifecycle.
    /// </summary>
    /// <param name="state">Persisted creation state; null legacy values are treated as ambiguous and recoverable.</param>
    /// <returns>
    /// <c>false</c> only for a definitive failed create. Manual-review rows remain explicitly GET-checkable but are
    /// excluded from the automatic worker query.
    /// </returns>
    public static bool IsReadOnlyInquiryAllowed(string state)
        => !string.Equals(state, Failed, StringComparison.Ordinal);
}

/// <summary>
/// Local UniquePay status constants used by settlement and reconciliation guards.
/// </summary>
public static class UniquePayStatuses
{
    /// <summary>Invoice exists locally but has not passed an authoritative paid inquiry.</summary>
    public const string Pending = "pending";

    /// <summary>Authoritative inquiry passed all identity, toman amount, fee-payer, fee, and payment checks.</summary>
    public const string Paid = "paid";

    /// <summary>Invoice creation or authoritative verification failed and no financial side effect is permitted.</summary>
    public const string Failed = "failed";

    /// <summary>Provider explicitly reported that the unpaid invoice expired.</summary>
    public const string Expired = "expired";

    /// <summary>Provider explicitly reported that the unpaid invoice was cancelled.</summary>
    public const string Cancelled = "cancelled";

    /// <summary>Compatibility alias for verification failures, which are represented by terminal <c>failed</c>.</summary>
    public const string VerificationFailed = Failed;

    /// <summary>
    /// Checks whether the local status represents an authoritatively verified paid invoice.
    /// </summary>
    /// <param name="status">Local payment status; null and unknown values are rejected.</param>
    /// <returns><c>true</c> only for exact case-insensitive <c>paid</c>.</returns>
    public static bool IsPaid(string status)
        => UniquePayVerificationPolicy.IsPaidStatus(status);

    /// <summary>
    /// Determines whether a local UniquePay status must no longer be polled automatically.
    /// </summary>
    /// <param name="status">Local status stored in users.db; null and unknown values remain non-terminal.</param>
    /// <returns><c>true</c> for failed, expired, or cancelled; otherwise <c>false</c>.</returns>
    public static bool IsTerminal(string status)
        => UniquePayVerificationPolicy.IsTerminalStatus(status);

    /// <summary>
    /// Maps optional provider lifecycle fields to a safe terminal local state without treating them as payment proof.
    /// </summary>
    /// <param name="invoice">
    /// Invoice returned by the official inquiry. Current public documentation omits lifecycle fields, so null/unknown
    /// values remain pending; only explicit terminal values are recognized.
    /// </param>
    /// <returns>Expired, cancelled, failed, or <c>null</c> when the invoice should remain pending.</returns>
    public static string GetProviderTerminalStatus(UniquePayInvoiceData invoice)
        => invoice == null
            ? null
            : UniquePayVerificationPolicy.MapProviderTerminalStatus(
                invoice.IsPaid,
                invoice.IsExpired,
                invoice.IsCancelled,
                invoice.IsCanceled,
                invoice.PaymentStatus,
                invoice.ProviderStatus);
}

/// <summary>
/// Durable UniquePay settlement-claim states used across owned-wallet and tenant-order financial boundaries.
/// </summary>
public static class UniquePaySettlementStates
{
    /// <summary>No settlement processor currently owns the paid row.</summary>
    public const string Pending = "pending";

    /// <summary>A processor durably claimed the row before performing an external wallet or XUI side effect.</summary>
    public const string Processing = "processing";

    /// <summary>All required local financial or fulfillment effects were persisted.</summary>
    public const string Settled = "settled";

    /// <summary>A processor crashed or became ambiguous after claiming the row; automatic replay is fail-closed.</summary>
    public const string ManualReview = "manual_review";
}

/// <summary>
/// Verifies UniquePay inquiry identity, toman currency, configured fee-payer amount model, fee, and paid state.
/// </summary>
public static class UniquePayPaymentVerifier
{
    /// <summary>
    /// Applies the fail-closed financial verification rules for one UniquePay inquiry.
    /// </summary>
    /// <param name="payment">
    /// Local users.db invoice containing immutable merchant hash, base amount in toman, and fee percentage snapshot.
    /// </param>
    /// <param name="response">Authoritative provider response returned by <c>/api/check-invoice</c>.</param>
    /// <param name="errorCode">Stable non-secret rejection code, or <c>null</c> when verification succeeds.</param>
    /// <returns><c>true</c> only when the invoice is paid and every financial/identity invariant matches.</returns>
    /// <remarks>
    /// <c>isVerified</c> is intentionally informational because UniquePay documentation marks it as a future feature.
    /// The root <c>hashId</c> echo is compared whenever present, while production responses that omit it remain bound
    /// to the locally persisted create-time reference through <c>invoice.id</c>.
    /// UniquePay production responses use both <c>IRT</c>/<c>toman</c> and buyer aliases <c>buyer</c>/<c>user</c>.
    /// Current responses keep <c>amount</c> equal to the base and expose the charged total through
    /// <c>payableAmount = base + buyer fee + uniqueAmount</c>. Legacy <c>buyer</c> responses without payable fields
    /// remain valid only when <c>amount - fee</c> equals the base. Owner-paid invoices never add the fee to payable.
    /// The allowed one-toman fee difference accounts only for provider rounding; no other mismatch is tolerated.
    /// </remarks>
    public static bool IsVerifiedPaid(
        UniquePayPaymentInfo payment,
        UniquePayCheckInvoiceResponse response,
        out string errorCode)
    {
        var result = payment == null || response == null
            ? PaymentVerificationResult.Rejected("provider_inquiry_unsuccessful")
            : UniquePayVerificationPolicy.VerifyInquiry(
                payment.HashId,
                payment.RefId,
                payment.BaseAmountToman,
                payment.FeePercent,
                response.Status,
                response.Code,
                response.Invoice != null,
                response.HashId,
                response.RefId,
                response.Invoice?.InvoiceId,
                response.Invoice?.Currency,
                response.Invoice?.FeePayer,
                response.Invoice?.Amount ?? 0,
                response.Invoice?.Fee ?? 0,
                response.Invoice?.PayableAmount,
                response.Invoice?.UniqueAmount,
                response.Invoice?.IsPaid ?? false);
        errorCode = result.ErrorCode;
        return result.IsVerified;
    }
}

/// <summary>
/// Host facade binding runtime configuration and latency telemetry to <see cref="UniquePayGatewayClient"/>.
/// </summary>
/// <remarks>
/// Creation is executed once because duplicate/ambiguous requests must be resolved by their merchant hash. Only
/// read-only inquiries retry transient HTTP and transport failures. The bearer token is never logged or persisted.
/// </remarks>
public sealed class UniquePay
{
    private readonly UniquePayGatewayClient _client;

    /// <summary>
    /// Creates the production UniquePay client from application configuration.
    /// </summary>
    /// <param name="configuration">Configuration containing UniquePay host, bearer token, timeout, and inquiry retry count.</param>
    public UniquePay(IConfiguration configuration)
        : this(configuration, null)
    {
    }

    /// <summary>
    /// Creates a UniquePay client with an injected HTTP transport for tests or custom runtime transport.
    /// </summary>
    /// <param name="configuration">Configuration containing startup UniquePay values; the token may be empty while disabled.</param>
    /// <param name="httpClient">Optional HTTP client whose ownership remains with the caller.</param>
    public UniquePay(IConfiguration configuration, HttpClient httpClient)
    {
        var config = configuration.Get<AppConfig>() ?? new AppConfig();
        var options = new UniquePayGatewayOptions(
            config.UniquePayBusinessToken,
            config.UniquePayBaseUrl,
            config.UniquePayRequestTimeoutSeconds,
            config.UniquePayInquiryRetryCount);
        _client = new UniquePayGatewayClient(
            options,
            httpClient,
            () => TelegramUpdateLatencyScope.Current?.Measure(TelegramUpdateStage.ProviderRead));
    }

    /// <summary>
    /// Creates one UniquePay invoice without automatic retry.
    /// </summary>
    /// <param name="hashId">Globally unique merchant hash already persisted in users.db.</param>
    /// <param name="amountToman">Base amount in Iranian toman strictly greater than 50,000.</param>
    /// <param name="redirectUrl">Absolute platform return URL containing the merchant hash as a lookup hint.</param>
    /// <param name="callbackUrl">Absolute platform unsigned callback URL containing the merchant hash.</param>
    /// <param name="cancellationToken">Cancellation token for the single create request.</param>
    /// <returns>A validated response containing matching hash id, provider reference, and payment link.</returns>
    public Task<UniquePayCreateInvoiceResponse> CreateInvoiceAsync(
        string hashId,
        long amountToman,
        string redirectUrl,
        string callbackUrl,
        CancellationToken cancellationToken = default)
        => _client.CreateInvoiceAsync(hashId, amountToman, redirectUrl, callbackUrl, cancellationToken);

    /// <summary>
    /// Reads the authoritative state and financial fields for one saved merchant hash.
    /// </summary>
    /// <param name="hashId">Exact merchant hash persisted before invoice creation.</param>
    /// <param name="cancellationToken">Cancellation token for bounded retry delays and HTTP attempts.</param>
    /// <returns>Parsed provider response to pass through <see cref="UniquePayPaymentVerifier"/> before settlement.</returns>
    public Task<UniquePayCheckInvoiceResponse> CheckInvoiceAsync(
        string hashId,
        CancellationToken cancellationToken = default)
        => _client.CheckInvoiceAsync(hashId, cancellationToken);

    /// <summary>
    /// Determines whether a failed create attempt is known not to have produced a usable provider invoice.
    /// </summary>
    /// <param name="exception">Exception raised by the one allowed create attempt.</param>
    /// <returns><c>true</c> for local config or definitive 4xx rejections; <c>false</c> for ambiguous results.</returns>
    public static bool IsDefinitiveCreateFailure(Exception exception)
        => UniquePayGatewayClient.IsDefinitiveCreateFailure(exception);
}

/// <summary>
/// Reconciles UniquePay callbacks and performs bounded recovery polling for missed provider notifications.
/// </summary>
/// <remarks>
/// The worker intentionally ignores the global creation switch: disabling UniquePay must not strand invoices that
/// customers received earlier. Automatic polling uses exponential backoff and a hard per-invoice attempt cap; callback,
/// return, customer-check, and admin triggers remain available afterward. Provider outages are logger-throttled.
/// </remarks>
public sealed class UniquePayReconciliationHostedService : BackgroundService
{
    /// <summary>Coordinates inquiries for the same invoice without blocking unrelated payment checks.</summary>
    private static readonly AsyncKeyedGate ReconciliationGate = new();
    private static readonly TimeSpan StaleSettlementClaimAge = TimeSpan.FromMinutes(30);
    private readonly AppConfig _configuration;
    /// <summary>Creates one independent users.db context per scan or authoritative inquiry.</summary>
    private readonly UserDbContextFactory _userDbContextFactory;
    private readonly UniquePay _uniquePay;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<UniquePayReconciliationHostedService> _logger;

    /// <summary>
    /// Creates the UniquePay callback coordinator and bounded recovery worker.
    /// </summary>
    /// <param name="configuration">Startup configuration containing interval, batch limits, and super-admin allow-list.</param>
    /// <param name="userDbContextFactory">
    /// Factory that creates an independent users.db context for each scan or inquiry, preventing the hosted worker
    /// from sharing EF Core operations with concurrent Telegram update handlers.
    /// </param>
    /// <param name="uniquePay">Authenticated read-only inquiry client.</param>
    /// <param name="scopeFactory">Creates an isolated service graph for each verified payment settlement.</param>
    /// <param name="logger">Operational logger used for throttled provider and verification failures.</param>
    /// <remarks>Payment processing owns fresh database contexts; the singleton recovery worker resolves scoped settlement services only within each attempt.</remarks>
    public UniquePayReconciliationHostedService(
        IConfiguration configuration,
        UserDbContextFactory userDbContextFactory,
        UniquePay uniquePay,
        IServiceScopeFactory scopeFactory,
        ILogger<UniquePayReconciliationHostedService> logger)
    {
        _configuration = configuration.Get<AppConfig>() ?? new AppConfig();
        _userDbContextFactory = userDbContextFactory ?? throw new ArgumentNullException(nameof(userDbContextFactory));
        _uniquePay = uniquePay;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    /// <summary>
    /// Runs bounded recovery scans for callbacks that may have been lost until application shutdown.
    /// </summary>
    /// <param name="stoppingToken">Host shutdown token.</param>
    /// <returns>A task representing the worker lifetime.</returns>
    /// <remarks>
    /// An unavailable token is tolerated while UniquePay has no scheduled rows. Once rows exist, the controlled
    /// configuration error is logged with throttling. Each row stops automatic scheduling at the configured cap but
    /// remains eligible for callback, return, customer-check, and admin-triggered authoritative inquiry.
    /// </remarks>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Clamp(
            _configuration.UniquePayReconciliationIntervalSeconds,
            10,
            3600));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ReconcileDueAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "UniquePay reconciliation scan failed.");
            }

            await Task.Delay(interval, stoppingToken);
        }
    }

    /// <summary>
    /// Reconciles one fair batch of due unsettled rows and provisional credits awaiting a final provider outcome.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for users.db, provider, and settlement work.</param>
    /// <returns>A task that completes after all selected rows have been inspected.</returns>
    /// <remarks>
    /// The payment-keyed gate serializes inquiries for one invoice, while each database operation owns an independent EF Core
    /// context. Before selecting due work, ambiguous create rows that exhausted the configured cap are moved once to
    /// creation-level manual review and their automatic schedule is cleared. Only rows below the cap with a due
    /// non-null schedule are selected. Callback, browser-return, customer, and admin triggers remain GET-only and
    /// available after automatic recovery polling stops.
    /// </remarks>
    /// <example>
    /// <code>
    /// await reconciliation.ReconcileDueAsync(cancellationToken);
    /// </code>
    /// </example>
    public async Task ReconcileDueAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var staleClaimBefore = now.Subtract(StaleSettlementClaimAge);
        var batchSize = Math.Clamp(_configuration.UniquePayReconciliationBatchSize, 1, 500);
        var maxAttempts = Math.Clamp(_configuration.UniquePayReconciliationMaxAttempts, 1, 100);
        var context = new UserWorkflowStore(_userDbContextFactory);

        var exhaustedAmbiguousIds = await context.ReadAsync(async db => await db.UniquePayPaymentInfos
            .AsNoTracking()
            .Where(x => (x.CreationState == UniquePayCreationStates.Attempting ||
                         x.CreationState == UniquePayCreationStates.Ambiguous ||
                         x.CreationState == null) &&
                        x.PaymentStatus != UniquePayStatuses.Paid &&
                        x.PaymentStatus != UniquePayStatuses.Failed &&
                        x.PaymentStatus != UniquePayStatuses.Expired &&
                        x.PaymentStatus != UniquePayStatuses.Cancelled &&
                        (x.InquiryAttemptCount >= maxAttempts || x.NextInquiryAtUtc == null))
            .OrderBy(x => x.Id)
            .Select(x => x.Id)
            .Take(25)
            .ToListAsync(cancellationToken));

        var exhaustedAmbiguousCount = await context.WriteAsync(async db => await db.UniquePayPaymentInfos
            .Where(x => (x.CreationState == UniquePayCreationStates.Attempting ||
                         x.CreationState == UniquePayCreationStates.Ambiguous ||
                         x.CreationState == null) &&
                        x.PaymentStatus != UniquePayStatuses.Paid &&
                        x.PaymentStatus != UniquePayStatuses.Failed &&
                        x.PaymentStatus != UniquePayStatuses.Expired &&
                        x.PaymentStatus != UniquePayStatuses.Cancelled &&
                        (x.InquiryAttemptCount >= maxAttempts || x.NextInquiryAtUtc == null))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.CreationState, UniquePayCreationStates.ManualReview)
                    .SetProperty(x => x.CreationErrorCode, "create_reconciliation_exhausted")
                    .SetProperty(x => x.NextInquiryAtUtc, (DateTime?)null)
                    .SetProperty(x => x.UpdatedAtUtc, now),
                cancellationToken));

        if (exhaustedAmbiguousCount > 0)
        {
            _logger.LogWarning(
                "UniquePay ambiguous creation recovery reached manual review. count={Count}, samplePaymentIds={PaymentIds}",
                exhaustedAmbiguousCount,
                string.Join(",", exhaustedAmbiguousIds));
        }

        // Persist the stopped schedule so old deployments with thousands of attempts no longer appear due in
        // operational database inspection. Null only disables automatic scans; explicit HTTP/Telegram triggers do
        // not consult NextInquiryAtUtc and therefore remain able to reconcile these invoices.
        await context.WriteAsync(async db => await db.UniquePayPaymentInfos
            .Where(x => x.InquiryAttemptCount >= maxAttempts &&
                        x.NextInquiryAtUtc != null &&
                        x.PaymentStatus != UniquePayStatuses.Paid &&
                        x.PaymentStatus != UniquePayStatuses.Failed &&
                        x.PaymentStatus != UniquePayStatuses.Expired &&
                        x.PaymentStatus != UniquePayStatuses.Cancelled)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.NextInquiryAtUtc, (DateTime?)null)
                    .SetProperty(x => x.UpdatedAtUtc, now),
                cancellationToken));

        var ids = await context.ReadAsync(async db => await db.UniquePayPaymentInfos
            .AsNoTracking()
            .Where(x => (!x.IsAddedToBalance ||
                         (x.IsProvisionallyApproved && x.ProviderConfirmedAfterProvisionalAtUtc == null)) &&
                        x.PaymentStatus != UniquePayStatuses.Failed &&
                        x.PaymentStatus != UniquePayStatuses.Expired &&
                        x.PaymentStatus != UniquePayStatuses.Cancelled &&
                        x.CreationState != UniquePayCreationStates.Failed &&
                        x.CreationState != UniquePayCreationStates.ManualReview &&
                        x.SettlementState != UniquePaySettlementStates.ManualReview &&
                        (x.SettlementState != UniquePaySettlementStates.Processing ||
                         x.SettlementStartedAtUtc == null ||
                         x.SettlementStartedAtUtc <= staleClaimBefore) &&
                        x.InquiryAttemptCount < maxAttempts &&
                        x.NextInquiryAtUtc != null &&
                        x.NextInquiryAtUtc <= now)
            .OrderBy(x => x.NextInquiryAtUtc)
            .ThenBy(x => x.Id)
            .Select(x => x.Id)
            .Take(batchSize)
            .ToListAsync(cancellationToken));

        foreach (var id in ids)
            await ReconcilePaymentAsync(id, "reconciliation-worker", cancellationToken);
    }

    /// <summary>
    /// Authoritatively checks and, when valid, settles one UniquePay row selected by internal id.
    /// </summary>
    /// <param name="paymentId">Internal users.db UniquePay row id, never a provider proof.</param>
    /// <param name="source">Safe trigger label used in financial audit logs.</param>
    /// <param name="cancellationToken">Cancellation token for provider, database, and fulfillment work.</param>
    /// <returns>
    /// Settlement result when paid; <see cref="NowPaymentsSettlementStatus.ProviderNotPaid"/> for pending/mismatch;
    /// or <see cref="NowPaymentsSettlementStatus.NotFound"/> when the local row no longer exists.
    /// </returns>
    /// <remarks>
    /// Interactive customer checks use this non-blocking method. Provider callback and browser-return requests use
    /// <see cref="ReconcileProviderTriggerAsync"/> so their HTTP response waits for a real inquiry. Neither path trusts
    /// callback data beyond locating the local row and both perform <c>/api/check-invoice</c>.
    /// </remarks>
    public async Task<NowPaymentsSettlementResult> ReconcilePaymentAsync(
        int paymentId,
        string source,
        CancellationToken cancellationToken = default)
        => await ReconcilePaymentAsync(
            paymentId,
            source,
            allowTerminalRecheck: false,
            cancellationToken);

    /// <summary>
    /// Waits for any in-flight inquiry and authoritatively reconciles a UniquePay provider callback or browser return.
    /// </summary>
    /// <param name="paymentId">
    /// Positive internal users.db UniquePay row id resolved from the invoice-specific merchant hash. It is never
    /// accepted directly from provider status or amount fields.
    /// </param>
    /// <param name="source">Safe audit source identifying callback or browser-return processing.</param>
    /// <param name="cancellationToken">Cancellation token for gate waiting, provider inquiry, persistence, and settlement.</param>
    /// <returns>
    /// The authoritative settlement outcome. ProviderNotPaid means the fresh official inquiry remained pending or
    /// failed validation; no callback payload can directly produce an Applied result.
    /// </returns>
    /// <remarks>
    /// Unlike an interactive customer check, a provider trigger waits for the reconciliation gate so the HTTP response
    /// is based on a real inquiry rather than lock contention. Duplicate callbacks remain idempotent through durable
    /// settlement markers and unique ledger keys.
    /// </remarks>
    /// <example>
    /// <code>
    /// var result = await reconciliation.ReconcileProviderTriggerAsync(
    ///     payment.Id, "provider-callback", cancellationToken);
    /// </code>
    /// </example>
    public async Task<NowPaymentsSettlementResult> ReconcileProviderTriggerAsync(
        int paymentId,
        string source,
        CancellationToken cancellationToken = default)
    {
        using var reconciliationLease = await ReconciliationGate.EnterAsync(paymentId.ToString(CultureInfo.InvariantCulture), cancellationToken);
        try
        {
            return await ReconcilePaymentCoreAsync(
                paymentId,
                source,
                allowTerminalRecheck: false,
                cancellationToken);
        }
        finally
        {
            reconciliationLease.Dispose();
        }
    }

    /// <summary>
    /// Authoritatively checks one UniquePay row with an optional super-admin recovery override for local terminal state.
    /// </summary>
    /// <param name="paymentId">Internal users.db UniquePay row id; it is only a lookup key, never payment proof.</param>
    /// <param name="source">Safe audit label for the worker, customer, return, or admin trigger.</param>
    /// <param name="allowTerminalRecheck">
    /// <c>true</c> only for a configured super-admin status check that must recover rows rejected by an older local
    /// validator. Provider terminal results remain authoritative and no local force-paid status is created.
    /// </param>
    /// <param name="cancellationToken">Cancellation token for provider, database, wallet, and tenant work.</param>
    /// <returns>Settlement outcome after an official inquiry, or ProviderNotPaid when no safe settlement is possible.</returns>
    /// <remarks>
    /// This overload bypasses only the local early-return guard. It still requires the current provider response to
    /// pass every identity, paid, currency, fee-payer, amount, and fee invariant before official settlement.
    /// </remarks>
    public async Task<NowPaymentsSettlementResult> ReconcilePaymentAsync(
        int paymentId,
        string source,
        bool allowTerminalRecheck,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var reconciliationLease = allowTerminalRecheck
            ? await ReconciliationGate.EnterAsync(paymentId.ToString(CultureInfo.InvariantCulture), cancellationToken)
            : ReconciliationGate.TryEnter(paymentId.ToString(CultureInfo.InvariantCulture));
        if (reconciliationLease == null) return NowPaymentsSettlementResult.ProviderNotPaid();
        try
        {
            return await ReconcilePaymentCoreAsync(paymentId, source, allowTerminalRecheck, cancellationToken);
        }
        finally
        {
            reconciliationLease.Dispose();
        }
    }

    /// <summary>Freshly checks a UniquePay invoice in the authenticated owner's exact selected storefront.</summary>
    /// <param name="paymentId">Positive users.db payment id reciprocally linked by the tenant order.</param>
    /// <param name="tenantBotId">Required internal id of the explicitly selected tenant store, not a Telegram bot id.</param>
    /// <param name="orderId">Required exact public tenant OrderId, not UniquePay HashId or provider reference.</param>
    /// <param name="ownerTelegramUserId">Positive authenticated Telegram update sender id.</param>
    /// <param name="cancellationToken">Cancels gate waiting, authorization, official inquiry and existing settlement.</param>
    /// <returns>Existing official settlement result; unauthorized, mismatched, unpaid and uncertain rows fail closed.</returns>
    /// <remarks>
    /// Ownership and reciprocal purpose/store/customer/amount links are loaded afresh while the same serialized
    /// reconciliation gate used by callbacks/workers is held. Local terminal caches may be rechecked without any
    /// provisional approval. A quarantined fulfillment tail may reopen only after both fresh full-payment proof and
    /// a durable current-inbox owner authorization for a definitive provisioning rejection, with no financial evidence.
    /// </remarks>
    /// <example><code>await reconciler.ReconcileTenantOrderByOwnerAsync(paymentId, selectedStoreId, publicOrderId, senderId, token);</code></example>
    /// <exception cref="OperationCanceledException">Gate waiting, provider or database work is cancelled.</exception>
    public async Task<NowPaymentsSettlementResult> ReconcileTenantOrderByOwnerAsync(int paymentId,
        string tenantBotId, string orderId, long ownerTelegramUserId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (paymentId <= 0) return NowPaymentsSettlementResult.NotFound();
        using var lease = await ReconciliationGate.EnterAsync(paymentId.ToString(CultureInfo.InvariantCulture), cancellationToken);
        await using var db = _userDbContextFactory.CreateDbContext();
        var order = await TenantBotService.ReadOwnerGatewayOrderAsync(db, tenantBotId, orderId, ownerTelegramUserId, cancellationToken);
        var payment = await db.UniquePayPaymentInfos.AsNoTracking().SingleOrDefaultAsync(x => x.Id == paymentId, cancellationToken);
        if (!TenantBotService.IsOwnerUniquePayLinkValid(order, payment)) return NowPaymentsSettlementResult.NotFound();
        if (order.IsFulfilled) return NowPaymentsSettlementResult.AlreadyAdded(order.OwnerBalanceAfter ?? 0);
        var authorization = TenantProvisioningRetryAuthorization.TryTelegramConfirmation(
            TenantProvisioningRetryAuthorizationKind.OwnerExplicit, ownerTelegramUserId, order.Id);
        var recoverRejectedClaim = payment.SettlementState == UniquePaySettlementStates.ManualReview &&
            payment.ErrorCode == "tenant_fulfillment_ambiguous" &&
            await TenantBotService.CanRecoverOwnerRejectedGatewayClaimAsync(_userDbContextFactory, order, authorization, cancellationToken);
        var result = await ReconcilePaymentCoreAsync(paymentId, TenantBotService.OwnerGatewayRecoverySource,
            allowTerminalRecheck: true, cancellationToken, authorization, recoverRejectedClaim);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>
    /// Performs the final authoritative UniquePay inquiry and, only when it remains safely pending, applies one
    /// super-admin provisional OWNED wallet credit before releasing the reconciliation gate.
    /// </summary>
    /// <param name="paymentId">Positive internal users.db UniquePay payment id selected by the admin callback.</param>
    /// <param name="approvedByTelegramUserId">Configured super-admin Telegram id persisted with the provisional audit.</param>
    /// <param name="notifyChatId">Optional owned-customer Telegram chat id; null uses the persisted payment chat.</param>
    /// <param name="source">Non-secret audit label identifying the final admin confirmation trigger.</param>
    /// <param name="cancellationToken">Cancellation token for provider, users.db, credentials.db, ledger, and Telegram work.</param>
    /// <returns>
    /// The official settlement result when the provider reports paid; the provisional settlement result when the
    /// refreshed row remains eligible; otherwise a non-mutating ProviderNotPaid, NotFound, or InvalidAmount result.
    /// </returns>
    /// <remarks>
    /// Holding the same reconciliation gate across inquiry and provisional claim prevents the periodic worker from
    /// starting another inquiry between the admin's final check and wallet claim. The refreshed row is loaded through
    /// an independent context; tenant orders, terminal/mismatched responses, malformed responses, and transport errors
    /// always fail closed.
    /// </remarks>
    /// <example>
    /// <code>
    /// var result = await reconciliation.ReconcileAndApplyProvisionalAsync(
    ///     payment.Id, adminTelegramId, payment.ChatId, "admin-provisional-confirm", cancellationToken);
    /// </code>
    /// </example>
    public async Task<NowPaymentsSettlementResult> ReconcileAndApplyProvisionalAsync(
        int paymentId,
        long approvedByTelegramUserId,
        long? notifyChatId,
        string source,
        CancellationToken cancellationToken = default)
    {
        if (paymentId <= 0 ||
            approvedByTelegramUserId <= 0 ||
            _configuration.AdminsUserIds?.Contains(approvedByTelegramUserId) != true)
        {
            return NowPaymentsSettlementResult.InvalidAmount();
        }

        using var reconciliationLease = await ReconciliationGate.EnterAsync(paymentId.ToString(CultureInfo.InvariantCulture), cancellationToken);
        try
        {
            var official = await ReconcilePaymentCoreAsync(
                paymentId,
                source,
                allowTerminalRecheck: true,
                cancellationToken);
            var context = new UserWorkflowStore(_userDbContextFactory);
            var payment = await context.ReadAsync(async db => await db.UniquePayPaymentInfos
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == paymentId, cancellationToken));
            if (payment == null)
                return NowPaymentsSettlementResult.NotFound();
            if (UniquePayStatuses.IsPaid(payment.PaymentStatus) || payment.IsAddedToBalance)
                return official;
            if (!UniquePaySettlementService.CanApplyProvisionalCredit(payment))
                return official;

            // Inquiry and claim stay serialized, while the settlement service's independent durable claim remains the
            // final exactly-once boundary against a concurrent return trigger or duplicate admin callback.
            await using var scope = _scopeFactory.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<UniquePaySettlementService>().ApplyProvisionalPaymentAsync(
                payment,
                approvedByTelegramUserId,
                notifyChatId,
                cancellationToken);
        }
        finally
        {
            reconciliationLease.Dispose();
        }
    }

    /// <summary>
    /// Performs one UniquePay inquiry while the reconciliation gate for that invoice is held.
    /// </summary>
    /// <param name="paymentId">Internal users.db UniquePay payment id.</param>
    /// <param name="source">Safe settlement trigger label.</param>
    /// <param name="allowTerminalRecheck">
    /// Whether a configured super-admin or freshly scoped owner may bypass only the local terminal-state early return
    /// and obtain fresh official provider data. All payment invariants remain mandatory.
    /// </param>
    /// <param name="cancellationToken">Cancellation token for provider and settlement operations.</param>
    /// <param name="retryAuthorization">Optional durable owner authorization constructed after fresh exact-store payment checks.</param>
    /// <param name="recoverRejectedClaim">True only when the owner entry point proved a quarantined provisioning attempt definitively rejected with no financial evidence.</param>
    /// <returns>Settlement result from the authoritative inquiry and downstream fulfillment.</returns>
    /// <remarks>
    /// Definitive creation failures are not queried automatically or interactively. Ambiguous and manual-review create
    /// states may be resolved only through <c>check-invoice</c>; an invoice object proves creation, while an absent or
    /// undocumented response cannot authorize another create mutation. Settlement continues through the existing
    /// wallet/tenant idempotency services only after full paid verification.
    /// </remarks>
    /// <example><code>await ReconcilePaymentCoreAsync(paymentId, "reconciliation-worker", false, token);</code></example>
    /// <exception cref="OperationCanceledException">Provider or settlement operations are cancelled.</exception>
    private async Task<NowPaymentsSettlementResult> ReconcilePaymentCoreAsync(
        int paymentId,
        string source,
        bool allowTerminalRecheck,
        CancellationToken cancellationToken,
        TenantProvisioningRetryAuthorization retryAuthorization = null,
        bool recoverRejectedClaim = false)
    {
        var context = new UserWorkflowStore(_userDbContextFactory);
        var payment = await context.ReadAsync(async db => await db.UniquePayPaymentInfos
            .FirstOrDefaultAsync(x => x.Id == paymentId, cancellationToken));
        if (payment == null)
            return NowPaymentsSettlementResult.NotFound();
        if (payment.IsAddedToBalance &&
            (!payment.IsProvisionallyApproved || payment.ProviderConfirmedAfterProvisionalAtUtc.HasValue))
        {
            return NowPaymentsSettlementResult.AlreadyAdded(payment.BalanceAfter ?? 0);
        }
        if (!UniquePayCreationStates.IsReadOnlyInquiryAllowed(payment.CreationState))
            return NowPaymentsSettlementResult.ProviderNotPaid();
        if ((!allowTerminalRecheck && UniquePayStatuses.IsTerminal(payment.PaymentStatus)) ||
            (string.Equals(payment.SettlementState, UniquePaySettlementStates.ManualReview, StringComparison.Ordinal) && !recoverRejectedClaim))
        {
            return NowPaymentsSettlementResult.ProviderNotPaid();
        }

        try
        {
            var response = await _uniquePay.CheckInvoiceAsync(payment.HashId, cancellationToken);
            payment.Apply(response, GetNextAutomaticInquiryAtUtc(payment.InquiryAttemptCount + 1));
            if (response.Invoice == null)
            {
                // No authoritative not-found contract is present in the checked-in provider documentation. A
                // structurally valid but invoice-less response therefore remains inconclusive and cannot prove that
                // the ambiguous POST did not commit.
                payment.ErrorCode = "provider_check_inconclusive";
                payment.ErrorMessage = "UniquePay inquiry did not return an authoritative invoice object.";
                payment.UpdatedAtUtc = DateTime.UtcNow;
                _logger.LogWarning(
                    "UniquePay inquiry retry detail: provider response was inconclusive. paymentId={PaymentId}, tenantOrderId={TenantOrderId}, attempt={Attempt}, creationState={CreationState}",
                    payment.Id,
                    payment.TenantBotOrderId,
                    payment.InquiryAttemptCount,
                    payment.CreationState);
                await context.SaveAsync(cancellationToken);
                return NowPaymentsSettlementResult.ProviderNotPaid();
            }

            var providerTerminalStatus = UniquePayStatuses.GetProviderTerminalStatus(response.Invoice);
            if (providerTerminalStatus != null)
            {
                payment.PaymentStatus = providerTerminalStatus;
                payment.NextInquiryAtUtc = null;
                payment.ErrorCode = $"provider_{providerTerminalStatus}";
                payment.ErrorMessage = "UniquePay reported a terminal unpaid invoice state.";
                payment.UpdatedAtUtc = DateTime.UtcNow;
                LogFailureWithThrottle(payment, "UniquePay reported a terminal unpaid invoice.", null);
                await context.SaveAsync(cancellationToken);
                return NowPaymentsSettlementResult.ProviderNotPaid();
            }

            var verified = UniquePayPaymentVerifier.IsVerifiedPaid(payment, response, out var errorCode);
            if (!verified)
            {
                payment.ErrorCode = string.Equals(errorCode, "provider_not_paid", StringComparison.Ordinal)
                    ? null
                    : errorCode;
                payment.ErrorMessage = payment.ErrorCode == null ? null : "UniquePay verification rejected provider data.";
                if (payment.ErrorCode != null)
                {
                    payment.PaymentStatus = UniquePayStatuses.Failed;
                    payment.NextInquiryAtUtc = null;
                    LogFailureWithThrottle(payment, "UniquePay payment verification mismatch.", null);
                }
                await context.SaveAsync(cancellationToken);
                return NowPaymentsSettlementResult.ProviderNotPaid();
            }

            // The documented check response exposes the provider identity as invoice.id and may omit root refId.
            payment.RefId ??= !string.IsNullOrWhiteSpace(response.RefId)
                ? response.RefId
                : response.Invoice.InvoiceId;
            payment.PaymentStatus = UniquePayStatuses.Paid;
            payment.PaidAtUtc ??= DateTime.UtcNow;
            payment.NextInquiryAtUtc = null;
            payment.ErrorCode = null;
            payment.ErrorMessage = null;
            payment.UpdatedAtUtc = DateTime.UtcNow;
            if (recoverRejectedClaim)
            {
                // Fresh provider proof permits only the definitively rejected fulfillment tail to resume.
                // No XUI attempt is reset: the existing durable coordinator owns the authorized next generation.
                payment.SettlementState = UniquePaySettlementStates.Pending;
                payment.SettlementAttemptId = null;
                payment.SettlementStartedAtUtc = null;
            }
            await context.SaveAsync(cancellationToken);

            if (string.Equals(
                    payment.PaymentPurpose,
                    TenantBotPaymentPurposes.TenantOrder,
                    StringComparison.OrdinalIgnoreCase))
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                return await scope.ServiceProvider.GetRequiredService<TenantBotService>().ApplyPaidTenantOrderAsync(payment, source, cancellationToken, retryAuthorization);
            }

            await using var settlementScope = _scopeFactory.CreateAsyncScope();
            return await settlementScope.ServiceProvider.GetRequiredService<UniquePaySettlementService>().ApplyOfficialPaymentAsync(
                payment,
                source,
                payment.ChatId,
                cancellationToken);
        }
        catch (Exception ex) when (ex is UniquePayApiException or HttpRequestException or InvalidOperationException)
        {
            payment.InquiryAttemptCount++;
            payment.LastInquiryAtUtc = DateTime.UtcNow;
            payment.NextInquiryAtUtc = GetNextAutomaticInquiryAtUtc(payment.InquiryAttemptCount);
            payment.ErrorCode = "provider_check_failed";
            payment.ErrorMessage = ex.Message;
            payment.UpdatedAtUtc = DateTime.UtcNow;
            _logger.LogWarning(
                ex,
                "UniquePay inquiry retry detail: provider request failed. paymentId={PaymentId}, tenantOrderId={TenantOrderId}, attempt={Attempt}, creationState={CreationState}, nextInquiryAtUtc={NextInquiryAtUtc}",
                payment.Id,
                payment.TenantBotOrderId,
                payment.InquiryAttemptCount,
                payment.CreationState,
                payment.NextInquiryAtUtc);
            await context.SaveAsync(cancellationToken);
            return NowPaymentsSettlementResult.ProviderNotPaid();
        }
    }

    /// <summary>
    /// Computes the next bounded automatic UniquePay recovery inquiry using exponential backoff.
    /// </summary>
    /// <param name="completedAttempts">
    /// Total authoritative inquiries already recorded for the local invoice, including worker and explicit triggers.
    /// Values at or above the configured maximum stop automatic scheduling.
    /// </param>
    /// <returns>
    /// The next UTC inquiry time, or <c>null</c> when the automatic-attempt cap has been reached. A null schedule does
    /// not block provider callback, browser return, customer check, or super-admin inquiry paths.
    /// </returns>
    /// <remarks>
    /// The base delay is <see cref="AppConfig.UniquePayReconciliationIntervalSeconds"/> and doubles after each pending
    /// observation up to <see cref="AppConfig.UniquePayReconciliationMaxDelaySeconds"/>. This keeps short recovery for
    /// dropped callbacks without continuously querying abandoned invoices.
    /// </remarks>
    /// <example>
    /// With a 30-second base and 900-second cap, pending attempts are scheduled after approximately 60, 120, 240,
    /// 480, then at most 900 seconds until the attempt limit is reached.
    /// </example>
    private DateTime? GetNextAutomaticInquiryAtUtc(int completedAttempts)
    {
        var maxAttempts = Math.Clamp(_configuration.UniquePayReconciliationMaxAttempts, 1, 100);
        if (completedAttempts >= maxAttempts)
            return null;

        var baseDelaySeconds = Math.Clamp(
            _configuration.UniquePayReconciliationIntervalSeconds,
            10,
            3600);
        var maxDelaySeconds = Math.Clamp(
            _configuration.UniquePayReconciliationMaxDelaySeconds,
            baseDelaySeconds,
            86400);
        var exponent = Math.Clamp(completedAttempts, 0, 20);
        var delaySeconds = Math.Min(maxDelaySeconds, baseDelaySeconds * Math.Pow(2, exponent));
        return DateTime.UtcNow.AddSeconds(delaySeconds);
    }

    /// <summary>
    /// Sends a transition/hourly-throttled terminal or verification logger-channel error for one payment.
    /// </summary>
    /// <param name="payment">Payment whose safe identifiers and amount are logged.</param>
    /// <param name="message">Non-secret failure category.</param>
    /// <param name="exception">Optional sanitized provider/transport exception.</param>
    /// <remarks>
    /// Per-attempt transport/inquiry failures use a separate local-only structured message and do not call this method.
    /// Repeated terminal or verification events are limited to one report per hour. The first terminal result after a
    /// provisional credit bypasses that throttle so the operator receives the required clawback-review alert.
    /// </remarks>
    private void LogFailureWithThrottle(
        UniquePayPaymentInfo payment,
        string message,
        Exception exception)
    {
        var now = DateTime.UtcNow;
        var mustReportProvisionalTerminalOutcome = payment.IsProvisionallyApproved &&
                                                   UniquePayStatuses.IsTerminal(payment.PaymentStatus) &&
                                                   !string.Equals(
                                                       payment.ErrorCode,
                                                       "provider_check_failed",
                                                       StringComparison.Ordinal);
        if (!mustReportProvisionalTerminalOutcome &&
            payment.LastErrorLoggedAtUtc.HasValue &&
            now - payment.LastErrorLoggedAtUtc.Value < TimeSpan.FromHours(1))
        {
            return;
        }

        payment.LastErrorLoggedAtUtc = now;
        var effectiveMessage = mustReportProvisionalTerminalOutcome
            ? message + " Provisional wallet credit was not reversed; human financial review is required."
            : message;
        _logger.LogError(
            exception,
            "{Message} paymentId={PaymentId}, tenantOrderId={TenantOrderId}, botId={BotId}, amountToman={AmountToman}, errorCode={ErrorCode}, provisional={Provisional}, approvedBy={ApprovedBy}",
            effectiveMessage,
            payment.Id,
            payment.TenantBotOrderId,
            payment.BotId,
            payment.BaseAmountToman,
            payment.ErrorCode,
            payment.IsProvisionallyApproved,
            payment.ProvisionalApprovedByTelegramUserId);
    }
}
