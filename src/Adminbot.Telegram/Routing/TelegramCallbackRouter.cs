using System.Text;
using Adminbot.Application.Routing;
using Adminbot.Telegram.Downloads;
using Adminbot.Telegram.Guides;

namespace Adminbot.Telegram.Routing;

/// <summary>
/// Closed routing families for legacy and modern Telegram inline callback payloads.
/// </summary>
/// <remarks>
/// Classifying a callback never grants authorization: callers must still verify bot family, sender, permissions,
/// store revision, and live pricing/catalog state before executing any state-mutating or financial operation (ADR-007).
/// </remarks>
public enum TelegramCallbackFamily
{
    /// <summary>Unrecognized, blank, or oversized callback payload.</summary>
    Unknown = 0,

    /// <summary>Inert premium-UI capability preview button (<c>PUI:preview</c>).</summary>
    PremiumUiPreview = 1,

    /// <summary>Software download navigation (<c>APPDL:menu</c>, <c>APPDL:happ</c>).</summary>
    ClientDownloadNavigation = 2,

    /// <summary>Software download platform fetch (<c>APPDL:android</c>, <c>ios</c>, <c>windows</c>).</summary>
    ClientDownloadPlatform = 3,

    /// <summary>Owned or tenant connection guide (<c>owned:tutorial:guide:*</c>, <c>TN:guide:*</c>).</summary>
    ConnectionGuide = 4,

    /// <summary>Owned built-in tutorial album (<c>owned:tutorial:*</c>).</summary>
    OwnedTutorial = 5,

    /// <summary>Tenant built-in tutorial album (<c>TN:tutorial:*</c>).</summary>
    TenantTutorial = 6,

    /// <summary>Apple mobileconfig APN profile flow (<c>IOSAPN:*</c>).</summary>
    AppleApn = 7,

    /// <summary>Owned renewal shortcut opening the customer's account list (<c>owned:renew:accounts</c>).</summary>
    OwnedRenewMyAccounts = 8,

    /// <summary>Owned wallet-charge shortcut (<c>wallet_charge</c>).</summary>
    WalletChargeShortcut = 9,

    /// <summary>Store-addressed tenant owner management action (<c>TBM:*</c>).</summary>
    TenantOwner = 10,

    /// <summary>Tenant customer storefront checkout/renewal/receipt action (<c>TN:*</c>).</summary>
    TenantCustomer = 11,

    /// <summary>Tenant customer wallet menu/top-up action (<c>TCW:*</c>).</summary>
    TenantCustomerWallet = 12,

    /// <summary>Super-admin tenant wallet approval control (<c>TWA:*</c>).</summary>
    TenantWalletAdmin = 13,

    /// <summary>Shared XUI v3 purchase, account management, or renewal action (<c>x3:*</c>).</summary>
    XuiV3 = 14,

    /// <summary>Super-admin XUI v3 issuance flow (<c>x3admin:*</c>).</summary>
    XuiV3Admin = 15,

    /// <summary>Super-admin provisional card manual-review control (<c>tcpm:*</c>).</summary>
    ProvisionalManualReview = 16,

    /// <summary>Super-admin renewal manual-review control (<c>x3mr:*</c>).</summary>
    RenewalManualReview = 17,

    /// <summary>Super-admin public-channel post composer control (<c>cpp:*</c>).</summary>
    ChannelPost = 18,

    /// <summary>Super-admin global sales/renewal toggle (<c>sales:*</c>).</summary>
    SalesControl = 19,

    /// <summary>Super-admin trial-logging toggle (<c>triallog:*</c>).</summary>
    TrialLogControl = 20,

    /// <summary>Super-admin owned phone-verification toggle (<c>phoneverify:*</c>).</summary>
    PhoneVerificationControl = 21,

    /// <summary>Super-admin payment gateway toggle (<c>gw:*</c>).</summary>
    GatewayAdmin = 22,

    /// <summary>Super-admin software download toggle (<c>cdl:*</c>).</summary>
    ClientDownloadAdmin = 23,

    /// <summary>Super-admin Telegram API endpoint control (<c>tep:*</c>).</summary>
    EndpointAdmin = 24,

    /// <summary>Broadcast status or scope selection (<c>broadcast_status_*</c>, <c>broadcast_scope_*</c>).</summary>
    BroadcastAdmin = 25,

    /// <summary>Wallet ledger pagination or detail view (<c>ledger:*</c>).</summary>
    WalletLedger = 26,

    /// <summary>Manual gateway/crypto payment verification callback (<c>hpchk_*</c>, <c>tmchk_*</c>, <c>upchk_*</c>, <c>apchk_*</c>, <c>check_*_payment_*</c>, <c>settle_crypto_partial_*</c>).</summary>
    PaymentVerification = 27
}

/// <summary>
/// Routing classification of one inline callback distinguishing repeatable presentation navigation from stateful or
/// financial actions (ADR-007).
/// </summary>
/// <param name="Family">Recognized callback family.</param>
/// <param name="IsRepeatableNavigation">
/// <c>true</c> when tapping the button repeatedly is read-only side navigation that must preserve active purchase or
/// renewal state.
/// </param>
/// <param name="RequiresAuthorityRevalidation">
/// <c>true</c> when the handler must revalidate actor, bot/store ownership, permissions, revision, or live price before
/// applying any effect.
/// </param>
public readonly record struct TelegramCallbackClassification(
    TelegramCallbackFamily Family,
    bool IsRepeatableNavigation,
    bool RequiresAuthorityRevalidation);

/// <summary>
/// Pure classifier and compatibility helpers for Telegram callbacks and owned entry reply-keyboard labels.
/// </summary>
public static class TelegramCallbackRouter
{
    /// <summary>Inert callback data used for Telegram Premium UI capability previews.</summary>
    public const string PremiumUiPreviewCallback = "PUI:preview";

    /// <summary>Owned-bot callback opening the customer's renewable account list.</summary>
    public const string OwnedRenewMyAccountsCallback = "owned:renew:accounts";

    /// <summary>Owned-bot wallet-charge shortcut callback.</summary>
    public const string WalletChargeShortcutCallback = "wallet_charge";

    /// <summary>
    /// Checks whether a callback payload is non-empty and within Telegram's 64-byte UTF-8 limit.
    /// </summary>
    /// <param name="data">Candidate callback payload string.</param>
    /// <returns><c>true</c> when non-empty and at most 64 UTF-8 bytes; otherwise <c>false</c>.</returns>
    public static bool IsWithinCallbackPayloadLimit(string? data) =>
        !string.IsNullOrEmpty(data) &&
        Encoding.UTF8.GetByteCount(data) <= TenantOwnerCallbackEnvelope.MaxCallbackBytes;

    /// <summary>
    /// Checks whether a shared <c>x3:</c> callback action initiates a tenant account renewal that must remain inside
    /// the tenant storefront flow rather than falling into the owned wallet flow.
    /// </summary>
    /// <param name="action">Compact <c>x3:</c> action segment parsed from Telegram callback data.</param>
    /// <returns>
    /// <c>true</c> for <c>aren</c>, <c>asren</c>, <c>auren</c>, or <c>rgo</c>; otherwise <c>false</c>.
    /// </returns>
    /// <remarks>
    /// Routing helper only; grants no account ownership, management, or renewal authority.
    /// </remarks>
    /// <example>
    /// <code>
    /// if (TelegramCallbackRouter.IsTenantRenewCallbackAction(xuiCallback.Action)) { ... }
    /// </code>
    /// </example>
    public static bool IsTenantRenewCallbackAction(string? action) =>
        string.Equals(action, "aren", StringComparison.Ordinal) ||
        string.Equals(action, "asren", StringComparison.Ordinal) ||
        string.Equals(action, "auren", StringComparison.Ordinal) ||
        string.Equals(action, "rgo", StringComparison.Ordinal);

    /// <summary>
    /// Checks whether an owned-bot customer text message is one of the legacy entry/reset reply-keyboard buttons that
    /// must pass the same phone-verification admission gate as <c>/start</c>.
    /// </summary>
    /// <param name="text">Raw Telegram message text.</param>
    /// <returns>
    /// <c>true</c> for <c>عضو شدم!</c>, <c>🏠منو</c>, <c>لغو</c>, or <c>منوی اصلی</c>; otherwise <c>false</c>.
    /// </returns>
    public static bool IsOwnedEntryMenuAction(string? text) =>
        text is "عضو شدم!" or "🏠منو" or "لغو" or "منوی اصلی";

    /// <summary>
    /// Classifies an incoming callback data string into its routing family and repeatability/authority contract.
    /// </summary>
    /// <param name="data">Untrusted callback payload string from Telegram.</param>
    /// <returns>
    /// A <see cref="TelegramCallbackClassification"/> describing the callback family, whether it is repeatable side
    /// navigation, and whether authority/state revalidation is required.
    /// </returns>
    /// <remarks>
    /// Payloads exceeding 64 UTF-8 bytes or matching no known family return <see cref="TelegramCallbackFamily.Unknown"/>
    /// with <c>RequiresAuthorityRevalidation = true</c> so unknown payloads fail closed.
    /// </remarks>
    /// <example>
    /// <code>
    /// var route = TelegramCallbackRouter.Classify(callbackQuery.Data);
    /// </code>
    /// </example>
    public static TelegramCallbackClassification Classify(string? data)
    {
        if (!IsWithinCallbackPayloadLimit(data))
            return new TelegramCallbackClassification(TelegramCallbackFamily.Unknown, false, true);

        if (string.Equals(data, PremiumUiPreviewCallback, StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.PremiumUiPreview, true, false);

        if (ClientDownloadCallbacks.TryParseNavigation(data, out _))
            return new TelegramCallbackClassification(TelegramCallbackFamily.ClientDownloadNavigation, true, false);

        if (ClientDownloadCallbacks.TryParse(data, out _))
            return new TelegramCallbackClassification(TelegramCallbackFamily.ClientDownloadPlatform, true, false);

        if (data!.StartsWith(ConnectionGuidePresenter.OwnedPrefix, StringComparison.Ordinal) ||
            data.StartsWith(ConnectionGuidePresenter.TenantPrefix, StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.ConnectionGuide, true, false);

        if (data.StartsWith("owned:tutorial:", StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.OwnedTutorial, true, false);

        if (data.StartsWith("TN:tutorial:", StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.TenantTutorial, true, false);

        if (data.StartsWith("IOSAPN:", StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.AppleApn, false, true);

        if (string.Equals(data, OwnedRenewMyAccountsCallback, StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.OwnedRenewMyAccounts, false, true);

        if (string.Equals(data, WalletChargeShortcutCallback, StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.WalletChargeShortcut, false, true);

        if (data.StartsWith(TenantOwnerCallbackEnvelope.Prefix, StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.TenantOwner, false, true);

        if (data.StartsWith("TN:", StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.TenantCustomer, false, true);

        if (data.StartsWith("TCW:", StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.TenantCustomerWallet, false, true);

        if (data.StartsWith("TWA:", StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.TenantWalletAdmin, false, true);

        if (data.StartsWith("x3:", StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.XuiV3, false, true);

        if (data.StartsWith("x3admin:", StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.XuiV3Admin, false, true);

        if (data.StartsWith("tcpm:", StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.ProvisionalManualReview, false, true);

        if (data.StartsWith("x3mr:", StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.RenewalManualReview, false, true);

        if (data.StartsWith("cpp:", StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.ChannelPost, false, true);

        if (data.StartsWith("sales:", StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.SalesControl, false, true);

        if (data.StartsWith("triallog:", StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.TrialLogControl, false, true);

        if (data.StartsWith("phoneverify:", StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.PhoneVerificationControl, false, true);

        if (data.StartsWith("gw:", StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.GatewayAdmin, false, true);

        if (data.StartsWith("cdl:", StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.ClientDownloadAdmin, false, true);

        if (data.StartsWith("tep:", StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.EndpointAdmin, false, true);

        if (data.StartsWith("broadcast_status_", StringComparison.Ordinal) ||
            data.StartsWith("broadcast_scope_", StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.BroadcastAdmin, false, true);

        if (data.StartsWith("ledger:", StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.WalletLedger, false, true);

        if (data.StartsWith("check_crypto_payment_", StringComparison.Ordinal) ||
            data.StartsWith("settle_crypto_partial_", StringComparison.Ordinal) ||
            data.StartsWith("check_hooshpay_payment_", StringComparison.Ordinal) ||
            data.StartsWith("hpchk_", StringComparison.Ordinal) ||
            data.StartsWith("tmchk_", StringComparison.Ordinal) ||
            data.StartsWith("upchk_", StringComparison.Ordinal) ||
            data.StartsWith("apchk_", StringComparison.Ordinal))
            return new TelegramCallbackClassification(TelegramCallbackFamily.PaymentVerification, false, true);

        return new TelegramCallbackClassification(TelegramCallbackFamily.Unknown, false, true);
    }
}
