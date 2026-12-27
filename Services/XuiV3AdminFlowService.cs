using Adminbot.Domain;
using Adminbot.Domain.Logging;
using Adminbot.Domain.Pricing;
using Adminbot.Utils;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;
using Microsoft.Extensions.Logging;
using System.Text;
using Telegram.Bot.Exceptions;

/// <summary>
/// Handles super-admin XuiV3 operations: creating accounts for users, renewing accounts,
/// deleting expired users, private messaging, and manually checking payment status.
/// </summary>
/// <remarks>
/// Manual payment checks route verified tenant rows to <see cref="TenantBotService"/> and owned-wallet rows to their
/// provider settlement service. Provisional HooshPay, Tetraminator, UniquePay, and AtlasPay actions are restricted to
/// configured super-admins and never bypass a provider mismatch or create a provisional tenant fulfillment. AtlasPay
/// expired wallet charges require a new provider check and explicit two-stage independent bank receipt review.
/// </remarks>
public partial class XuiV3AdminFlowService
{
    private const string FlowName = "xui-v3-admin";
    private const string StepGetAccountInfo = "get-account-info";
    private const string StepGetNowPaymentStatus = "get-nowpayment-status";
    private const string StepCreateTargetUser = "create-target-user";
    private const string StepCreateService = "create-service";
    private const string StepCreateTraffic = "create-traffic";
    private const string StepCreateDuration = "create-duration";
    private const string StepCreateUnlimitedPlan = "create-unlimited-plan";
    private const string StepCreateAccountCount = "create-account-count";
    private const string StepCreateUserComment = "create-user-comment";
    private const string StepCreateConfirm = "create-confirm";
    private const string StepRenewAccount = "renew-account";
    private const string StepRenewTraffic = "renew-traffic";
    private const string StepRenewDuration = "renew-duration";
    private const string StepRenewConfirm = "renew-confirm";
    private const string StepDeleteExpiredTargetUser = "delete-expired-target-user";
    private const string StepDeleteExpiredConfirm = "delete-expired-confirm";
    private const string StepBanUsers = "ban-users";
    private const string StepUnbanUsers = "unban-users";
    private const string StepSendPrivateTarget = "send-private-target";
    private const string StepSendPrivateMessage = "send-private-message";
    private const string StepSendPrivateConfirm = "send-private-confirm";
    private const string HooshPayProvisionalStartCallbackPrefix = "x3admin:hp:provisional:";
    private const string HooshPayProvisionalConfirmCallbackPrefix = "x3admin:hp:provisional-confirm:";
    private const string HooshPayProvisionalCancelCallbackPrefix = "x3admin:hp:provisional-cancel:";
    private const string TetraminatorProvisionalStartCallbackPrefix = "x3admin:tm:provisional:";
    private const string TetraminatorProvisionalConfirmCallbackPrefix = "x3admin:tm:provisional-confirm:";
    private const string TetraminatorProvisionalCancelCallbackPrefix = "x3admin:tm:provisional-cancel:";
    /// <summary>First-stage super-admin callback prefix for an eligible pending OWNED UniquePay wallet row.</summary>
    private const string UniquePayProvisionalStartCallbackPrefix = "x3admin:up:provisional:";
    /// <summary>Final-stage callback prefix that forces a fresh official inquiry before any provisional credit.</summary>
    private const string UniquePayProvisionalConfirmCallbackPrefix = "x3admin:up:provisional-confirm:";
    /// <summary>Cancellation callback prefix that removes UniquePay approval controls without financial effects.</summary>
    private const string UniquePayProvisionalCancelCallbackPrefix = "x3admin:up:provisional-cancel:";
    /// <summary>First-stage super-admin callback prefix for an eligible pending or freshly expired OWNED AtlasPay wallet charge.</summary>
    private const string AtlasPayProvisionalStartCallbackPrefix = "x3admin:ap:provisional:";
    /// <summary>Final AtlasPay callback prefix; the provider is re-verified before any provisional wallet mutation.</summary>
    private const string AtlasPayProvisionalConfirmCallbackPrefix = "x3admin:ap:provisional-confirm:";
    /// <summary>Cancellation callback prefix for AtlasPay provisional approval.</summary>
    private const string AtlasPayProvisionalCancelCallbackPrefix = "x3admin:ap:provisional-cancel:";
    private const int MaxDetailedAccountInfoMessages = 5;
    private const int MaxTelegramTextLength = 3900;
    private const string SkipCommentText = "ادامه بدون کامنت";

    private readonly UserWorkflowStore _workflow;
    /// <summary>Independent bot/user state operations; no EF context is retained by the store.</summary>
    private readonly UserStateStore _state;
    private readonly CredentialsStore _credentialsDbContext;
    private readonly IConfiguration _configuration;
    private readonly AppConfig _appConfig;
    private readonly NowPayments _nowPayments;
    private readonly NowPaymentsSettlementService _settlementService;
    private readonly HooshPay _hooshPay;
    private readonly HooshPaySettlementService _hooshPaySettlementService;
    private readonly Tetraminator _tetraminator;
    private readonly TetraminatorSettlementService _tetraminatorSettlementService;
    /// <summary>Serialized authoritative UniquePay inquiry and provisional-decision coordinator.</summary>
    private readonly UniquePayReconciliationHostedService _uniquePayReconciliation;

    /// <summary>
    /// Shared AtlasPay reconciliation service used by the super-admin verification action so administrative checks go
    /// through exactly the same authoritative verification and settlement boundary as polling and customer checks.
    /// </summary>
    private readonly AtlasPayReconciliationHostedService _atlasPayReconciliation;
    private readonly BotRegistry _botRegistry;
    private readonly TenantBotService _tenantBotService;
    private readonly XuiV3PurchaseService _purchaseService;
    private readonly GozargahSiteSyncService _gozargahSiteSyncService;
    private readonly ILogger<XuiV3AdminFlowService> _logger;
    private readonly UserActivityLogService _activityLog;
    private readonly XuiV3VolumeReminderStateStore _volumeReminderStateStore;

    /// <summary>
    /// Immutable budget for UX-only callback acknowledgement on admin panels. Production uses the shared
    /// two-second default; tests inject a millisecond budget so bounded-acknowledgement behaviour is proven
    /// without waiting the real production timeout.
    /// </summary>
    private readonly TelegramInteractionTimeouts _interactionTimeouts;

    /// <summary>
    /// Creates the super-admin XuiV3 flow service and injects the payment and tenant services needed by admin tools.
    /// </summary>
    /// <param name="stateStore">Factory-backed state reader/writer isolated by runtime bot id and Telegram user id.</param>
    /// <param name="userDbContext">Runtime database containing admin flow state and payment rows.</param>
    /// <param name="credentialsDbContext">Shared profile and wallet database.</param>
    /// <param name="configuration">Application configuration containing XuiV3 and payment settings.</param>
    /// <param name="nowPayments">NOWPayments API client for manual crypto payment checks.</param>
    /// <param name="settlementService">NOWPayments wallet settlement service.</param>
    /// <param name="hooshPay">HooshPay API client for manual rial payment checks.</param>
    /// <param name="hooshPaySettlementService">HooshPay wallet settlement service.</param>
    /// <param name="tetraminator">Tetraminator API client used for authoritative pay-id inquiries.</param>
    /// <param name="tetraminatorSettlementService">
    /// Idempotent official and super-admin provisional settlement service for owned-wallet Tetraminator charges.
    /// </param>
    /// <param name="uniquePayReconciliation">
    /// Official UniquePay inquiry coordinator used by status checks and both provisional-approval stages.
    /// </param>
    /// <param name="botRegistry">Runtime registry used to resolve tenant storefront owners from panel metadata.</param>
    /// <param name="tenantBotService">Tenant storefront settlement service for direct tenant orders.</param>
    /// <param name="purchaseService">Shared XuiV3 purchase and renewal service.</param>
    /// <param name="gozargahSiteSyncService">
    /// Gozargah website sync service used by super-admin historical sync, admin account creation, and admin renewal.
    /// It writes to an outbox first, so website API failures do not roll back successful 3x-ui operations.
    /// </param>
    /// <param name="logger">Service logger.</param>
    /// <param name="activityLog">File-based activity logger for admin actions.</param>
    /// <param name="volumeReminderStateStore">
    /// Durable users.db volume-cycle store notified after the panel accepts an admin renewal. Reminder persistence is
    /// best-effort and never changes the account update or any financial state.
    /// </param>
    /// <param name="interactionTimeouts">
    /// Optional immutable budgets for UX-only Telegram interactions. When null the production budgets are used, so
    /// callback acknowledgement is bounded at two seconds. Tests pass millisecond values. This value never affects
    /// admin authorization, panel mutations, or financial state.
    /// </param>
    /// <param name="atlasPayReconciliation">
    /// Shared AtlasPay reconciliation service backing the super-admin verify action. Injecting the same service used by
    /// the background poller and the customer check guarantees one settlement boundary, so an admin verification cannot
    /// double-credit a wallet or double-fulfil a tenant order.
    /// </param>
    /// <remarks>Register this handler as scoped so admin execution never shares its users.db tracker with another update or recovery worker.</remarks>
    public XuiV3AdminFlowService(
        UserWorkflowStore userDbContext,
        UserStateStore stateStore,
        CredentialsStore credentialsDbContext,
        IConfiguration configuration,
        NowPayments nowPayments,
        NowPaymentsSettlementService settlementService,
        HooshPay hooshPay,
        HooshPaySettlementService hooshPaySettlementService,
        Tetraminator tetraminator,
        TetraminatorSettlementService tetraminatorSettlementService,
        UniquePayReconciliationHostedService uniquePayReconciliation,
        BotRegistry botRegistry,
        TenantBotService tenantBotService,
        XuiV3PurchaseService purchaseService,
        GozargahSiteSyncService gozargahSiteSyncService,
        ILogger<XuiV3AdminFlowService> logger,
        UserActivityLogService activityLog,
        XuiV3VolumeReminderStateStore volumeReminderStateStore,
        AtlasPayReconciliationHostedService atlasPayReconciliation = null,
        TelegramInteractionTimeouts interactionTimeouts = null)
    {
        _workflow = userDbContext;
        _state = stateStore;
        _credentialsDbContext = credentialsDbContext;
        _configuration = configuration;
        _appConfig = configuration.Get<AppConfig>() ?? new AppConfig();
        _nowPayments = nowPayments;
        _settlementService = settlementService;
        _hooshPay = hooshPay;
        _hooshPaySettlementService = hooshPaySettlementService;
        _tetraminator = tetraminator;
        _tetraminatorSettlementService = tetraminatorSettlementService;
        _uniquePayReconciliation = uniquePayReconciliation;
        _atlasPayReconciliation = atlasPayReconciliation;
        _botRegistry = botRegistry;
        _tenantBotService = tenantBotService;
        _purchaseService = purchaseService;
        _gozargahSiteSyncService = gozargahSiteSyncService;
        _logger = logger;
        _activityLog = activityLog;
        _volumeReminderStateStore = volumeReminderStateStore;
        _interactionTimeouts = interactionTimeouts ?? TelegramInteractionTimeouts.Production;
    }

    /// <summary>
    /// Checks whether the application is currently configured to use XuiV3 admin flows.
    /// </summary>
    /// <returns><c>true</c> when <c>XuiApiVersionMode</c> is <c>v3</c>.</returns>
    public bool IsEnabled()
    {
        return string.Equals(_appConfig.XuiApiVersionMode, "v3", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Attempts to handle a super-admin message as part of the XuiV3 admin flow.
    /// </summary>
    /// <param name="botClient">Telegram client for the current bot.</param>
    /// <param name="message">Incoming admin message.</param>
    /// <param name="currentUser">Bot-scoped admin state row.</param>
    /// <param name="mainMenu">Reply keyboard returned when a flow finishes.</param>
    /// <param name="cancellationToken">Cancellation token for Telegram, database, payment, and panel operations.</param>
    /// <returns><c>true</c> when the message was consumed by this service; otherwise <c>false</c>.</returns>
    /// <remarks>The caller must establish the active bot context and authorize the actor before entry. Conversation writes use BotId plus TelegramUserId, preserving independent state for the same person in other bots. Network work is outside state-store transactions.</remarks>
    public async Task<bool> TryHandleMessageAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (!IsEnabled() || message?.Text == null)
            return false;

        if (string.Equals(message.Text, "Sync Gozargah Site", StringComparison.OrdinalIgnoreCase))
        {
            await HandleGozargahHistoricalSyncAsync(botClient, message, currentUser, mainMenu, cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepCreateTargetUser)
        {
            await HandleCreateTargetUserAsync(botClient, message, currentUser, cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepCreateService)
        {
            await HandleCreateServiceAsync(botClient, message, currentUser, mainMenu, cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepCreateTraffic)
        {
            await HandleCreateTrafficAsync(botClient, message, currentUser, mainMenu, cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepCreateDuration)
        {
            await HandleCreateDurationAsync(botClient, message, currentUser, mainMenu, cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepCreateUnlimitedPlan)
        {
            await HandleCreateUnlimitedPlanAsync(botClient, message, currentUser, mainMenu, cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepCreateAccountCount)
        {
            await HandleCreateAccountCountAsync(botClient, message, currentUser, mainMenu, cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepCreateUserComment)
        {
            await HandleCreateUserCommentAsync(botClient, message, currentUser, mainMenu, cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepCreateConfirm)
        {
            await HandleCreateConfirmAsync(botClient, message, currentUser, mainMenu, cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepRenewAccount)
        {
            await HandleRenewAccountAsync(botClient, message, currentUser, mainMenu, cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepRenewTraffic)
        {
            await HandleRenewTrafficAsync(botClient, message, currentUser, mainMenu, cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepRenewDuration)
        {
            await HandleRenewDurationAsync(botClient, message, currentUser, mainMenu, cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepRenewConfirm)
        {
            await HandleRenewConfirmAsync(botClient, message, currentUser, mainMenu, cancellationToken);
            return true;
        }

        if (message.Text == "➕ Create New Account")
        {
            await _state.ClearUserStatus(new User { Id = message.From.Id });
            await _state.SaveUserStatus(new User
            {
                Id = message.From.Id,
                Flow = FlowName,
                LastStep = StepCreateTargetUser
            });

            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "تلگرام آیدی صاحب اکانت را بفرستید یا گزینه «برای خودم» را بزنید:",
                replyMarkup: new ReplyKeyboardMarkup(new[]
                {
                    new[] { new KeyboardButton("برای خودم") },
                    new[] { new KeyboardButton("📑 Menu") }
                })
                {
                    ResizeKeyboard = true
                },
                cancellationToken: cancellationToken);
            return true;
        }

        if (message.Text == "🔄 Renew Existing Account")
        {
            await _state.ClearUserStatus(new User { Id = message.From.Id });
            await _state.SaveUserStatus(new User
            {
                Id = message.From.Id,
                Flow = FlowName,
                LastStep = StepRenewAccount
            });

            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "ایمیل اکانت نسخه ۳ را برای تمدید ارسال کنید. اگر تلگرام آیدی بفرستید، اکانت‌های همان کاربر را لیست می‌کنم.",
                replyMarkup: new ReplyKeyboardRemove(),
                cancellationToken: cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepGetAccountInfo)
        {
            await HandleGetAccountInfoAsync(botClient, message, currentUser, mainMenu, cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepGetNowPaymentStatus)
        {
            await HandleNowPaymentStatusAsync(botClient, message, currentUser, mainMenu, cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepDeleteExpiredTargetUser)
        {
            await HandleDeleteExpiredTargetUserAsync(botClient, message, currentUser, mainMenu, cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepDeleteExpiredConfirm)
        {
            await HandleDeleteExpiredConfirmAsync(botClient, message, currentUser, mainMenu, cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepBanUsers)
        {
            await HandleBlockUsersAsync(botClient, message, currentUser, mainMenu, true, cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepUnbanUsers)
        {
            await HandleBlockUsersAsync(botClient, message, currentUser, mainMenu, false, cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepSendPrivateTarget)
        {
            await HandlePrivateMessageTargetAsync(botClient, message, currentUser, mainMenu, cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepSendPrivateMessage)
        {
            await HandlePrivateMessageTextAsync(botClient, message, currentUser, mainMenu, cancellationToken);
            return true;
        }

        if (currentUser?.Flow == FlowName && currentUser.LastStep == StepSendPrivateConfirm)
        {
            await HandlePrivateMessageConfirmAsync(botClient, message, currentUser, mainMenu, cancellationToken);
            return true;
        }

        if (message.Text == "ℹ️ Get Account Info")
        {
            await _state.SaveUserStatus(new User
            {
                Id = message.From.Id,
                Flow = FlowName,
                LastStep = StepGetAccountInfo
            });

            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "ایمیل اکانت نسخه ۳، آیدی تلگرام کاربر، یا ترکیب آیدی تلگرام و شماره اکانت را ارسال کنید.\nمثال:\n<code>8787745942 12</code>",
                parseMode: ParseMode.Html,
                replyMarkup: new ReplyKeyboardRemove(),
                cancellationToken: cancellationToken);
            return true;
        }

        if (message.Text == "✔️ Verify payment")
        {
            await _state.SaveUserStatus(new User
            {
                Id = message.From.Id,
                Flow = FlowName,
                LastStep = StepGetNowPaymentStatus
            });

            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "شناسه پرداخت را ارسال کنید.\nبرای NOWPayments می‌توانید `Order ID`، `Payment ID` یا `Invoice ID` بفرستید.\nبرای HooshPay می‌توانید `Order ID`، `Invoice UID` یا شناسه داخلی رکورد را بفرستید.\nبرای تترامیناتور می‌توانید `Order ID`، `Pay ID` یا شناسه داخلی رکورد را بفرستید.\nبرای UniquePay می‌توانید `UP:8`، `Hash ID` یا `Ref ID` بفرستید.\nبرای AtlasPay می‌توانید `AP:12`، `AtlasPay-...`، Tracking Code (با یا بدون #) یا `APO:10658` را بفرستید؛ نتیجه همیشه با استعلام رسمی AtlasPay بررسی می‌شود.\nبرای سفارش ناقص ربات فروشگاهی هم می‌توانید `OrderId` همان سفارش tenant را بفرستید تا تایید/تلاش مجدد انجام شود.\nاگر پرداخت در درگاه تایید شده باشد و قبلاً اعمال نشده باشد، تسویه یا تحویل انجام می‌شود:",
                parseMode: ParseMode.Markdown,
                replyMarkup: new ReplyKeyboardRemove(),
                cancellationToken: cancellationToken);
            return true;
        }

        if (message.Text == "🗑 Delete expired accounts")
        {
            await _state.SaveUserStatus(new User
            {
                Id = message.From.Id,
                Flow = FlowName,
                LastStep = StepDeleteExpiredTargetUser
            });

            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "تلگرام آیدی عددی کاربر را بفرستید تا اکانت‌های منقضی او روی پنل نسخه ۳ بررسی شود:",
                replyMarkup: new ReplyKeyboardRemove(),
                cancellationToken: cancellationToken);
            return true;
        }

        if (message.Text == "🚫 Ban user" || message.Text == "✅ Unban user")
        {
            var shouldBlock = message.Text == "🚫 Ban user";
            await _state.SaveUserStatus(new User
            {
                Id = message.From.Id,
                Flow = FlowName,
                LastStep = shouldBlock ? StepBanUsers : StepUnbanUsers
            });

            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: shouldBlock
                    ? "آیدی عددی کاربر یا کاربران مورد نظر برای مسدودسازی را بفرستید. می‌توانید چند آیدی را با فاصله، ویرگول یا خط جدید بفرستید."
                    : "آیدی عددی کاربر یا کاربران مورد نظر برای رفع مسدودی را بفرستید. می‌توانید چند آیدی را با فاصله، ویرگول یا خط جدید بفرستید.",
                replyMarkup: new ReplyKeyboardRemove(),
                cancellationToken: cancellationToken);
            return true;
        }

        if (message.Text == "✉️ Send message to user")
        {
            await _state.SaveUserStatus(new User
            {
                Id = message.From.Id,
                Flow = FlowName,
                LastStep = StepSendPrivateTarget
            });

            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "آیدی عددی کاربری که می‌خواهید برای او پیام خصوصی ارسال شود را بفرستید:",
                replyMarkup: new ReplyKeyboardRemove(),
                cancellationToken: cancellationToken);
            return true;
        }

        return false;
    }

    /// <summary>Validates the target Telegram user and advances the administrator account-creation conversation.</summary>
    /// <param name="botClient">Client for the active owned or tenant bot; required and never persisted in conversation state.</param>
    /// <param name="message">Incoming Telegram message from the current actor; required unless the route explicitly declines missing text.</param>
    /// <param name="currentUser">Detached administrator conversation snapshot belonging to the current BotId plus Telegram user id.</param>
    /// <param name="cancellationToken">Cancellation of state persistence, panel lookups or mutations, and Telegram delivery for this execution.</param>
    /// <returns>A task completing after the documented state transition and any required Telegram or panel work.</returns>
    /// <remarks>The caller must establish the active bot context and authorize the actor before entry. Conversation writes use BotId plus TelegramUserId, preserving independent state for the same person in other bots. Network work is outside state-store transactions.</remarks>
    private async Task HandleCreateTargetUserAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        CancellationToken cancellationToken)
    {
        if (IsCancel(message.Text))
        {
            await CancelAsync(botClient, message.Chat.Id, currentUser, cancellationToken);
            return;
        }

        var input = message.Text.Trim();
        var targetTelegramUserId = string.Equals(input, "برای خودم", StringComparison.OrdinalIgnoreCase)
            ? message.From.Id
            : 0;

        if (targetTelegramUserId == 0 && !long.TryParse(input, out targetTelegramUserId))
        {
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "تلگرام آیدی معتبر نیست. فقط عدد بفرستید.",
                cancellationToken: cancellationToken);
            return;
        }

        await _state.SaveUserStatus(new User
        {
            Id = message.From.Id,
            Flow = FlowName,
            LastStep = StepCreateService,
            ConfigLink = targetTelegramUserId.ToString()
        });

        await botClient.SendMessage(
            chatId: message.Chat.Id,
            text: $"صاحب اکانت: <code>{targetTelegramUserId}</code>\nنوع سرویس را انتخاب کنید:",
            parseMode: ParseMode.Html,
            replyMarkup: BuildServiceReplyKeyboard(),
            cancellationToken: cancellationToken);
    }

    /// <summary>Validates the selected service and prompts for the next administrator provisioning parameter.</summary>
    /// <param name="botClient">Client for the active owned or tenant bot; required and never persisted in conversation state.</param>
    /// <param name="message">Incoming Telegram message from the current actor; required unless the route explicitly declines missing text.</param>
    /// <param name="currentUser">Detached administrator conversation snapshot belonging to the current BotId plus Telegram user id.</param>
    /// <param name="mainMenu">Reply markup for the caller's authorized main menu, or null to send without replacement markup.</param>
    /// <param name="cancellationToken">Cancellation of state persistence, panel lookups or mutations, and Telegram delivery for this execution.</param>
    /// <returns>A task completing after the documented state transition and any required Telegram or panel work.</returns>
    /// <remarks>The caller must establish the active bot context and authorize the actor before entry. Conversation writes use BotId plus TelegramUserId, preserving independent state for the same person in other bots. Network work is outside state-store transactions.</remarks>
    private async Task HandleCreateServiceAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (await CancelIfNeededAsync(botClient, message, currentUser, mainMenu, cancellationToken))
            return;

        var service = TryGetServiceFromText(message.Text);
        if (service == null)
        {
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "سرویس معتبر نیست. یکی از گزینه‌های لیست را انتخاب کنید.",
                replyMarkup: BuildServiceReplyKeyboard(),
                cancellationToken: cancellationToken);
            return;
        }

        await _state.SaveUserStatus(new User
        {
            Id = message.From.Id,
            Flow = FlowName,
            LastStep = service.IsUnlimited ? StepCreateUnlimitedPlan : StepCreateTraffic,
            SelectedCountry = service.Key
        });

        await botClient.SendMessage(
            chatId: message.Chat.Id,
            text: service.IsUnlimited
                ? "پلن نامحدود را انتخاب کنید:"
                : "حجم اکانت را انتخاب کنید:\nمی‌توانید یکی از دکمه‌ها را بزنید یا حجم دلخواه را به صورت عدد صحیح بفرستید؛ مثلا 7 یا ۷.",
            replyMarkup: service.IsUnlimited ? BuildUnlimitedPlanReplyKeyboard(service, false) : BuildTrafficReplyKeyboard(service),
            cancellationToken: cancellationToken);
    }

    /// <summary>Validates traffic in GB and saves it before prompting for the administrator account duration.</summary>
    /// <param name="botClient">Client for the active owned or tenant bot; required and never persisted in conversation state.</param>
    /// <param name="message">Incoming Telegram message from the current actor; required unless the route explicitly declines missing text.</param>
    /// <param name="currentUser">Detached administrator conversation snapshot belonging to the current BotId plus Telegram user id.</param>
    /// <param name="mainMenu">Reply markup for the caller's authorized main menu, or null to send without replacement markup.</param>
    /// <param name="cancellationToken">Cancellation of state persistence, panel lookups or mutations, and Telegram delivery for this execution.</param>
    /// <returns>A task completing after the documented state transition and any required Telegram or panel work.</returns>
    /// <remarks>The caller must establish the active bot context and authorize the actor before entry. Conversation writes use BotId plus TelegramUserId, preserving independent state for the same person in other bots. Network work is outside state-store transactions.</remarks>
    private async Task HandleCreateTrafficAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (await CancelIfNeededAsync(botClient, message, currentUser, mainMenu, cancellationToken))
            return;

        var service = FindService(currentUser.SelectedCountry);
        if (!TryGetTrafficGbFromText(message.Text, out var trafficGb) || trafficGb <= 0)
        {
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "حجم معتبر نیست. یکی از دکمه‌ها را بزنید یا فقط عدد صحیح بفرستید؛ مثلا 7 یا ۷.",
                replyMarkup: BuildTrafficReplyKeyboard(service),
                cancellationToken: cancellationToken);
            return;
        }

        await _state.SaveUserStatus(new User
        {
            Id = message.From.Id,
            Flow = FlowName,
            LastStep = StepCreateDuration,
            TotoalGB = trafficGb.ToString()
        });

        await botClient.SendMessage(
            chatId: message.Chat.Id,
            text: "مدت اکانت را انتخاب کنید:",
            replyMarkup: BuildDurationReplyKeyboard(service),
            cancellationToken: cancellationToken);
    }

    /// <summary>Validates the requested duration in days and advances the administrator account-creation conversation.</summary>
    /// <param name="botClient">Client for the active owned or tenant bot; required and never persisted in conversation state.</param>
    /// <param name="message">Incoming Telegram message from the current actor; required unless the route explicitly declines missing text.</param>
    /// <param name="currentUser">Detached administrator conversation snapshot belonging to the current BotId plus Telegram user id.</param>
    /// <param name="mainMenu">Reply markup for the caller's authorized main menu, or null to send without replacement markup.</param>
    /// <param name="cancellationToken">Cancellation of state persistence, panel lookups or mutations, and Telegram delivery for this execution.</param>
    /// <returns>A task completing after the documented state transition and any required Telegram or panel work.</returns>
    /// <remarks>The caller must establish the active bot context and authorize the actor before entry. Conversation writes use BotId plus TelegramUserId, preserving independent state for the same person in other bots. Network work is outside state-store transactions.</remarks>
    private async Task HandleCreateDurationAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (await CancelIfNeededAsync(botClient, message, currentUser, mainMenu, cancellationToken))
            return;

        var service = FindService(currentUser.SelectedCountry);
        var duration = TryGetDurationFromText(service, message.Text);
        if (duration == null)
        {
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "مدت معتبر نیست. یکی از گزینه‌ها را انتخاب کنید.",
                replyMarkup: BuildDurationReplyKeyboard(service),
                cancellationToken: cancellationToken);
            return;
        }

        await _state.SaveUserStatus(new User
        {
            Id = message.From.Id,
            Flow = FlowName,
            LastStep = StepCreateAccountCount,
            SelectedPeriod = duration.Key
        });

        await botClient.SendMessage(
            chatId: message.Chat.Id,
            text: $"تعداد اکانت مورد نظر را وارد کنید. حداکثر تعداد در هر سفارش {XuiV3PurchaseService.MaxBulkAccountCount} است.",
            replyMarkup: BuildAccountCountReplyKeyboard(),
            cancellationToken: cancellationToken);
    }

    /// <summary>Validates an unlimited plan choice and saves the corresponding administrator provisioning selection.</summary>
    /// <param name="botClient">Client for the active owned or tenant bot; required and never persisted in conversation state.</param>
    /// <param name="message">Incoming Telegram message from the current actor; required unless the route explicitly declines missing text.</param>
    /// <param name="currentUser">Detached administrator conversation snapshot belonging to the current BotId plus Telegram user id.</param>
    /// <param name="mainMenu">Reply markup for the caller's authorized main menu, or null to send without replacement markup.</param>
    /// <param name="cancellationToken">Cancellation of state persistence, panel lookups or mutations, and Telegram delivery for this execution.</param>
    /// <returns>A task completing after the documented state transition and any required Telegram or panel work.</returns>
    /// <remarks>The caller must establish the active bot context and authorize the actor before entry. Conversation writes use BotId plus TelegramUserId, preserving independent state for the same person in other bots. Network work is outside state-store transactions.</remarks>
    private async Task HandleCreateUnlimitedPlanAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (await CancelIfNeededAsync(botClient, message, currentUser, mainMenu, cancellationToken))
            return;

        var service = FindService(currentUser.SelectedCountry);
        var plan = TryGetUnlimitedPlanFromText(service, message.Text);
        if (plan == null)
        {
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "پلن معتبر نیست. یکی از گزینه‌ها را انتخاب کنید.",
                replyMarkup: BuildUnlimitedPlanReplyKeyboard(service, false),
                cancellationToken: cancellationToken);
            return;
        }

        await _state.SaveUserStatus(new User
        {
            Id = message.From.Id,
            Flow = FlowName,
            LastStep = StepCreateAccountCount,
            Type = plan.Key
        });

        await botClient.SendMessage(
            chatId: message.Chat.Id,
            text: $"تعداد اکانت مورد نظر را وارد کنید. حداکثر تعداد در هر سفارش {XuiV3PurchaseService.MaxBulkAccountCount} است.",
            replyMarkup: BuildAccountCountReplyKeyboard(),
            cancellationToken: cancellationToken);
    }

    /// <summary>Accepts an account count within MaxBulkAccountCount and prompts for an optional order comment.</summary>
    /// <param name="botClient">Client for the active owned or tenant bot; required and never persisted in conversation state.</param>
    /// <param name="message">Incoming Telegram message from the current actor; required unless the route explicitly declines missing text.</param>
    /// <param name="currentUser">Detached administrator conversation snapshot belonging to the current BotId plus Telegram user id.</param>
    /// <param name="mainMenu">Reply markup for the caller's authorized main menu, or null to send without replacement markup.</param>
    /// <param name="cancellationToken">Cancellation of state persistence, panel lookups or mutations, and Telegram delivery for this execution.</param>
    /// <returns>A task completing after the documented state transition and any required Telegram or panel work.</returns>
    /// <remarks>The caller must establish the active bot context and authorize the actor before entry. Conversation writes use BotId plus TelegramUserId, preserving independent state for the same person in other bots. Network work is outside state-store transactions.</remarks>
    private async Task HandleCreateAccountCountAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (await CancelIfNeededAsync(botClient, message, currentUser, mainMenu, cancellationToken))
            return;

        if (!TryGetIntFromText(message.Text, out var accountCount) ||
            accountCount <= 0 ||
            accountCount > XuiV3PurchaseService.MaxBulkAccountCount)
        {
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: $"تعداد اکانت معتبر نیست. یک عدد بین 1 تا {XuiV3PurchaseService.MaxBulkAccountCount} بفرستید.",
                replyMarkup: BuildAccountCountReplyKeyboard(),
                cancellationToken: cancellationToken);
            return;
        }

        await _state.SaveUserStatus(new User
        {
            Id = message.From.Id,
            Flow = FlowName,
            LastStep = StepCreateUserComment,
            PendingAccountCount = accountCount
        });

        await botClient.SendMessage(
            chatId: message.Chat.Id,
            text: "اگر می‌خواهید برای این سفارش کامنت ذخیره شود، متن آن را بفرستید.\n\nاگر کامنتی ندارید، گزینه «ادامه بدون کامنت» را بزنید.",
            replyMarkup: BuildOptionalCommentReplyKeyboard(),
            cancellationToken: cancellationToken);
    }

    /// <summary>Validates the optional order comment and advances the prepared administrator provisioning request.</summary>
    /// <param name="botClient">Client for the active owned or tenant bot; required and never persisted in conversation state.</param>
    /// <param name="message">Incoming Telegram message from the current actor; required unless the route explicitly declines missing text.</param>
    /// <param name="currentUser">Detached administrator conversation snapshot belonging to the current BotId plus Telegram user id.</param>
    /// <param name="mainMenu">Reply markup for the caller's authorized main menu, or null to send without replacement markup.</param>
    /// <param name="cancellationToken">Cancellation of state persistence, panel lookups or mutations, and Telegram delivery for this execution.</param>
    /// <returns>A task completing after the documented state transition and any required Telegram or panel work.</returns>
    /// <remarks>The caller must establish the active bot context and authorize the actor before entry. Conversation writes use BotId plus TelegramUserId, preserving independent state for the same person in other bots. Network work is outside state-store transactions.</remarks>
    private async Task HandleCreateUserCommentAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (await CancelIfNeededAsync(botClient, message, currentUser, mainMenu, cancellationToken))
            return;

        var userComment = IsSkipCommentText(message.Text)
            ? string.Empty
            : NormalizeUserComment(message.Text);

        await _state.SaveUserStatus(new User
        {
            Id = message.From.Id,
            Flow = FlowName,
            LastStep = StepCreateConfirm,
            PendingUserComment = userComment
        });

        var refreshedUser = await _state.GetUserStatus(message.From.Id);
        await botClient.SendMessage(
            chatId: message.Chat.Id,
            text: BuildCreateSummary(refreshedUser, message.From.Id),
            parseMode: ParseMode.Html,
            replyMarkup: BuildYesNoKeyboard("Yes Create!", "No Don't Create!"),
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Confirms a super-admin bulk account request, creates the panel accounts, delivers their details, and records
    /// one HTML-formatted audit in the central Telegram logger channel.
    /// </summary>
    /// <param name="botClient">
    /// Active owned-bot Telegram client handling the configured super-admin conversation. It delivers account details
    /// to the requesting admin, while the logger provider routes the audit through the default logging bot.
    /// </param>
    /// <param name="message">
    /// Telegram confirmation message from the super-admin. Only the exact confirmation command proceeds with creation.
    /// </param>
    /// <param name="currentUser">
    /// Bot-scoped users.db conversation state containing the target Telegram user id, selected XUI service, duration,
    /// fair-usage or traffic limit, requested account count, and optional user comment.
    /// </param>
    /// <param name="mainMenu">Reply keyboard restored after creation succeeds, partially succeeds, or is cancelled.</param>
    /// <param name="cancellationToken">
    /// Cancellation token for Telegram delivery, XUI panel calls, optional Gozargah sync, users.db state, and activity audit work.
    /// </param>
    /// <returns>A task that completes after all successful account details and the central logger audit are queued.</returns>
    /// <remarks>
    /// Super-admin creation never debits a customer wallet. Each successfully created account is optionally queued for
    /// Gozargah synchronization before the conversation returns to the main menu. The audit uses Telegram HTML with
    /// every dynamic value encoded before it enters a <c>code</c> entity, so comments or panel values cannot break the
    /// logger message markup. Partial failures remain visible in both the admin response and the audit. The audit also
    /// reports summed panel API time and total operation time; deliberate bulk pacing affects only the latter.
    /// Optional site mirroring only commits a local draft here; the existing outbox worker resolves website ownership
    /// and sends it later, so an unavailable website does not retain the admin's Telegram lane.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the saved target Telegram user id is missing or invalid before the XUI request is created.
    /// </exception>
    /// <example>
    /// <code>
    /// await HandleCreateConfirmAsync(botClient, message, currentUser, mainMenu, cancellationToken);
    /// </code>
    /// </example>
    private async Task HandleCreateConfirmAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (message.Text == "No Don't Create!" || IsCancel(message.Text))
        {
            await CancelAsync(botClient, message.Chat.Id, currentUser, cancellationToken, mainMenu);
            return;
        }

        if (message.Text != "Yes Create!")
        {
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "برای ساخت اکانت گزینه تایید را بزنید.",
                replyMarkup: BuildYesNoKeyboard("Yes Create!", "No Don't Create!"),
                cancellationToken: cancellationToken);
            return;
        }

        await botClient.SendMessage(
            chatId: message.Chat.Id,
            text: "در حال ساخت اکانت نسخه ۳...",
            replyMarkup: new ReplyKeyboardRemove(),
            cancellationToken: cancellationToken);

        using var operationTiming = XuiOperationTiming.Start();
        var bulkResult = await CreateAdminAccountsAsync(currentUser, message.From.Id, cancellationToken);
        if (bulkResult.SuccessfulCount == 0)
        {
            var failureMessage = XuiV3UserSafeError.ForAccountCreation(
                bulkResult.Failures.FirstOrDefault()?.Message);
            _logger.LogTelegramHtml(
                BuildAdminBulkCreateLogMessage(
                    currentUser,
                    message.From.Id,
                    bulkResult,
                    operationTiming.Snapshot()));
            await FinishWithMessageAsync(
                botClient,
                message.Chat.Id,
                currentUser,
                mainMenu,
                $"ساخت اکانت ناموفق بود.\n{failureMessage}",
                cancellationToken);
            return;
        }

        foreach (var createdAccount in bulkResult.CreatedAccounts)
        {
            var text = BuildCreatedAccountInfo(createdAccount);
            if (!string.IsNullOrWhiteSpace(createdAccount.SubLink))
            {
                using var qrStream = new MemoryStream(QrCodeGen.GenerateQRCodeWithMargin(createdAccount.SubLink, 200));
                await botClient.SendPhoto(
                    chatId: message.Chat.Id,
                    photo: InputFile.FromStream(qrStream, $"xui-v3-admin-account-{createdAccount.Email}.png"),
                    caption: text,
                    parseMode: ParseMode.Html,
                    cancellationToken: cancellationToken);
            }
            else
            {
                await botClient.SendMessage(
                    chatId: message.Chat.Id,
                    text: text,
                    parseMode: ParseMode.Html,
                    cancellationToken: cancellationToken);
            }

            await Task.Delay(250, cancellationToken);
        }

        if (long.TryParse(currentUser.ConfigLink, out var syncTargetTelegramUserId))
        {
            foreach (var createdAccount in bulkResult.CreatedAccounts)
            {
                // Persist optional mirroring locally; remote website work belongs to the sync worker.
                await QueueGozargahSyncBestEffortAsync(
                    "admin-create",
                    () => _gozargahSiteSyncService.QueueCreateAsync(
                        syncTargetTelegramUserId,
                        syncTargetTelegramUserId,
                        createdAccount,
                        bulkResult.BulkOrderId,
                        cancellationToken: cancellationToken,
                        deferSend: true));
            }
        }

        if (bulkResult.Failures.Count > 0)
        {
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: BuildAdminBulkFailureText(bulkResult),
                parseMode: ParseMode.Html,
                cancellationToken: cancellationToken);
        }

        await FinishWithMessageAsync(botClient, message.Chat.Id, currentUser, mainMenu, "منوی اصلی", cancellationToken);
        _logger.LogTelegramHtml(
            BuildAdminBulkCreateLogMessage(currentUser, message.From.Id, bulkResult, operationTiming.Snapshot()));

        var createTiming = operationTiming.Snapshot();

        var actorCredUser = await GetActivityActorAsync(message.From.Id);
        await _activityLog.LogBotActionAsync(
            "xui_v3_admin_bulk_accounts_created",
            actorCredUser,
            bulkResult.Success,
            new Dictionary<string, object>
            {
                ["targetTelegramUserId"] = currentUser.ConfigLink,
                ["bulkOrderId"] = bulkResult.BulkOrderId,
                ["requestedCount"] = bulkResult.RequestedCount,
                ["successfulCount"] = bulkResult.SuccessfulCount,
                ["serviceKey"] = bulkResult.ServiceKey,
                ["serviceName"] = bulkResult.ServiceName,
                ["trafficBytes"] = bulkResult.TrafficBytes,
                ["durationDays"] = bulkResult.DurationDays,
                ["accounts"] = bulkResult.CreatedAccounts.Select(x => x.Email).ToList(),
                ["failures"] = bulkResult.Failures.Select(x => new { x.Index, x.Message }).ToList(),
                ["panelApiElapsedMs"] = (long)createTiming.PanelApiElapsed.TotalMilliseconds,
                ["totalElapsedMs"] = (long)createTiming.TotalElapsed.TotalMilliseconds
            },
            cancellationToken);

    }

    /// <summary>Finds the administrator-selected account and prepares its renewal parameters in this bot conversation.</summary>
    /// <param name="botClient">Client for the active owned or tenant bot; required and never persisted in conversation state.</param>
    /// <param name="message">Incoming Telegram message from the current actor; required unless the route explicitly declines missing text.</param>
    /// <param name="currentUser">Detached administrator conversation snapshot belonging to the current BotId plus Telegram user id.</param>
    /// <param name="mainMenu">Reply markup for the caller's authorized main menu, or null to send without replacement markup.</param>
    /// <param name="cancellationToken">Cancellation of state persistence, panel lookups or mutations, and Telegram delivery for this execution.</param>
    /// <returns>A task completing after the documented state transition and any required Telegram or panel work.</returns>
    /// <remarks>The caller must establish the active bot context and authorize the actor before entry. Conversation writes use BotId plus TelegramUserId, preserving independent state for the same person in other bots. Network work is outside state-store transactions.</remarks>
    private async Task HandleRenewAccountAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (await CancelIfNeededAsync(botClient, message, currentUser, mainMenu, cancellationToken))
            return;

        var input = message.Text.Trim();
        var serverInfo = BuildConfiguredPanelServerInfo();
        XuiV3Client client = null;

        if (long.TryParse(input, out var telegramUserId))
        {
            var clientsResponse = await ApiServicev3.GetClientsAsync(serverInfo, _configuration, cancellationToken);
            var matches = clientsResponse.Obj?.Where(c => c.TgId == telegramUserId).OrderBy(c => c.Email).ToList() ?? new List<XuiV3Client>();
            if (matches.Count != 1)
            {
                var list = matches.Count == 0
                    ? "برای این تلگرام آیدی اکانتی پیدا نشد."
                    : "برای این تلگرام آیدی چند اکانت پیدا شد. لطفاً ایمیل یکی از این اکانت‌ها را بفرستید:\n" +
                      string.Join("\n", matches.Select(c => $"<code>{Html(c.Email)}</code>"));

                await botClient.SendMessage(
                    chatId: message.Chat.Id,
                    text: list,
                    parseMode: ParseMode.Html,
                    cancellationToken: cancellationToken);
                return;
            }

            client = matches[0];
        }
        else
        {
            var clientResponse = await ApiServicev3.GetClientAsync(serverInfo, _configuration, input, cancellationToken);
            if (clientResponse.Success)
                client = clientResponse.Obj;
        }

        if (client == null)
        {
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "اکانت نسخه ۳ پیدا نشد.",
                cancellationToken: cancellationToken);
            return;
        }

        var service = ResolveServiceForClient(client);
        var metadata = TryReadMetadata(client.Comment);
        await _state.SaveUserStatus(new User
        {
            Id = message.From.Id,
            Flow = FlowName,
            LastStep = StepRenewTraffic,
            ConfigLink = client.Email,
            SelectedCountry = service?.Key ?? metadata?.ServiceKey
        });

        await botClient.SendMessage(
            chatId: message.Chat.Id,
            text: $"اکانت انتخاب شد: <code>{Html(client.Email)}</code>\nتلگرام آیدی مالک فعلی: <code>{client.TgId}</code>\nحجم اضافه را به گیگابایت بفرستید.\nمی‌توانید یکی از دکمه‌ها را بزنید یا عدد دلخواه را مستقیم بفرستید؛ مثلا 7 یا ۷:",
            parseMode: ParseMode.Html,
            replyMarkup: new ReplyKeyboardRemove(),
            cancellationToken: cancellationToken);
    }

    /// <summary>Validates the renewal traffic selection and persists the next administrator renewal step.</summary>
    /// <param name="botClient">Client for the active owned or tenant bot; required and never persisted in conversation state.</param>
    /// <param name="message">Incoming Telegram message from the current actor; required unless the route explicitly declines missing text.</param>
    /// <param name="currentUser">Detached administrator conversation snapshot belonging to the current BotId plus Telegram user id.</param>
    /// <param name="mainMenu">Reply markup for the caller's authorized main menu, or null to send without replacement markup.</param>
    /// <param name="cancellationToken">Cancellation of state persistence, panel lookups or mutations, and Telegram delivery for this execution.</param>
    /// <returns>A task completing after the documented state transition and any required Telegram or panel work.</returns>
    /// <remarks>The caller must establish the active bot context and authorize the actor before entry. Conversation writes use BotId plus TelegramUserId, preserving independent state for the same person in other bots. Network work is outside state-store transactions.</remarks>
    private async Task HandleRenewTrafficAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (await CancelIfNeededAsync(botClient, message, currentUser, mainMenu, cancellationToken))
            return;

        if (!TryGetTrafficGbFromText(message.Text, out var trafficGb) || trafficGb < 0)
        {
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "حجم معتبر نیست. عدد صحیح گیگابایت را بفرستید. برای تمدید فقط زمانی می‌توانید 0 بفرستید.",
                cancellationToken: cancellationToken);
            return;
        }

        await _state.SaveUserStatus(new User
        {
            Id = message.From.Id,
            Flow = FlowName,
            LastStep = StepRenewDuration,
            TotoalGB = trafficGb.ToString()
        });

        var service = TryFindService(currentUser.SelectedCountry);
        await botClient.SendMessage(
            chatId: message.Chat.Id,
            text: "مدت اضافه را انتخاب کنید:",
            replyMarkup: service == null ? BuildGenericDurationReplyKeyboard() : BuildDurationReplyKeyboard(service),
            cancellationToken: cancellationToken);
    }

    /// <summary>Validates the renewal duration and advances the prepared administrator renewal request.</summary>
    /// <param name="botClient">Client for the active owned or tenant bot; required and never persisted in conversation state.</param>
    /// <param name="message">Incoming Telegram message from the current actor; required unless the route explicitly declines missing text.</param>
    /// <param name="currentUser">Detached administrator conversation snapshot belonging to the current BotId plus Telegram user id.</param>
    /// <param name="mainMenu">Reply markup for the caller's authorized main menu, or null to send without replacement markup.</param>
    /// <param name="cancellationToken">Cancellation of state persistence, panel lookups or mutations, and Telegram delivery for this execution.</param>
    /// <returns>A task completing after the documented state transition and any required Telegram or panel work.</returns>
    /// <remarks>The caller must establish the active bot context and authorize the actor before entry. Conversation writes use BotId plus TelegramUserId, preserving independent state for the same person in other bots. Network work is outside state-store transactions.</remarks>
    private async Task HandleRenewDurationAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (await CancelIfNeededAsync(botClient, message, currentUser, mainMenu, cancellationToken))
            return;

        var service = TryFindService(currentUser.SelectedCountry);
        var durationDays = service == null
            ? TryGetGenericDurationDays(message.Text)
            : TryGetDurationFromText(service, message.Text)?.Days;

        if (durationDays == null)
        {
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "مدت معتبر نیست.",
                replyMarkup: service == null ? BuildGenericDurationReplyKeyboard() : BuildDurationReplyKeyboard(service),
                cancellationToken: cancellationToken);
            return;
        }

        await _state.SaveUserStatus(new User
        {
            Id = message.From.Id,
            Flow = FlowName,
            LastStep = StepRenewConfirm,
            SelectedPeriod = durationDays.Value.ToString()
        });

        var refreshedUser = await _state.GetUserStatus(message.From.Id);
        await botClient.SendMessage(
            chatId: message.Chat.Id,
            text: await BuildRenewSummaryAsync(refreshedUser, cancellationToken),
            parseMode: ParseMode.Html,
            replyMarkup: BuildYesNoKeyboard("Yes Renew!", "No Don't Create!"),
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Applies the super-admin's confirmed XUI v3 renewal and returns the admin to the management menu.
    /// </summary>
    /// <param name="botClient">Owned Telegram bot client used for progress, success, and failure messages.</param>
    /// <param name="message">Admin confirmation message containing the actor and private chat identifiers.</param>
    /// <param name="currentUser">
    /// Bot-scoped admin flow state containing the target email, added traffic in GB, added duration in days, and
    /// selected service key.
    /// </param>
    /// <param name="mainMenu">Super-admin reply keyboard restored when the flow finishes.</param>
    /// <param name="cancellationToken">Token for panel, users.db, site-sync, activity-log, and Telegram operations.</param>
    /// <returns>A task that completes after cancellation, failure, or the confirmed renewal and its audit side effects.</returns>
    /// <remarks>
    /// The method mutates the XUI client only after the explicit <c>Yes Renew!</c> confirmation. After the panel update
    /// and any required counter reset succeed, it advances the volume-reminder cycle best-effort. Reminder persistence
    /// never changes the panel outcome and has no wallet, payment, order, or ledger effect. Terminal failure and
    /// success audits include accumulated panel API time and end-to-end execution time.
    /// The optional website mirror is a durable deferred draft after panel success; no website lookup or send runs
    /// in this handler, and the admin renewal still has no customer wallet debit.
    /// </remarks>
    /// <example><code>await HandleRenewConfirmAsync(botClient, message, currentUser, mainMenu, cancellationToken);</code></example>
    private async Task HandleRenewConfirmAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (message.Text == "No Don't Create!" || IsCancel(message.Text))
        {
            await CancelAsync(botClient, message.Chat.Id, currentUser, cancellationToken, mainMenu);
            return;
        }

        if (message.Text != "Yes Renew!")
        {
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "برای تمدید اکانت گزینه تایید را بزنید.",
                replyMarkup: BuildYesNoKeyboard("Yes Renew!", "No Don't Create!"),
                cancellationToken: cancellationToken);
            return;
        }

        await botClient.SendMessage(
            chatId: message.Chat.Id,
            text: "در حال تمدید اکانت نسخه ۳...",
            replyMarkup: new ReplyKeyboardRemove(),
            cancellationToken: cancellationToken);

        using var operationTiming = XuiOperationTiming.Start();
        var serverInfo = BuildConfiguredPanelServerInfo();
        var clientResponse = await ApiServicev3.GetClientAsync(serverInfo, _configuration, currentUser.ConfigLink, cancellationToken);
        if (!clientResponse.Success || clientResponse.Obj == null)
        {
            _logger.LogTelegramHtml(BuildAdminOperationFailureLogMessage(
                "تمدید اکانت نسخه ۳ توسط ادمین",
                message.From.Id,
                "اکانت برای تمدید پیدا نشد",
                operationTiming.Snapshot()));
            await FinishWithMessageAsync(botClient, message.Chat.Id, currentUser, mainMenu, "اکانت برای تمدید پیدا نشد.", cancellationToken);
            return;
        }

        var client = clientResponse.Obj;
        var addTrafficGb = int.TryParse(currentUser.TotoalGB, out var parsedTraffic) ? parsedTraffic : 0;
        var addDays = int.TryParse(currentUser.SelectedPeriod, out var parsedDays) ? parsedDays : 0;
        var service = TryFindService(currentUser.SelectedCountry) ?? ResolveServiceForClient(client);
        var currentExpiryBeforeRenew = GetExpiryTime(client);
        var renewal = XuiV3RenewalPolicy.CalculateAdmin(client, service, addTrafficGb, addDays, "admin-renew", message.From.Id);
        var updatedClient = renewal.Payload;
        Console.WriteLine(
            $"[XUIv3] admin renew payload actor={message.From.Id}, email={client.Email}, durationDays={addDays}, currentExpiry={currentExpiryBeforeRenew}, newExpiry={updatedClient.ExpiryTime}, currentExpiryText={FormatExpiry(currentExpiryBeforeRenew)}, newExpiryText={FormatExpiry(updatedClient.ExpiryTime)}, resetTraffic={renewal.ShouldResetTraffic}, totalBytesAfter={renewal.TotalBytesAfterRenew}, targetAvailableBytes={renewal.TargetAvailableTrafficBytes}");

        var updateSucceeded = false;
        try
        {
            // The admin renewal mutation is sent exactly once with the absolute target; it is never blindly retried.
            var updateResponse = await ApiServicev3.UpdateClientAsync(
                serverInfo,
                _configuration,
                client.Email,
                updatedClient,
                cancellationToken,
                XuiV3RequestRetryMode.NoAutomaticRetry);
            updateSucceeded = updateResponse.Success;
            if (!updateSucceeded)
            {
                _logger.LogTelegramHtml(BuildAdminOperationFailureLogMessage(
                    "تمدید اکانت نسخه ۳ توسط ادمین",
                    message.From.Id,
                    "پنل تمدید را رد کرد",
                    operationTiming.Snapshot(),
                    client.Email));
                await FinishWithMessageAsync(botClient, message.Chat.Id, currentUser, mainMenu, $"تمدید ناموفق بود.\n{updateResponse.Msg}", cancellationToken);
                return;
            }
        }
        catch (Exception ex) when (ApiServicev3.IsTransientXuiTransportException(ex, cancellationToken))
        {
            // Ambiguous timeout: never re-send the update. Read the panel back and compare with the absolute target.
            var recovery = await ReadAdminRenewalTargetAsync(serverInfo, client.Email, updatedClient, cancellationToken);
            if (recovery == null)
            {
                await _activityLog.LogWarningAsync(
                    "xui_v3_admin_renew_ambiguous",
                    await GetActivityActorAsync(message.From.Id),
                    true,
                    new Dictionary<string, object>
                    {
                        ["accountEmail"] = client.Email,
                        ["serviceKey"] = service?.Key ?? string.Empty,
                        ["error"] = ex.Message ?? string.Empty
                    },
                    cancellationToken);
                throw;
            }

            client = recovery;
            updateSucceeded = true;
            Console.WriteLine(
                $"[XUIv3] admin renew recovered after ambiguous timeout. actor={message.From.Id}, email={client.Email}, totalBytes={client.TotalGB}");
        }

        if (!updateSucceeded)
            return;

        var trafficResetApplied = await ResetRenewedTrafficIfNeededAsync(serverInfo, client.Email, renewal, cancellationToken);

        // The reset above is the last panel write of this renewal, so the enable state is checked and repaired after it.
        // The step is a no-op when the panel already reports the client enabled, and it never runs at all when the
        // renewal itself failed, because a rejected renewal must never switch an account on.
        var clientActivation = await XuiV3RenewalClientActivation.EnsureClientEnabledAfterRenewalAsync(
            new XuiV3RenewalActivationRequest(
                serverInfo,
                _configuration,
                client.Email,
                RenewalApplied: updateSucceeded,
                RenewalKind: "admin-renew",
                ActorTelegramUserId: message.From.Id,
                Logger: _logger));

        await _volumeReminderStateStore.TryBeginNewCycleAfterRenewalAsync(
            serverInfo,
            client,
            renewal,
            trafficResetApplied,
            cancellationToken);
        client.TotalGB = updatedClient.TotalGB;
        client.ExpiryTime = updatedClient.ExpiryTime;
        client.Comment = updatedClient.Comment;
        client.TgId = updatedClient.TgId;
        client.Enable = updatedClient.Enable;
        // Some 3x-ui v3 responses omit the traffic object. The panel-side reset is already done;
        // only mirror the reset locally when the response actually carried counters.
        var traffic = client.Traffic;
        if (trafficResetApplied && traffic != null)
        {
            traffic.Up = 0;
            traffic.Down = 0;
        }

        await botClient.SendMessage(
            chatId: message.Chat.Id,
            text: "✅ اکانت با موفقیت تمدید شد.\n\n" + BuildClientInfo(client, serverInfo),
            parseMode: ParseMode.Html,
            cancellationToken: cancellationToken);

        await FinishWithMessageAsync(botClient, message.Chat.Id, currentUser, mainMenu, "منوی اصلی", cancellationToken);
        _logger.LogTelegramHtml(
            BuildAdminRenewLogMessage(
                currentUser,
                message.From.Id,
                client,
                serverInfo,
                addTrafficGb,
                addDays,
                operationTiming.Snapshot()));

        var actorCredUser = await GetActivityActorAsync(message.From.Id);
        var renewTiming = operationTiming.Snapshot();
        await _activityLog.LogBotActionAsync(
            "xui_v3_admin_account_renewed",
            actorCredUser,
            true,
            new Dictionary<string, object>
            {
                ["targetTelegramUserId"] = client.TgId,
                ["accountEmail"] = client.Email,
                ["trafficAddedGb"] = addTrafficGb,
                ["targetAvailableGbAfterRenew"] = renewal.TargetAvailableTrafficGb,
                ["durationAddedDays"] = addDays,
                ["finalDurationDays"] = renewal.FinalDurationDays,
                ["trafficResetApplied"] = trafficResetApplied,
                ["panelClientActiveAfterRenew"] = clientActivation.IsActive,
                ["panelClientActivationStatus"] = clientActivation.Status.ToString(),
                ["panelClientEnableRepairIssued"] = clientActivation.MutationIssued,
                ["totalGbAfterRenew"] = GetTotalBytes(client).ConvertBytesToGB(),
                ["usedGb"] = GetUsedBytes(client).ConvertBytesToGB(),
                ["expiryShamsi"] = FormatExpiry(client.ExpiryTime),
                ["subLink"] = ApiServicev3.BuildSubscriptionLink(serverInfo, client.SubId ?? client.Email),
                ["panelUrl"] = serverInfo.Url,
                ["rootPath"] = serverInfo.RootPath,
                ["comment"] = client.Comment,
                ["panelApiElapsedMs"] = (long)renewTiming.PanelApiElapsed.TotalMilliseconds,
                ["totalElapsedMs"] = (long)renewTiming.TotalElapsed.TotalMilliseconds
            },
            cancellationToken);

        var renewMetadata = TryReadMetadata(client.Comment);
        var renewalOwnership = await ResolveGozargahOwnershipAsync(client, renewMetadata, cancellationToken);
        if (renewalOwnership != null)
        {
            await QueueGozargahSyncBestEffortAsync(
                "admin-renew",
                () => _gozargahSiteSyncService.QueueUpdateAsync(
                    renewalOwnership.SiteOwnerTelegramUserId,
                    renewalOwnership.BuyerTelegramUserId,
                    client,
                    serverInfo,
                    $"admin-renew-{client.Email}-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}",
                    renewalOwnership.TenantBotId,
                    cancellationToken: cancellationToken,
                    deferSend: true));
        }

    }

    /// <summary>
    /// Reads an admin renewal target back from the panel and verifies it reached the absolute target.
    /// </summary>
    /// <param name="serverInfo">Configured XUI v3 panel descriptor used only for the read-only request.</param>
    /// <param name="email">XUI client email being renewed.</param>
    /// <param name="updatedClient">Absolute replacement payload whose target values are compared.</param>
    /// <param name="cancellationToken">Token that cancels the read-only panel request.</param>
    /// <returns>
    /// The fresh panel client when its quota and expiry already match or exceed the intended target; otherwise
    /// <c>null</c>. A null result means the admin renewal must be treated as ambiguous and never re-sent.
    /// </returns>
    /// <remarks>
    /// This is the read-only recovery for an admin renewal whose update timed out. It never sends another mutation;
    /// a failed or inconclusive read returns null so the caller can surface the ambiguity instead of replaying the
    /// update and possibly doubling the granted traffic.
    /// </remarks>
    private async Task<XuiV3Client> ReadAdminRenewalTargetAsync(
        ServerInfo serverInfo,
        string email,
        XuiV3ClientPayload updatedClient,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await ApiServicev3.GetClientAsync(serverInfo, _configuration, email, cancellationToken);
            if (!response.Success || response.Obj == null)
                return null;

            var current = response.Obj;
            var currentTotal = current.TotalGB > 0 ? current.TotalGB : current.Traffic?.TotalGB ?? 0;
            var currentExpiry = current.ExpiryTime != 0 ? current.ExpiryTime : current.Traffic?.ExpiryTime ?? 0;
            var targetReached = currentTotal >= updatedClient.TotalGB &&
                                (updatedClient.ExpiryTime < 0
                                    ? currentExpiry == updatedClient.ExpiryTime
                                    : updatedClient.ExpiryTime == 0 || currentExpiry >= updatedClient.ExpiryTime);
            return targetReached ? current : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Routes two-stage super-admin provisional callbacks for HooshPay, Tetraminator, UniquePay, and AtlasPay wallet charges.
    /// </summary>
    /// <param name="botClient">Telegram client for the owned bot through which the super-admin is working.</param>
    /// <param name="callbackQuery">Callback issued from an admin-only provider provisional approval message.</param>
    /// <param name="mainMenu">Super-admin reply keyboard used after a financial decision completes.</param>
    /// <param name="cancellationToken">Cancellation token for provider verification, users.db, wallet, ledger, and Telegram work.</param>
    /// <returns>
    /// <c>true</c> when the callback belonged to a supported provisional flow and was consumed; otherwise <c>false</c>
    /// so other callback handlers may process it.
    /// </returns>
    /// <remarks>
    /// Every provider-specific handler rechecks the configured super-admin id. Callback data carries only an internal
    /// payment row id and never an invoice secret, provider key, or raw order payload. Every confirm stage refreshes
    /// the corresponding provider before it can make a provisional financial exception.
    /// </remarks>
    public async Task<bool> TryHandleCallbackAsync(
        ITelegramBotClient botClient,
        CallbackQuery callbackQuery,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        var data = callbackQuery?.Data ?? string.Empty;
        if (data.StartsWith(TetraminatorProvisionalStartCallbackPrefix, StringComparison.Ordinal) ||
            data.StartsWith(TetraminatorProvisionalConfirmCallbackPrefix, StringComparison.Ordinal) ||
            data.StartsWith(TetraminatorProvisionalCancelCallbackPrefix, StringComparison.Ordinal))
        {
            return await TryHandleTetraminatorProvisionalCallbackAsync(
                botClient,
                callbackQuery,
                mainMenu,
                cancellationToken);
        }

        if (data.StartsWith(UniquePayProvisionalStartCallbackPrefix, StringComparison.Ordinal) ||
            data.StartsWith(UniquePayProvisionalConfirmCallbackPrefix, StringComparison.Ordinal) ||
            data.StartsWith(UniquePayProvisionalCancelCallbackPrefix, StringComparison.Ordinal))
        {
            return await TryHandleUniquePayProvisionalCallbackAsync(
                botClient,
                callbackQuery,
                mainMenu,
                cancellationToken);
        }

        if (data.StartsWith(AtlasPayProvisionalStartCallbackPrefix, StringComparison.Ordinal) ||
            data.StartsWith(AtlasPayProvisionalConfirmCallbackPrefix, StringComparison.Ordinal) ||
            data.StartsWith(AtlasPayProvisionalCancelCallbackPrefix, StringComparison.Ordinal))
        {
            return await TryHandleAtlasPayProvisionalCallbackAsync(
                botClient,
                callbackQuery,
                mainMenu,
                cancellationToken);
        }

        if (!data.StartsWith(HooshPayProvisionalStartCallbackPrefix, StringComparison.Ordinal) &&
            !data.StartsWith(HooshPayProvisionalConfirmCallbackPrefix, StringComparison.Ordinal) &&
            !data.StartsWith(HooshPayProvisionalCancelCallbackPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        if (!IsConfiguredSuperAdmin(callbackQuery.From?.Id ?? 0))
        {
            await AnswerCallbackSafelyAsync(botClient, callbackQuery, "اجازه انجام این عملیات را ندارید.", true, cancellationToken);
            return true;
        }

        var prefix = data.StartsWith(HooshPayProvisionalConfirmCallbackPrefix, StringComparison.Ordinal)
            ? HooshPayProvisionalConfirmCallbackPrefix
            : data.StartsWith(HooshPayProvisionalCancelCallbackPrefix, StringComparison.Ordinal)
                ? HooshPayProvisionalCancelCallbackPrefix
                : HooshPayProvisionalStartCallbackPrefix;
        if (!int.TryParse(data[prefix.Length..], out var paymentId) || paymentId <= 0)
        {
            await AnswerCallbackSafelyAsync(botClient, callbackQuery, "شناسه پرداخت معتبر نیست.", true, cancellationToken);
            return true;
        }

        var payment = await _workflow.ReadAsync(async db => await db.HooshPayPaymentInfos.FindAsync(new object[] { paymentId }, cancellationToken));
        if (payment == null)
        {
            await AnswerCallbackSafelyAsync(botClient, callbackQuery, "پرداخت مورد نظر پیدا نشد.", true, cancellationToken);
            return true;
        }

        if (prefix == HooshPayProvisionalCancelCallbackPrefix)
        {
            await EditProvisionalMessageAsync(
                botClient,
                callbackQuery,
                "تایید موقت شارژ لغو شد. هیچ تغییری در کیف پول کاربر انجام نشد.",
                replyMarkup: null,
                cancellationToken);
            await AnswerCallbackSafelyAsync(botClient, callbackQuery, "لغو شد.", false, cancellationToken);
            return true;
        }

        if (prefix == HooshPayProvisionalStartCallbackPrefix)
        {
            if (!CanProvisionallyApproveHooshPay(payment))
            {
                await EditProvisionalMessageAsync(
                    botClient,
                    callbackQuery,
                    BuildHooshPayPaymentInfo(payment, settlement: null) +
                    "\n\nاین پرداخت در وضعیت قابل تایید موقت نیست.",
                    replyMarkup: null,
                    cancellationToken);
                await AnswerCallbackSafelyAsync(botClient, callbackQuery, "این پرداخت قابل تایید موقت نیست.", true, cancellationToken);
                return true;
            }

            var confirmationText = "⚠️ <b>تایید موقت شارژ HooshPay</b>\n\n" +
                                   BuildHooshPayPaymentInfo(payment, settlement: null) +
                                   "\n\nاین عملیات بدون تایید رسمی HooshPay، کیف پول کاربر را شارژ می‌کند. " +
                                   "پس از تایید رسمی درگاه، فقط reconciliation و لاگ ثبت می‌شود و شارژ دوباره انجام نمی‌شود.\n\n" +
                                   "آیا تایید نهایی موقت انجام شود؟";
            var keyboard = new InlineKeyboardMarkup(new[]
            {
                new[]
                {
                    InlineKeyboardButton.WithCallbackData("✅ تایید نهایی موقت", HooshPayProvisionalConfirmCallbackPrefix + payment.Id),
                    InlineKeyboardButton.WithCallbackData("انصراف", HooshPayProvisionalCancelCallbackPrefix + payment.Id)
                }
            });
            await EditProvisionalMessageAsync(botClient, callbackQuery, confirmationText, keyboard, cancellationToken);
            await AnswerCallbackSafelyAsync(botClient, callbackQuery, "برای تایید نهایی، دکمه سبز را بزنید.", false, cancellationToken);
            return true;
        }

        await ConfirmProvisionalHooshPayAsync(botClient, callbackQuery, payment, mainMenu, cancellationToken);
        return true;
    }

    private async Task<bool> ResetRenewedTrafficIfNeededAsync(
        ServerInfo serverInfo,
        string email,
        XuiV3RenewalCalculation renewal,
        CancellationToken cancellationToken)
    {
        if (renewal?.ShouldResetTraffic != true)
            return false;

        var resetResponse = await ApiServicev3.ResetClientTrafficAsync(serverInfo, _configuration, email, cancellationToken);
        if (resetResponse.Success)
            return true;

        Console.WriteLine($"[XUIv3] admin renew traffic reset failed email={email}, msg={resetResponse.Msg}. Trying updateTraffic fallback.");
        var fallbackResponse = await ApiServicev3.UpdateClientTrafficAsync(serverInfo, _configuration, email, 0, 0, cancellationToken);
        if (fallbackResponse.Success)
            return true;

        Console.WriteLine($"[XUIv3] admin renew traffic reset fallback failed email={email}, msg={fallbackResponse.Msg}");
        return false;
    }

    private async Task HandleGetAccountInfoAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        var input = message.Text.Trim();
        var serverInfo = BuildConfiguredPanelServerInfo();

        await botClient.SendMessage(
            chatId: message.Chat.Id,
            text: "در حال دریافت اطلاعات از پنل نسخه ۳...",
            cancellationToken: cancellationToken);

        var response = await ApiServicev3.GetClientsAsync(serverInfo, _configuration, cancellationToken);
        if (!response.Success)
        {
            await FinishWithMessageAsync(botClient, message.Chat.Id, currentUser, mainMenu, $"دریافت اکانت‌ها ناموفق بود.\n{response.Msg}", cancellationToken);
            return;
        }

        var clients = response.Obj ?? new List<XuiV3Client>();
        List<XuiV3Client> matches;
        if (TryParseTelegramIdAndAccountCounter(input, out var ownerTelegramId, out var accountCounter))
        {
            matches = clients
                .Where(client => ClientBelongsToUser(client, ownerTelegramId))
                .Where(client => ClientHasAccountCounter(client, accountCounter))
                .OrderBy(client => client.Email)
                .ToList();
        }
        else if (long.TryParse(NormalizeDigits(input), out var telegramUserId))
        {
            matches = clients.Where(c => c.TgId == telegramUserId).OrderBy(c => c.Email).ToList();
        }
        else
        {
            matches = clients.Where(c => string.Equals(c.Email, input, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        if (matches.Count == 0)
        {
            await FinishWithMessageAsync(botClient, message.Chat.Id, currentUser, mainMenu, "اکانت مورد نظر روی پنل نسخه ۳ پیدا نشد.", cancellationToken);
            return;
        }

        await SendAccountInfoResultsAsync(botClient, message.Chat.Id, matches, serverInfo, cancellationToken);

        await FinishWithMessageAsync(botClient, message.Chat.Id, currentUser, mainMenu, "منوی اصلی", cancellationToken);
    }

    /// <summary>
    /// Resolves a super-admin payment identifier across NOWPayments, HooshPay, Tetraminator, UniquePay, and tenant orders.
    /// </summary>
    /// <param name="botClient">Owned-bot Telegram client serving the configured super-admin.</param>
    /// <param name="message">Admin message containing a provider/order identifier; UniquePay numeric ids require <c>UP:</c>.</param>
    /// <param name="currentUser">Bot-scoped admin state cleared when lookup handling finishes.</param>
    /// <param name="mainMenu">Reply keyboard restored after the result.</param>
    /// <param name="cancellationToken">Cancellation token for provider, database, settlement, and Telegram operations.</param>
    /// <returns>A task that completes after one provider-specific lookup result is sent.</returns>
    /// <remarks>
    /// UniquePay is checked by explicit <c>UP:&lt;id&gt;</c>, Hash ID, or Ref ID. A lookup is never payment proof: the
    /// service obtains a fresh official response and permits provisional OWNED credit only through the separate
    /// two-stage callback flow.
    /// </remarks>
    private async Task HandleNowPaymentStatusAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        var input = message.Text.Trim();
        // AtlasPay is addressed by its own namespaced local identifier so an operator can never accidentally hand a bare
        // AtlasPay row id to another provider's lookup.
        if (input.StartsWith("AP:", StringComparison.OrdinalIgnoreCase))
        {
            if (await TryHandleAtlasPayStatusAsync(botClient, message, currentUser, mainMenu, input, cancellationToken))
                return;

            await FinishWithMessageAsync(
                botClient,
                message.Chat.Id,
                currentUser,
                mainMenu,
                "پرداخت AtlasPay با این شناسه داخلی پیدا نشد.",
                cancellationToken);
            return;
        }

        if (input.StartsWith("UP:", StringComparison.OrdinalIgnoreCase))
        {
            if (await TryHandleUniquePayStatusAsync(botClient, message, currentUser, mainMenu, input, cancellationToken))
                return;

            await FinishWithMessageAsync(
                botClient,
                message.Chat.Id,
                currentUser,
                mainMenu,
                "پرداخت UniquePay با این شناسه داخلی پیدا نشد.",
                cancellationToken);
            return;
        }

        var payment = await _workflow.ReadAsync(async db => await db.SwapinoPaymentInfos
            .FirstOrDefaultAsync(p => p.OrderId == input || p.PaymentId == input || p.InvoiceId == input, cancellationToken));

        if (payment == null)
        {
            if (await TryHandleTetraminatorStatusAsync(botClient, message, currentUser, mainMenu, input, cancellationToken))
                return;
            if (await TryHandleHooshPayStatusAsync(botClient, message, currentUser, mainMenu, input, cancellationToken))
                return;
            if (await TryHandleUniquePayStatusAsync(botClient, message, currentUser, mainMenu, input, cancellationToken))
                return;
            if (await TryHandleAtlasPayStatusAsync(botClient, message, currentUser, mainMenu, input, cancellationToken))
                return;
            if (await TryHandleTenantOrderManualConfirmationAsync(botClient, message, currentUser, mainMenu, input, cancellationToken))
                return;

            await FinishWithMessageAsync(botClient, message.Chat.Id, currentUser, mainMenu, "پرداخت NOWPayments، HooshPay، تترامیناتور، UniquePay، AtlasPay یا سفارش tenant با این شناسه پیدا نشد.", cancellationToken);
            return;
        }

        var data = payment.GetNowPaymentsData();
        var isManualOrderConfirmation = string.Equals(payment.OrderId, input, StringComparison.OrdinalIgnoreCase);
        NowPaymentsSettlementResult settlement = null;

        if (isManualOrderConfirmation)
        {
            settlement = await _settlementService.ApplyManualConfirmationAsync(
                payment,
                "admin-manual-order",
                payment.ChatId == 0 ? null : payment.ChatId,
                cancellationToken);

            data = payment.GetNowPaymentsData();
        }
        else
        {
            var skipRemoteRefresh = payment.IsAddedToBalance &&
                                    payment.HasManualConfirmation() &&
                                    string.Equals(payment.PaymentStatus, NowPaymentsStatuses.Finished, StringComparison.OrdinalIgnoreCase);

            var paymentId = payment.PaymentId ?? data.PaymentId;
            if (!skipRemoteRefresh && !string.IsNullOrWhiteSpace(paymentId))
            {
                var status = await _nowPayments.GetPaymentStatusAsync(paymentId, cancellationToken);
                data.Apply(status);
                payment.SetNowPaymentsData(data);
                await _workflow.SaveAsync(cancellationToken);
            }

            if (NowPaymentsStatuses.IsPaid(data.PaymentStatus ?? payment.PaymentStatus))
            {
                settlement = await _settlementService.ApplyFinishedPaymentAsync(
                    payment,
                    "admin-check",
                    payment.ChatId == 0 ? null : payment.ChatId,
                    cancellationToken);
            }
        }

        var actorCredUser = await GetActivityActorAsync(message.From.Id);
        await _activityLog.LogBotActionAsync(
            isManualOrderConfirmation ? "nowpayments_manual_confirmed" : "nowpayments_status_checked",
            actorCredUser,
            true,
            new Dictionary<string, object>
            {
                ["orderId"] = payment.OrderId,
                ["paymentId"] = payment.PaymentId ?? data.PaymentId ?? string.Empty,
                ["invoiceId"] = payment.InvoiceId ?? data.InvoiceId ?? string.Empty,
                ["paymentStatus"] = payment.PaymentStatus ?? data.PaymentStatus ?? string.Empty,
                ["settlementStatus"] = settlement?.Status.ToString() ?? "not-applied",
                ["amountToman"] = payment.AmountToman
            },
            cancellationToken);

        if (isManualOrderConfirmation && settlement?.Status == NowPaymentsSettlementStatus.AlreadyAdded)
        {
            await FinishWithMessageAsync(
                botClient,
                message.Chat.Id,
                currentUser,
                mainMenu,
                "این تراکنش قبلاً به صورت دستی تایید شده و مبلغ آن قبلاً به حساب کاربر افزوده شده است.\n\n" +
                BuildPaymentInfo(payment, data, settlement),
                cancellationToken,
                ParseMode.Html);
            return;
        }

        await FinishWithMessageAsync(
            botClient,
            message.Chat.Id,
            currentUser,
            mainMenu,
            BuildPaymentInfo(payment, data, settlement),
            cancellationToken,
            ParseMode.Html);
    }

    /// <summary>
    /// Handles a super-admin Tetraminator lookup by local id, order id, or provider pay id.
    /// </summary>
    /// <param name="botClient">Owned-bot Telegram client serving the authenticated super-admin.</param>
    /// <param name="message">Admin message containing a Tetraminator identifier.</param>
    /// <param name="currentUser">Bot-scoped admin flow state cleared after the result is shown.</param>
    /// <param name="mainMenu">Super-admin keyboard restored after the lookup.</param>
    /// <param name="input">Internal users.db id, local order id, or provider pay id.</param>
    /// <param name="cancellationToken">Cancellation token for inquiry, settlement, users.db, and Telegram operations.</param>
    /// <returns><c>true</c> when a Tetraminator row was found and handled; otherwise <c>false</c>.</returns>
    /// <remarks>
    /// The saved pay id is always re-inquired. Tenant orders can only use official paid settlement. Pending owned
    /// wallet charges may expose the first stage of the separate two-step provisional approval flow.
    /// </remarks>
    private async Task<bool> TryHandleTetraminatorStatusAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        string input,
        CancellationToken cancellationToken)
    {
        TetraminatorPaymentInfo payment = null;
        if (int.TryParse(input, out var paymentId))
            payment = await _workflow.ReadAsync(async db => await db.TetraminatorPaymentInfos.FindAsync(new object[] { paymentId }, cancellationToken));
        payment ??= await _workflow.ReadAsync(async db => await db.TetraminatorPaymentInfos.FirstOrDefaultAsync(
            p => p.OrderId == input || p.PayId == input,
            cancellationToken));
        if (payment == null)
            return false;

        if (string.IsNullOrWhiteSpace(payment.PayId))
        {
            await FinishWithMessageAsync(
                botClient,
                message.Chat.Id,
                currentUser,
                mainMenu,
                "شناسه Pay ID تترامیناتور برای این پرداخت ثبت نشده است. ساخت فاکتور کامل نشده و هیچ تسویه‌ای انجام نشد.\n\n" + BuildTetraminatorPaymentInfo(payment, null),
                cancellationToken,
                ParseMode.Html);
            return true;
        }

        NowPaymentsSettlementResult settlement = null;
        string verificationError;
        try
        {
            var inquiry = await _tetraminator.InquiryAsync(payment.PayId, cancellationToken);
            payment.RawResponseJson = JsonConvert.SerializeObject(inquiry);
            payment.Apply(inquiry);
            var verified = TetraminatorPaymentVerifier.IsVerifiedPaid(payment, inquiry, out verificationError);
            payment.ErrorCode = verificationError;
            payment.ErrorMessage = verified ? null : verificationError;
            if (verified)
            {
                payment.PaymentStatus = TetraminatorStatuses.Paid;
                payment.PaidAtUtc ??= DateTime.UtcNow;
            }
            await _workflow.SaveAsync(cancellationToken);

            if (verified)
            {
                var isTenantOrder = string.Equals(payment.PaymentPurpose, TenantBotPaymentPurposes.TenantOrder, StringComparison.OrdinalIgnoreCase);
                settlement = isTenantOrder
                    ? await _tenantBotService.ApplyPaidTenantOrderAsync(payment, "admin-check", cancellationToken)
                    : await _tetraminatorSettlementService.ApplyOfficialPaymentAsync(
                        payment,
                        "admin-check",
                        payment.ChatId == 0 ? null : payment.ChatId,
                        cancellationToken);
            }
        }
        catch (Exception ex)
        {
            payment.ErrorCode = "provider_inquiry_failed";
            payment.ErrorMessage = ex.Message;
            payment.UpdatedAtUtc = DateTime.UtcNow;
            await _workflow.SaveAsync(cancellationToken);
            _logger.LogError(ex, "Tetraminator super-admin inquiry failed. paymentId={PaymentId}, orderId={OrderId}", payment.Id, payment.OrderId);
            await FinishWithMessageAsync(
                botClient,
                message.Chat.Id,
                currentUser,
                mainMenu,
                "استعلام تترامیناتور ناموفق بود و هیچ تسویه‌ای انجام نشد.\n\n" + BuildTetraminatorPaymentInfo(payment, settlement),
                cancellationToken,
                ParseMode.Html);
            return true;
        }

        var actor = await GetActivityActorAsync(message.From.Id);
        await _activityLog.LogBotActionAsync(
            "tetraminator_status_checked",
            actor,
            true,
            new Dictionary<string, object>
            {
                ["orderId"] = payment.OrderId ?? string.Empty,
                ["payId"] = payment.PayId ?? string.Empty,
                ["paymentStatus"] = payment.PaymentStatus ?? string.Empty,
                ["verificationError"] = payment.ErrorCode ?? string.Empty,
                ["settlementStatus"] = settlement?.Status.ToString() ?? "not-applied",
                ["amountToman"] = payment.AmountToman,
                ["isTenantOrder"] = string.Equals(payment.PaymentPurpose, TenantBotPaymentPurposes.TenantOrder, StringComparison.OrdinalIgnoreCase)
            },
            cancellationToken);

        if (settlement == null &&
            string.Equals(payment.ErrorCode, "provider_not_paid", StringComparison.Ordinal) &&
            CanProvisionallyApproveTetraminator(payment))
        {
            await _state.ClearUserStatus(currentUser);
            await botClient.SendMessage(
                message.Chat.Id,
                BuildTetraminatorPaymentInfo(payment, settlement) +
                "\n\nاین پرداخت هنوز از سمت تترامیناتور تایید نشده است. فقط در صورت اطمینان از دریافت وجه می‌توانید شارژ موقت owned wallet را آغاز کنید.",
                parseMode: ParseMode.Html,
                replyMarkup: BuildProvisionalTetraminatorStartKeyboard(payment.Id),
                cancellationToken: cancellationToken);
            await botClient.SendMessage(message.Chat.Id, "منوی اصلی", replyMarkup: mainMenu, cancellationToken: cancellationToken);
            return true;
        }

        await FinishWithMessageAsync(
            botClient,
            message.Chat.Id,
            currentUser,
            mainMenu,
            BuildTetraminatorPaymentInfo(payment, settlement),
            cancellationToken,
            ParseMode.Html);
        return true;
    }

    /// <summary>
    /// Handles the super-admin manual HooshPay payment check command.
    /// </summary>
    /// <remarks>
    /// The input may be an internal payment id, HooshPay order id, or invoice uid.
    /// Paid wallet-charge rows are settled through <see cref="HooshPaySettlementService"/>.
    /// Paid tenant-order rows are settled through <see cref="TenantBotService"/> to create the account
    /// and credit only the colleague owner's profit. A still-pending wallet charge may show the first stage of the
    /// two-step provisional-credit control; terminal failures and tenant orders never receive that control.
    /// </remarks>
    /// <param name="botClient">Telegram client used to answer the admin.</param>
    /// <param name="message">Admin message that contains the payment identifier.</param>
    /// <param name="currentUser">Bot-scoped admin state used to finish the flow.</param>
    /// <param name="mainMenu">Reply keyboard shown after the check finishes.</param>
    /// <param name="input">Payment id, order id, or invoice uid supplied by the admin.</param>
    /// <param name="cancellationToken">Cancellation token for API, database, and Telegram calls.</param>
    /// <returns><c>true</c> when a HooshPay row was found and handled; otherwise <c>false</c>.</returns>
    private async Task<bool> TryHandleHooshPayStatusAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        string input,
        CancellationToken cancellationToken)
    {
        HooshPayPaymentInfo payment = null;
        if (int.TryParse(input, out var paymentId))
            payment = await _workflow.ReadAsync(async db => await db.HooshPayPaymentInfos.FindAsync(new object[] { paymentId }, cancellationToken));

        payment ??= await _workflow.ReadAsync(async db => await db.HooshPayPaymentInfos.FirstOrDefaultAsync(
            p => p.OrderId == input || p.InvoiceUid == input,
            cancellationToken));

        if (payment == null)
            return false;

        NowPaymentsSettlementResult settlement = null;
        HooshPayInvoiceResponse invoice = null;
        HooshPayVerifyResponse verify = null;

        if (string.IsNullOrWhiteSpace(payment.InvoiceUid))
        {
            await FinishWithMessageAsync(
                botClient,
                message.Chat.Id,
                currentUser,
                mainMenu,
                "شناسه فاکتور HooshPay برای این پرداخت ثبت نشده است.\n\n" + BuildHooshPayPaymentInfo(payment, settlement),
                cancellationToken,
                ParseMode.Html);
            return true;
        }

        try
        {
            invoice = await _hooshPay.GetInvoiceAsync(payment.InvoiceUid, cancellationToken);
            payment.Apply(invoice?.data);

            verify = await _hooshPay.VerifyInvoiceAsync(payment.InvoiceUid, cancellationToken);
            payment.Apply(verify?.data);
            if (!string.IsNullOrWhiteSpace(verify?.status))
                payment.PaymentStatus = verify.status;

            payment.RawResponseJson = JsonConvert.SerializeObject(new
            {
                invoice,
                verify
            });
            await _workflow.SaveAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            payment.ErrorMessage = ex.Message;
            payment.UpdatedAtUtc = DateTime.UtcNow;
            await _workflow.SaveAsync(cancellationToken);

            await FinishWithMessageAsync(
                botClient,
                message.Chat.Id,
                currentUser,
                mainMenu,
                $"خطا در بررسی وضعیت HooshPay:\n<code>{Html(ex.Message)}</code>\n\n" + BuildHooshPayPaymentInfo(payment, settlement),
                cancellationToken,
                ParseMode.Html);
            return true;
        }

        if (verify?.paid == true || HooshPayStatuses.IsPaid(payment.PaymentStatus))
        {
            payment.PaymentStatus = HooshPayStatuses.Paid;
            await _workflow.SaveAsync(cancellationToken);
            // Admin manual checks must respect payment purpose to avoid charging tenant customers' wallets.
            var isTenantOrder = string.Equals(payment.PaymentPurpose, TenantBotPaymentPurposes.TenantOrder, StringComparison.OrdinalIgnoreCase);
            if (!isTenantOrder)
                await _hooshPaySettlementService.RecordProviderConfirmationAfterProvisionalAsync(
                    payment,
                    "admin-check",
                    cancellationToken);

            settlement = isTenantOrder
                ? await _tenantBotService.ApplyPaidTenantOrderAsync(
                    payment,
                    "admin-check",
                    cancellationToken)
                : await _hooshPaySettlementService.ApplyFinishedPaymentAsync(
                    payment,
                    "admin-check",
                    payment.ChatId == 0 ? null : payment.ChatId,
                    cancellationToken);
        }

        var actorCredUser = await GetActivityActorAsync(message.From.Id);
        await _activityLog.LogBotActionAsync(
            "hooshpay_status_checked",
            actorCredUser,
            true,
            new Dictionary<string, object>
            {
                ["orderId"] = payment.OrderId ?? string.Empty,
                ["invoiceUid"] = payment.InvoiceUid ?? string.Empty,
                ["paymentStatus"] = payment.PaymentStatus ?? string.Empty,
                ["settlementStatus"] = settlement?.Status.ToString() ?? "not-applied",
                ["amountToman"] = payment.AmountToman,
                ["payableAmountToman"] = payment.PayableAmountToman,
                ["isAddedToBalance"] = payment.IsAddedToBalance
            },
            cancellationToken);

        if (settlement == null && CanProvisionallyApproveHooshPay(payment))
        {
            await _state.ClearUserStatus(currentUser);
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: BuildHooshPayPaymentInfo(payment, settlement) +
                      "\n\nاین پرداخت هنوز از سمت HooshPay تایید نشده است. در صورت مشاهده و تایید دستی پرداخت، می‌توانید شارژ موقت انجام دهید.",
                parseMode: ParseMode.Html,
                replyMarkup: BuildProvisionalHooshPayStartKeyboard(payment.Id),
                cancellationToken: cancellationToken);
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "منوی اصلی",
                replyMarkup: mainMenu,
                cancellationToken: cancellationToken);
            return true;
        }

        await FinishWithMessageAsync(
            botClient,
            message.Chat.Id,
            currentUser,
            mainMenu,
            BuildHooshPayPaymentInfo(payment, settlement),
            cancellationToken,
            ParseMode.Html);
        return true;
    }

    /// <summary>
    /// Handles a super-admin UniquePay lookup and performs a fresh official inquiry before offering any manual action.
    /// </summary>
    /// <param name="botClient">Owned-bot Telegram client serving the configured super-admin.</param>
    /// <param name="message">Admin message containing <c>UP:id</c>, merchant Hash ID, or provider Ref ID.</param>
    /// <param name="currentUser">Bot-scoped admin flow state cleared after the lookup result is presented.</param>
    /// <param name="mainMenu">Super-admin reply keyboard restored after the status result.</param>
    /// <param name="input">Provider-qualified local id or stable UniquePay identifier; never a payment proof.</param>
    /// <param name="cancellationToken">Cancellation token for inquiry, settlement, activity logging, and Telegram work.</param>
    /// <returns><c>true</c> when a UniquePay row was found and handled; otherwise <c>false</c>.</returns>
    /// <remarks>
    /// Official paid responses use the normal owned or tenant settlement path. Only a freshly rechecked pending
    /// owned-wallet row may expose the first stage of provisional approval. Terminal, mismatch, transport-failed,
    /// tenant, and already-settled rows never receive that button.
    /// </remarks>
    private async Task<bool> TryHandleUniquePayStatusAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        string input,
        CancellationToken cancellationToken)
    {
        UniquePayPaymentInfo payment = null;
        if (TryParseUniquePayInternalId(input, out var paymentId))
        {
            payment = await _workflow.ReadAsync(async db => await db.UniquePayPaymentInfos
                .FirstOrDefaultAsync(x => x.Id == paymentId, cancellationToken));
        }
        else
        {
            payment = await _workflow.ReadAsync(async db => await db.UniquePayPaymentInfos.FirstOrDefaultAsync(
                x => x.HashId == input || x.RefId == input,
                cancellationToken));
        }

        if (payment == null)
            return false;

        var settlement = await _uniquePayReconciliation.ReconcilePaymentAsync(
            payment.Id,
            "admin-check",
            allowTerminalRecheck: true,
            cancellationToken);
        await _workflow.ReloadAsync(payment, cancellationToken);

        var actor = await GetActivityActorAsync(message.From.Id);
        await _activityLog.LogBotActionAsync(
            "uniquepay_status_checked",
            actor,
            true,
            new Dictionary<string, object>
            {
                ["paymentId"] = payment.Id,
                ["hashId"] = payment.HashId ?? string.Empty,
                ["refId"] = payment.RefId ?? string.Empty,
                ["paymentPurpose"] = payment.PaymentPurpose ?? string.Empty,
                ["paymentStatus"] = payment.PaymentStatus ?? string.Empty,
                ["settlementStatus"] = settlement.Status.ToString(),
                ["amountToman"] = payment.BaseAmountToman,
                ["errorCode"] = payment.ErrorCode ?? string.Empty
            },
            cancellationToken);

        if (UniquePaySettlementService.CanApplyProvisionalCredit(payment))
        {
            await _state.ClearUserStatus(currentUser);
            await botClient.SendMessage(
                message.Chat.Id,
                BuildUniquePayPaymentInfo(payment, settlement) +
                "\n\nاین پرداخت در استعلام تازه هنوز paid نیست. فقط در صورت اطمینان از دریافت وجه می‌توانید شارژ موقت کیف پول OWNED را آغاز کنید.",
                parseMode: ParseMode.Html,
                replyMarkup: BuildProvisionalUniquePayStartKeyboard(payment.Id),
                cancellationToken: cancellationToken);
            await botClient.SendMessage(
                message.Chat.Id,
                "منوی اصلی",
                replyMarkup: mainMenu,
                cancellationToken: cancellationToken);
            return true;
        }

        await FinishWithMessageAsync(
            botClient,
            message.Chat.Id,
            currentUser,
            mainMenu,
            BuildUniquePayPaymentInfo(payment, settlement),
            cancellationToken,
            ParseMode.Html);
        return true;
    }

    /// <summary>Parses a provider-qualified UniquePay internal payment id.</summary>
    /// <param name="input">Admin input in exact case-insensitive <c>UP:&lt;positive integer&gt;</c> form.</param>
    /// <param name="paymentId">Parsed positive users.db primary key, or zero when parsing fails.</param>
    /// <returns><c>true</c> when the provider prefix and positive numeric id are both valid.</returns>
    /// <remarks>Bare numeric ids are intentionally not accepted because payment tables can contain colliding keys.</remarks>
    private static bool TryParseUniquePayInternalId(string input, out int paymentId)
    {
        paymentId = 0;
        if (string.IsNullOrWhiteSpace(input) || !input.StartsWith("UP:", StringComparison.OrdinalIgnoreCase))
            return false;
        return int.TryParse(input[3..].Trim(), out paymentId) && paymentId > 0;
    }

    /// <summary>
    /// Handles a super-admin AtlasPay lookup by resolving exactly one trusted local payment row, requesting a fresh
    /// authoritative AtlasPay verification, and reporting the shared settlement outcome.
    /// </summary>
    /// <param name="botClient">Owned-bot Telegram client serving the configured global super-admin.</param>
    /// <param name="message">Telegram message from the configured super-admin; its sender id authorizes terminal recheck.</param>
    /// <param name="currentUser">Bot-scoped admin flow state cleared before the verification report is sent.</param>
    /// <param name="mainMenu">Super-admin reply keyboard restored after the report.</param>
    /// <param name="input">Qualified local <c>AP:</c> id, provider <c>APO:</c> order id, full merchant reference or tracking code; a lookup key, never payment proof.</param>
    /// <param name="cancellationToken">
    /// Cancellation token covering the provider request, settlement/fulfilment, activity logging, and Telegram delivery.
    /// </param>
    /// <returns>
    /// <c>true</c> when a local AtlasPay row was found and its verification report was sent; <c>false</c> when the input
    /// is not a valid AtlasPay identifier or no matching local row exists, so the caller can fall through to the next
    /// provider lookup.
    /// </returns>
    /// <remarks>
    /// This action first checks the official provider response; it never credits a wallet from a local status or a
    /// signed webhook alone. A configured super-admin may explicitly recheck a cached expired order. If AtlasPay now
    /// confirms full payment the ordinary idempotent settlement runs; if it still says expired, an eligible owned-wallet
    /// charge may offer a separate two-stage provisional decision, requiring independent bank/provider receipt proof.
    /// Tenant orders, known underpayments and ambiguous settlement claims are never offered that manual exception.
    /// Only configured global super-admins reach this handler. The report contains no API key, signing material, raw
    /// provider response or full card number.
    /// </remarks>
    private async Task<bool> TryHandleAtlasPayStatusAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        string input,
        CancellationToken cancellationToken)
    {
        if (_atlasPayReconciliation == null) return false;

        var payment = await _workflow.ReadAsync(async db =>
        {
            var matches = await BuildAtlasPayLookupQuery(db.AtlasPayPaymentInfos.AsNoTracking(), input)
                .OrderByDescending(x => x.CreatedAtUtc)
                .Take(2)
                .ToListAsync(cancellationToken);
            return matches.Count == 1 ? matches[0] : null;
        });
        if (payment == null) return false;

        // An admin may recheck a cached expired order, but only AtlasPay's own paid response authorizes official
        // settlement. A continued expired response can only be handled by a separate human-reviewed callback.
        var settlement = await _atlasPayReconciliation.ReconcilePaymentAsync(
            payment.Id, "superadmin-verify", useVerify: true, cancellationToken,
            terminalReviewAdminId: message.From.Id);
        await _workflow.ReloadAsync(payment, cancellationToken);

        var actor = await GetActivityActorAsync(message.From.Id);
        await _activityLog.LogBotActionAsync(
            "atlaspay_status_verified",
            actor,
            true,
            new Dictionary<string, object>
            {
                ["paymentId"] = payment.Id,
                ["providerOrderId"] = payment.ProviderOrderId ?? 0,
                ["trackingCode"] = payment.TrackingCode ?? string.Empty,
                ["paymentPurpose"] = payment.PaymentPurpose ?? string.Empty,
                ["paymentStatus"] = payment.ProviderStatus ?? string.Empty,
                ["settlementStatus"] = settlement.Status.ToString(),
                ["reconciliationState"] = payment.ReconciliationState ?? string.Empty,
                ["errorCode"] = payment.ErrorCode ?? string.Empty
            },
            cancellationToken);

        if (AtlasPaySettlementService.CanApplyProvisionalCredit(payment))
        {
            await _state.ClearUserStatus(currentUser);
            var guidance = string.Equals(payment.ProviderStatus, "expired", StringComparison.OrdinalIgnoreCase)
                ? "\n\n⚠️ استعلام تازه AtlasPay هنوز وضعیت expired را نشان می‌دهد؛ این وضعیت اثبات دریافت وجه نیست. " +
                  "فقط اگر واریز کامل مبلغ کل سفارش و شماره پیگیری را در تسویه‌حساب درگاه و حساب بانکی بررسی کرده‌اید، " +
                  "می‌توانید تصمیم دستی دومرحله‌ای برای شارژ موقت کیف پول را آغاز کنید."
                : "\n\nاین پرداخت در استعلام تازه هنوز توسط AtlasPay تایید نشده است. فقط در صورت اطمینان از دریافت وجه می‌توانید شارژ موقت کیف پول را آغاز کنید.";
            await botClient.SendMessage(
                message.Chat.Id,
                BuildAtlasPayPaymentInfo(payment, settlement) + guidance,
                parseMode: ParseMode.Html,
                replyMarkup: BuildProvisionalAtlasPayStartKeyboard(payment.Id),
                cancellationToken: cancellationToken);
            await botClient.SendMessage(
                message.Chat.Id,
                "منوی اصلی",
                replyMarkup: mainMenu,
                cancellationToken: cancellationToken);
            return true;
        }

        await FinishWithMessageAsync(
            botClient,
            message.Chat.Id,
            currentUser,
            mainMenu,
            BuildAtlasPayPaymentInfo(payment, settlement),
            cancellationToken,
            ParseMode.Html);
        return true;
    }

    /// <summary>Builds the exact AtlasPay lookup used by the super-admin payment verification flow.</summary>
    /// <param name="payments">AtlasPay payment query rooted in users.db.</param>
    /// <param name="input">
    /// One of: <c>AP:&lt;localId&gt;</c>, <c>APO:&lt;providerOrderId&gt;</c>, full merchant ref,
    /// tracking code with or without <c>#</c>, or the bare 32-character merchant-ref suffix.
    /// </param>
    /// <returns>A query containing only exact identifier matches; the caller rejects ambiguous multi-row results.</returns>
    /// <remarks>
    /// Bare numeric values are never interpreted as AtlasPay local/provider ids, preventing cross-provider ambiguity in
    /// the shared payment verification flow. The 32-character suffix is expanded only to the canonical
    /// <c>AtlasPay-&lt;suffix&gt;</c> merchant reference form.
    /// </remarks>
    internal static IQueryable<AtlasPayPaymentInfo> BuildAtlasPayLookupQuery(
        IQueryable<AtlasPayPaymentInfo> payments,
        string input)
    {
        var value = input?.Trim() ?? string.Empty;
        if (TryParseAtlasPayInternalId(value, out var localId))
            return payments.Where(x => x.Id == localId);

        if (value.StartsWith("APO:", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(value[4..].Trim(), out var providerOrderId) &&
            providerOrderId > 0)
        {
            return payments.Where(x => x.ProviderOrderId == providerOrderId);
        }

        if (value.StartsWith("#", StringComparison.Ordinal))
            value = value[1..].Trim();

        var merchantRef = value;
        if (value.Length == 32 && value.All(Uri.IsHexDigit))
            merchantRef = "AtlasPay-" + value;

        if (string.IsNullOrWhiteSpace(value))
            return payments.Where(_ => false);

        return payments.Where(x =>
            x.MerchantOrderRef == value ||
            x.MerchantOrderRef == merchantRef ||
            x.TrackingCode == value);
    }

    /// <summary>Parses a provider-qualified AtlasPay internal payment id.</summary>
    /// <param name="input">Admin input in exact case-insensitive <c>AP:&lt;positive integer&gt;</c> form.</param>
    /// <param name="paymentId">Parsed positive users.db primary key, or zero when parsing fails.</param>
    /// <returns><c>true</c> when the provider prefix and a positive numeric id are both present.</returns>
    /// <remarks>A bare numeric id is deliberately rejected so another provider's local id cannot be misaddressed.</remarks>
    private static bool TryParseAtlasPayInternalId(string input, out int paymentId)
    {
        paymentId = 0;
        if (string.IsNullOrWhiteSpace(input) || !input.StartsWith("AP:", StringComparison.OrdinalIgnoreCase))
            return false;
        return int.TryParse(input[3..].Trim(), out paymentId) && paymentId > 0;
    }

    /// <summary>
    /// Builds the HTML-safe AtlasPay verification report shown to a super-admin.
    /// </summary>
    /// <param name="payment">Local AtlasPay row containing provider observations, linkage, and audit flags.</param>
    /// <param name="settlement">Result of the immediately preceding authoritative verification attempt.</param>
    /// <returns>
    /// HTML text containing the local identifier, provider identity, amounts, settlement state, automatic-polling state,
    /// and a single human-readable outcome line. It never contains the API key, signing material, or full card numbers.
    /// </returns>
    /// <remarks>
    /// The report deliberately separates the business amount (<c>BaseAmountToman</c>, what the application credits or
    /// fulfils) from the customer-facing transfer amount (<c>TotalAmountToman</c>) and the actually received amount, so an
    /// operator can see an accepted underpayment without ever treating it as a full payment.
    /// </remarks>
    private static string BuildAtlasPayPaymentInfo(AtlasPayPaymentInfo payment, NowPaymentsSettlementResult settlement)
        => "🧾 <b>وضعیت پرداخت AtlasPay</b>\n\n" +
           $"شناسه داخلی: <code>AP:{payment.Id}</code>\n" +
           $"سفارش provider: <code>{payment.ProviderOrderId}</code>\n" +
           $"شماره پیگیری: <code>{Html(payment.TrackingCode)}</code>\n" +
           $"وضعیت provider: <code>{Html(payment.ProviderStatus)}</code>\n" +
           $"هدف پرداخت: <code>{Html(payment.PaymentPurpose)}</code>\n" +
           $"ربات: <code>{Html(payment.BotId)}</code> / <code>{Html(payment.BotUsername)}</code>\n" +
           $"سفارش ربات فروشگاهی: <code>{payment.TenantBotOrderId}</code>\n" +
           $"کاربر تلگرام: <code>{payment.TelegramUserId}</code>\n" +
           $"مبلغ پایه: <code>{Html(payment.BaseAmountToman.FormatCurrency())}</code>\n" +
           $"مبلغ کل پرداخت: <code>{Html(payment.TotalAmountToman?.FormatCurrency())}</code>\n" +
           $"کارمزد نمایشی: <code>۱۲٪</code>\n" +
           $"مبلغ دریافتی واقعی: <code>{Html(payment.ActualReceivedAmountToman?.FormatCurrency())}</code>\n" +
           $"نیاز به تحویل دستی: <code>{(payment.RequiresManualDelivery ? "بله" : "خیر")}</code>\n" +
           $"وضعیت تسویه: <code>{Html(payment.SettlementState)}</code>\n" +
           $"پایش/ریکاوری: <code>{Html(payment.ReconciliationState)}</code>\n" +
           $"اعمال شده روی کیف پول: <code>{(payment.IsAddedToBalance ? "بله" : "خیر")}</code>\n" +
           $"تایید موقت سوپرادمین: <code>{(payment.IsProvisionallyApproved ? "بله" : "خیر")}</code>\n" +
           $"تاییدکننده موقت: <code>{payment.ProvisionalApprovedByTelegramUserId}</code>\n" +
           $"زمان تایید موقت: <code>{Html(payment.ProvisionalApprovedAtUtc?.AddMinutes(210).ConvertToHijriShamsi())}</code>\n" +
           $"تایید رسمی بعد از موقت: <code>{Html(payment.ProviderConfirmedAfterProvisionalAtUtc?.AddMinutes(210).ConvertToHijriShamsi())}</code>\n" +
           $"Webhook event: <code>{Html(payment.WebhookEvent ?? "-")}</code>\n" +
           $"Webhook received: <code>{Html(payment.WebhookReceivedAtUtc?.AddMinutes(210).ConvertToHijriShamsi())}</code>\n" +
           $"Webhook processed: <code>{Html(payment.WebhookProcessedAtUtc?.AddMinutes(210).ConvertToHijriShamsi())}</code>\n" +
           $"موجودی قبل: <code>{Html(payment.BalanceBefore?.FormatCurrency())}</code>\n" +
           $"موجودی بعد: <code>{Html(payment.BalanceAfter?.FormatCurrency())}</code>\n" +
           $"کد خطا: <code>{Html(payment.ErrorCode ?? "-")}</code>\n" +
           "\n" + BuildAtlasPayOutcomeLine(payment, settlement);

    /// <summary>
    /// Maps the current AtlasPay payment and settlement state to one operator-facing outcome sentence.
    /// </summary>
    /// <param name="payment">Local AtlasPay row read after the verification attempt.</param>
    /// <param name="settlement">Result of the verification attempt; may be null.</param>
    /// <returns>
    /// A short Persian sentence distinguishing settled-now, already-settled, manual-delivery review, permanent provider
    /// error, exhausted automatic retries, provider-terminal states, and still-pending payments.
    /// </returns>
    /// <remarks>
    /// The order of the checks matters: an accepted underpayment and a stopped reconciliation are both reported ahead of
    /// the generic pending sentence so an operator is never told a payment is merely pending when it actually needs a
    /// decision or provider investigation.
    /// </remarks>
    private static string BuildAtlasPayOutcomeLine(AtlasPayPaymentInfo payment, NowPaymentsSettlementResult settlement)
    {
        if (payment.IsProvisionallyApproved && !payment.ProviderConfirmedAfterProvisionalAtUtc.HasValue)
            return "⚠️ کیف پول به‌صورت موقت توسط سوپرادمین شارژ شده است؛ تایید رسمی AtlasPay هنوز ثبت نشده و شارژ دوباره انجام نخواهد شد.";
        if (payment.IsProvisionallyApproved && payment.ProviderConfirmedAfterProvisionalAtUtc.HasValue)
            return "✅ شارژ موقت قبلی بعداً توسط AtlasPay رسماً تایید شد؛ هیچ اعتبار اضافه‌ای دوباره اعمال نشد.";
        if (settlement?.Status == NowPaymentsSettlementStatus.Applied)
            return "✅ استعلام رسمی تایید شد و تسویه/تحویل انجام شد.";
        if (settlement?.Status == NowPaymentsSettlementStatus.AlreadyAdded)
            return "ℹ️ این پرداخت قبلاً تسویه شده است و دوباره اعمال نشد.";
        if (payment.RequiresManualDelivery ||
            string.Equals(payment.SettlementState, AtlasPaySettlementStates.ManualReview, StringComparison.Ordinal))
            return "⚠️ کسری واریز پذیرفته شده است؛ پیش از تحویل خودکار نیاز به بررسی دستی دارد.";
        if (string.Equals(payment.ReconciliationState, AtlasPayReconciliationStates.Escalated, StringComparison.Ordinal))
            return string.Equals(payment.ErrorCode, AtlasPayFailureCodes.ProviderAuthFailed, StringComparison.Ordinal)
                ? "⚠️ کلید API اطلس‌پی پذیرفته نشد؛ پایش خودکار متوقف شده و تنظیمات درگاه باید بررسی شود."
                : "⚠️ استعلام رسمی با خطای دائمی درگاه مواجه شد؛ پایش خودکار متوقف شده و موضوع نیازمند بررسی است.";
        if (string.Equals(payment.ReconciliationState, AtlasPayReconciliationStates.Exhausted, StringComparison.Ordinal))
            return "⚠️ سقف تلاش‌های خودکار تمام شده است؛ پرداخت هنوز تسویه نشده و بررسی دستی لازم است.";
        if (AtlasPayStatuses.IsTerminal(payment.ProviderStatus))
            return payment.ProviderStatus switch
            {
                "expired" => "⌛ مهلت پرداخت منقضی شده است.",
                "cancelled" => "🚫 پرداخت لغو شده است.",
                _ => "❌ پرداخت توسط درگاه رد شده است."
            };
        if (string.Equals(payment.ErrorCode, AtlasPayFailureCodes.ProviderOrderNotFound, StringComparison.Ordinal))
            return "⚠️ سفارش در اطلس‌پی پیدا نشد یا متعلق به این فروشگاه نیست.";
        return "⏳ پرداخت هنوز توسط درگاه تایید نشده است.";
    }

    /// <summary>Handles start, confirmation, and cancellation callbacks for UniquePay provisional wallet credit.</summary>
    /// <param name="botClient">Owned-bot Telegram client serving the callback.</param>
    /// <param name="callbackQuery">Admin callback containing only a local UniquePay row id.</param>
    /// <param name="mainMenu">Super-admin reply keyboard restored after the final decision.</param>
    /// <param name="cancellationToken">Cancellation token for provider, wallet, ledger, users.db, and Telegram work.</param>
    /// <returns><c>true</c> because the caller invokes this method only for UniquePay provisional prefixes.</returns>
    /// <remarks>
    /// Every stage rechecks configured-super-admin authorization. The final stage waits for a fresh official inquiry;
    /// only a still-pending owned-wallet row may be credited provisionally. Tenant orders and financial mismatches are
    /// rejected even if callback data is replayed or manually forged.
    /// </remarks>
    private async Task<bool> TryHandleUniquePayProvisionalCallbackAsync(
        ITelegramBotClient botClient,
        CallbackQuery callbackQuery,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (!IsConfiguredSuperAdmin(callbackQuery.From?.Id ?? 0))
        {
            await AnswerCallbackSafelyAsync(botClient, callbackQuery, "اجازه انجام این عملیات را ندارید.", true, cancellationToken);
            return true;
        }

        var data = callbackQuery.Data ?? string.Empty;
        var prefix = data.StartsWith(UniquePayProvisionalConfirmCallbackPrefix, StringComparison.Ordinal)
            ? UniquePayProvisionalConfirmCallbackPrefix
            : data.StartsWith(UniquePayProvisionalCancelCallbackPrefix, StringComparison.Ordinal)
                ? UniquePayProvisionalCancelCallbackPrefix
                : UniquePayProvisionalStartCallbackPrefix;
        if (!int.TryParse(data[prefix.Length..], out var paymentId) || paymentId <= 0)
        {
            await AnswerCallbackSafelyAsync(botClient, callbackQuery, "شناسه پرداخت UniquePay معتبر نیست.", true, cancellationToken);
            return true;
        }

        var payment = await _workflow.ReadAsync(async db => await db.UniquePayPaymentInfos.FindAsync(new object[] { paymentId }, cancellationToken));
        if (payment == null)
        {
            await AnswerCallbackSafelyAsync(botClient, callbackQuery, "پرداخت UniquePay پیدا نشد.", true, cancellationToken);
            return true;
        }

        if (prefix == UniquePayProvisionalCancelCallbackPrefix)
        {
            await EditProvisionalMessageAsync(
                botClient,
                callbackQuery,
                "تایید موقت UniquePay لغو شد. هیچ تغییری در کیف پول انجام نشد.",
                null,
                cancellationToken);
            await AnswerCallbackSafelyAsync(botClient, callbackQuery, "لغو شد.", false, cancellationToken);
            return true;
        }

        if (prefix == UniquePayProvisionalStartCallbackPrefix)
        {
            if (!UniquePaySettlementService.CanApplyProvisionalCredit(payment))
            {
                await EditProvisionalMessageAsync(
                    botClient,
                    callbackQuery,
                    BuildUniquePayPaymentInfo(payment, null) + "\n\nاین پرداخت برای تایید موقت مجاز نیست.",
                    null,
                    cancellationToken);
                await AnswerCallbackSafelyAsync(botClient, callbackQuery, "این پرداخت قابل تایید موقت نیست.", true, cancellationToken);
                return true;
            }

            var keyboard = new InlineKeyboardMarkup(new[]
            {
                new[]
                {
                    InlineKeyboardButton.WithCallbackData("✅ تایید نهایی موقت", UniquePayProvisionalConfirmCallbackPrefix + payment.Id),
                    InlineKeyboardButton.WithCallbackData("انصراف", UniquePayProvisionalCancelCallbackPrefix + payment.Id)
                }
            });
            await EditProvisionalMessageAsync(
                botClient,
                callbackQuery,
                "⚠️ <b>تایید موقت شارژ UniquePay</b>\n\n" +
                BuildUniquePayPaymentInfo(payment, null) +
                "\n\nدر مرحله نهایی UniquePay دوباره استعلام می‌شود. اگر همچنان paid نباشد، فقط مبلغ پایه ذخیره‌شده به کیف پول OWNED اضافه می‌شود. تایید رسمی بعدی اعتبار یا ledger را دوباره افزایش نمی‌دهد.\n\nآیا ادامه می‌دهید؟",
                keyboard,
                cancellationToken);
            await AnswerCallbackSafelyAsync(botClient, callbackQuery, "برای تایید نهایی، دکمه سبز را بزنید.", false, cancellationToken);
            return true;
        }

        await ConfirmProvisionalUniquePayAsync(botClient, callbackQuery, payment, mainMenu, cancellationToken);
        return true;
    }

    /// <summary>Performs the fresh provider check and final UniquePay provisional-credit decision.</summary>
    /// <param name="botClient">Owned-bot Telegram client used to edit the protected admin message.</param>
    /// <param name="callbackQuery">Final callback from a configured super-admin.</param>
    /// <param name="payment">Tracked UniquePay row selected by internal users.db id.</param>
    /// <param name="mainMenu">Super-admin reply keyboard restored after processing.</param>
    /// <param name="cancellationToken">Cancellation token for inquiry, settlement, audit, and Telegram operations.</param>
    /// <returns>A task completing after official settlement, provisional credit, duplicate detection, or safe rejection.</returns>
    private async Task ConfirmProvisionalUniquePayAsync(
        ITelegramBotClient botClient,
        CallbackQuery callbackQuery,
        UniquePayPaymentInfo payment,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        try
        {
            var settlement = await _uniquePayReconciliation.ReconcileAndApplyProvisionalAsync(
                payment.Id,
                callbackQuery.From.Id,
                payment.ChatId == 0 ? null : payment.ChatId,
                "admin-provisional-confirm-refresh",
                cancellationToken);
            await _workflow.ReloadAsync(payment, cancellationToken);

            if (UniquePayStatuses.IsPaid(payment.PaymentStatus))
            {
                await EditProvisionalMessageAsync(
                    botClient,
                    callbackQuery,
                    "UniquePay در بررسی نهایی پرداخت را تایید کرد؛ مسیر رسمی اجرا شد.\n\n" +
                    BuildUniquePayPaymentInfo(payment, settlement),
                    null,
                    cancellationToken);
                await AnswerCallbackSafelyAsync(botClient, callbackQuery, "پرداخت رسمی بررسی و تسویه شد.", false, cancellationToken);
                return;
            }

            if (settlement.Status == NowPaymentsSettlementStatus.Applied && payment.IsProvisionallyApproved)
            {
                try
                {
                    // The financial audit is already durable in users.db and the wallet ledger. A secondary activity
                    // file failure must not misreport the successfully applied credit as a failed financial action.
                    var actor = await GetActivityActorAsync(callbackQuery.From.Id);
                    await _activityLog.LogBotActionAsync(
                        "uniquepay_provisional_wallet_approved",
                        actor,
                        true,
                        new Dictionary<string, object>
                        {
                            ["paymentId"] = payment.Id,
                            ["hashId"] = payment.HashId ?? string.Empty,
                            ["refId"] = payment.RefId ?? string.Empty,
                            ["paymentStatus"] = payment.PaymentStatus ?? string.Empty,
                            ["settlementStatus"] = settlement.Status.ToString(),
                            ["amountToman"] = payment.BaseAmountToman,
                            ["approvedByTelegramUserId"] = callbackQuery.From.Id
                        },
                        cancellationToken);
                }
                catch (Exception activityException)
                {
                    _logger.LogWarning(
                        activityException,
                        "UniquePay provisional activity-file audit failed after durable credit. paymentId={PaymentId}, approvedBy={ApprovedBy}",
                        payment.Id,
                        callbackQuery.From.Id);
                }
                await EditProvisionalMessageAsync(
                    botClient,
                    callbackQuery,
                    "✅ شارژ موقت UniquePay ثبت شد.\n\n" + BuildUniquePayPaymentInfo(payment, settlement),
                    null,
                    cancellationToken);
                await AnswerCallbackSafelyAsync(botClient, callbackQuery, "شارژ موقت ثبت شد.", false, cancellationToken);
                return;
            }

            if (payment.IsAddedToBalance)
            {
                await EditProvisionalMessageAsync(
                    botClient,
                    callbackQuery,
                    (payment.IsProvisionallyApproved
                        ? "شارژ موقت UniquePay ثبت شده و دوباره اعمال نشد.\n\n"
                        : "این پرداخت قبلاً به کیف پول اضافه شده و دوباره اعمال نشد.\n\n") +
                    BuildUniquePayPaymentInfo(payment, settlement),
                    null,
                    cancellationToken);
                await AnswerCallbackSafelyAsync(botClient, callbackQuery, "قبلاً اعمال شده است.", false, cancellationToken);
                return;
            }

            if (!UniquePaySettlementService.CanApplyProvisionalCredit(payment))
            {
                await EditProvisionalMessageAsync(
                    botClient,
                    callbackQuery,
                    BuildUniquePayPaymentInfo(payment, settlement) +
                    "\n\nتایید موقت انجام نشد؛ پاسخ تازه provider یا وضعیت محلی اجازه این عملیات را نمی‌دهد.",
                    null,
                    cancellationToken);
                await AnswerCallbackSafelyAsync(botClient, callbackQuery, "تایید موقت مجاز نیست.", true, cancellationToken);
                return;
            }

            await EditProvisionalMessageAsync(
                botClient,
                callbackQuery,
                "شارژ موقت UniquePay اعمال نشد.\n\n" + BuildUniquePayPaymentInfo(payment, settlement),
                null,
                cancellationToken);
            await AnswerCallbackSafelyAsync(
                botClient,
                callbackQuery,
                "شارژ موقت اعمال نشد.",
                true,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "UniquePay provisional wallet confirmation failed. paymentId={PaymentId}, hashId={HashId}, approvedBy={ApprovedBy}",
                payment.Id,
                payment.HashId,
                callbackQuery.From?.Id);
            await EditProvisionalMessageAsync(
                botClient,
                callbackQuery,
                "تایید موقت UniquePay انجام نشد. استعلام نهایی یا عملیات مالی ناموفق بود.",
                null,
                cancellationToken);
            await AnswerCallbackSafelyAsync(botClient, callbackQuery, "تایید موقت انجام نشد.", true, cancellationToken);
        }
        finally
        {
            if (callbackQuery.Message?.Chat.Id is long chatId && chatId != 0)
            {
                try
                {
                    await botClient.SendMessage(chatId, "منوی اصلی", replyMarkup: mainMenu, cancellationToken: cancellationToken);
                }
                catch (ApiRequestException ex) when (ex.ErrorCode == 403 || ex.ErrorCode == 400)
                {
                    _logger.LogWarning(ex, "Could not restore the super-admin menu after UniquePay provisional decision. chatId={ChatId}", chatId);
                }
            }
        }
    }

    /// <summary>
    /// Handles both stages and cancellation of a super-admin Tetraminator provisional wallet approval.
    /// </summary>
    /// <param name="botClient">Owned-bot Telegram client serving the super-admin callback.</param>
    /// <param name="callbackQuery">Callback containing only the local users.db payment id.</param>
    /// <param name="mainMenu">Super-admin keyboard restored after a final decision.</param>
    /// <param name="cancellationToken">Cancellation token for inquiry, settlement, database, and Telegram work.</param>
    /// <returns><c>true</c> because the caller invokes this method only for Tetraminator callback prefixes.</returns>
    /// <remarks>
    /// The confirm stage re-inquires the provider. A newly paid response uses official settlement. Only a still-pending
    /// owned wallet charge may be provisionally credited; tenant payments are rejected regardless of callback data.
    /// </remarks>
    private async Task<bool> TryHandleTetraminatorProvisionalCallbackAsync(
        ITelegramBotClient botClient,
        CallbackQuery callbackQuery,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (!IsConfiguredSuperAdmin(callbackQuery.From?.Id ?? 0))
        {
            await AnswerCallbackSafelyAsync(botClient, callbackQuery, "اجازه انجام این عملیات را ندارید.", true, cancellationToken);
            return true;
        }

        var data = callbackQuery.Data ?? string.Empty;
        var prefix = data.StartsWith(TetraminatorProvisionalConfirmCallbackPrefix, StringComparison.Ordinal)
            ? TetraminatorProvisionalConfirmCallbackPrefix
            : data.StartsWith(TetraminatorProvisionalCancelCallbackPrefix, StringComparison.Ordinal)
                ? TetraminatorProvisionalCancelCallbackPrefix
                : TetraminatorProvisionalStartCallbackPrefix;
        if (!int.TryParse(data[prefix.Length..], out var paymentId) || paymentId <= 0)
        {
            await AnswerCallbackSafelyAsync(botClient, callbackQuery, "شناسه پرداخت معتبر نیست.", true, cancellationToken);
            return true;
        }

        var payment = await _workflow.ReadAsync(async db => await db.TetraminatorPaymentInfos.FindAsync(new object[] { paymentId }, cancellationToken));
        if (payment == null)
        {
            await AnswerCallbackSafelyAsync(botClient, callbackQuery, "پرداخت تترامیناتور پیدا نشد.", true, cancellationToken);
            return true;
        }

        if (prefix == TetraminatorProvisionalCancelCallbackPrefix)
        {
            await EditProvisionalMessageAsync(
                botClient,
                callbackQuery,
                "تایید موقت تترامیناتور لغو شد. هیچ تغییری در کیف پول انجام نشد.",
                null,
                cancellationToken);
            await AnswerCallbackSafelyAsync(botClient, callbackQuery, "لغو شد.", false, cancellationToken);
            return true;
        }

        if (prefix == TetraminatorProvisionalStartCallbackPrefix)
        {
            if (!CanProvisionallyApproveTetraminator(payment))
            {
                await EditProvisionalMessageAsync(
                    botClient,
                    callbackQuery,
                    BuildTetraminatorPaymentInfo(payment, null) + "\n\nاین پرداخت برای تایید موقت مجاز نیست.",
                    null,
                    cancellationToken);
                await AnswerCallbackSafelyAsync(botClient, callbackQuery, "این پرداخت قابل تایید موقت نیست.", true, cancellationToken);
                return true;
            }

            var keyboard = new InlineKeyboardMarkup(new[]
            {
                new[]
                {
                    InlineKeyboardButton.WithCallbackData("✅ تایید نهایی موقت", TetraminatorProvisionalConfirmCallbackPrefix + payment.Id),
                    InlineKeyboardButton.WithCallbackData("انصراف", TetraminatorProvisionalCancelCallbackPrefix + payment.Id)
                }
            });
            await EditProvisionalMessageAsync(
                botClient,
                callbackQuery,
                "⚠️ <b>تایید موقت شارژ تترامیناتور</b>\n\n" +
                BuildTetraminatorPaymentInfo(payment, null) +
                "\n\nدر مرحله نهایی provider دوباره استعلام می‌شود. اگر هنوز paid نباشد، کیف پول owned بدون تایید رسمی شارژ خواهد شد؛ تایید رسمی بعدی فقط audit ثبت می‌کند.\n\nآیا ادامه می‌دهید؟",
                keyboard,
                cancellationToken);
            await AnswerCallbackSafelyAsync(botClient, callbackQuery, "برای تایید نهایی، دکمه سبز را بزنید.", false, cancellationToken);
            return true;
        }

        await ConfirmProvisionalTetraminatorAsync(botClient, callbackQuery, payment, mainMenu, cancellationToken);
        return true;
    }

    /// <summary>
    /// Re-inquires Tetraminator and applies either official or provisional owned-wallet settlement.
    /// </summary>
    /// <param name="botClient">Telegram client used to edit the admin decision message.</param>
    /// <param name="callbackQuery">Final confirmation callback from a configured super-admin.</param>
    /// <param name="payment">Tracked Tetraminator owned-wallet payment selected by internal id.</param>
    /// <param name="mainMenu">Super-admin keyboard restored after processing.</param>
    /// <param name="cancellationToken">Cancellation token for provider, wallet, ledger, users.db, and Telegram work.</param>
    /// <returns>A task completing after a safe official, provisional, or rejected outcome.</returns>
    private async Task ConfirmProvisionalTetraminatorAsync(
        ITelegramBotClient botClient,
        CallbackQuery callbackQuery,
        TetraminatorPaymentInfo payment,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!CanProvisionallyApproveTetraminator(payment))
                throw new InvalidOperationException("این پرداخت در وضعیت قابل تایید موقت نیست.");

            var inquiry = await _tetraminator.InquiryAsync(payment.PayId, cancellationToken);
            payment.RawResponseJson = JsonConvert.SerializeObject(inquiry);
            payment.Apply(inquiry);
            var verified = TetraminatorPaymentVerifier.IsVerifiedPaid(payment, inquiry, out var errorCode);
            payment.ErrorCode = errorCode;
            payment.ErrorMessage = verified ? null : errorCode;
            if (verified)
            {
                payment.PaymentStatus = TetraminatorStatuses.Paid;
                payment.PaidAtUtc ??= DateTime.UtcNow;
            }
            await _workflow.SaveAsync(cancellationToken);

            if (verified)
            {
                var official = await _tetraminatorSettlementService.ApplyOfficialPaymentAsync(
                    payment,
                    "admin-provisional-confirm-refresh",
                    payment.ChatId == 0 ? null : payment.ChatId,
                    cancellationToken);
                await EditProvisionalMessageAsync(
                    botClient,
                    callbackQuery,
                    "تترامیناتور در بررسی نهایی پرداخت را تایید کرد؛ تسویه رسمی انجام شد.\n\n" + BuildTetraminatorPaymentInfo(payment, official),
                    null,
                    cancellationToken);
                await AnswerCallbackSafelyAsync(botClient, callbackQuery, "پرداخت رسمی تایید و تسویه شد.", false, cancellationToken);
                return;
            }

            if (!string.Equals(errorCode, "provider_not_paid", StringComparison.Ordinal) || !CanProvisionallyApproveTetraminator(payment))
            {
                await EditProvisionalMessageAsync(
                    botClient,
                    callbackQuery,
                    BuildTetraminatorPaymentInfo(payment, null) + "\n\nتایید موقت انجام نشد؛ پاسخ جدید provider اجازه این عملیات را نمی‌دهد.",
                    null,
                    cancellationToken);
                await AnswerCallbackSafelyAsync(botClient, callbackQuery, "تایید موقت مجاز نیست.", true, cancellationToken);
                return;
            }

            var provisional = await _tetraminatorSettlementService.ApplyProvisionalPaymentAsync(
                payment,
                callbackQuery.From.Id,
                payment.ChatId == 0 ? null : payment.ChatId,
                cancellationToken);
            var actor = await GetActivityActorAsync(callbackQuery.From.Id);
            await _activityLog.LogBotActionAsync(
                "tetraminator_provisional_wallet_approved",
                actor,
                true,
                new Dictionary<string, object>
                {
                    ["orderId"] = payment.OrderId ?? string.Empty,
                    ["payId"] = payment.PayId ?? string.Empty,
                    ["paymentStatus"] = payment.PaymentStatus ?? string.Empty,
                    ["settlementStatus"] = provisional.Status.ToString(),
                    ["amountToman"] = payment.AmountToman,
                    ["approvedByTelegramUserId"] = callbackQuery.From.Id
                },
                cancellationToken);
            await EditProvisionalMessageAsync(
                botClient,
                callbackQuery,
                provisional.Status == NowPaymentsSettlementStatus.Applied
                    ? "✅ شارژ موقت تترامیناتور ثبت شد.\n\n" + BuildTetraminatorPaymentInfo(payment, provisional)
                    : "شارژ موقت اعمال نشد.\n\n" + BuildTetraminatorPaymentInfo(payment, provisional),
                null,
                cancellationToken);
            await AnswerCallbackSafelyAsync(
                botClient,
                callbackQuery,
                provisional.Status == NowPaymentsSettlementStatus.Applied ? "شارژ موقت ثبت شد." : "شارژ موقت اعمال نشد.",
                provisional.Status != NowPaymentsSettlementStatus.Applied,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Tetraminator provisional wallet confirmation failed. paymentId={PaymentId}, orderId={OrderId}, approvedBy={ApprovedBy}",
                payment.Id,
                payment.OrderId,
                callbackQuery.From?.Id);
            await EditProvisionalMessageAsync(
                botClient,
                callbackQuery,
                "تایید موقت تترامیناتور انجام نشد. پاسخ provider قابل تایید نبود.",
                null,
                cancellationToken);
            await AnswerCallbackSafelyAsync(botClient, callbackQuery, "تایید موقت انجام نشد.", true, cancellationToken);
        }
        finally
        {
            if (callbackQuery.Message?.Chat.Id is long chatId && chatId != 0)
            {
                try
                {
                    await botClient.SendMessage(chatId, "منوی اصلی", replyMarkup: mainMenu, cancellationToken: cancellationToken);
                }
                catch (ApiRequestException ex) when (ex.ErrorCode is 400 or 403)
                {
                    _logger.LogWarning(ex, "Could not restore the super-admin menu after Tetraminator provisional decision. chatId={ChatId}", chatId);
                }
            }
        }
    }

    /// <summary>
    /// Determines whether a Tetraminator row can receive a super-admin provisional owned-wallet credit.
    /// </summary>
    /// <param name="payment">Payment row whose latest provider observation is stored locally.</param>
    /// <returns>
    /// <c>true</c> only for an unsettled, non-terminal owned wallet charge with a saved provider pay id.
    /// </returns>
    private static bool CanProvisionallyApproveTetraminator(TetraminatorPaymentInfo payment)
        => payment != null &&
           !payment.IsAddedToBalance &&
           !string.Equals(payment.PaymentPurpose, TenantBotPaymentPurposes.TenantOrder, StringComparison.OrdinalIgnoreCase) &&
           !TetraminatorStatuses.IsPaid(payment.PaymentStatus) &&
           !IsTetraminatorFinalFailure(payment.PaymentStatus) &&
           !string.IsNullOrWhiteSpace(payment.PayId);

    /// <summary>
    /// Recognizes provider statuses that must never be overridden by provisional approval.
    /// </summary>
    /// <param name="status">Latest normalized or raw Tetraminator payment status.</param>
    /// <returns><c>true</c> for known failed, cancelled, expired, rejected, or refunded states.</returns>
    private static bool IsTetraminatorFinalFailure(string status)
    {
        var value = status?.Trim();
        return string.Equals(value, "failed", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(value, "cancelled", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(value, "canceled", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(value, "expired", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(value, "rejected", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(value, "refunded", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Builds the first-stage super-admin control for a pending owned-wallet Tetraminator charge.
    /// </summary>
    /// <param name="paymentId">Positive internal users.db id of the payment row.</param>
    /// <returns>Inline keyboard containing only the provisional-review action.</returns>
    private static InlineKeyboardMarkup BuildProvisionalTetraminatorStartKeyboard(int paymentId)
        => new(new[]
        {
            new[] { InlineKeyboardButton.WithCallbackData("⚠️ تایید موقت شارژ", TetraminatorProvisionalStartCallbackPrefix + paymentId) }
        });

    /// <summary>Builds the first-stage control for a pending owned-wallet UniquePay invoice.</summary>
    /// <param name="paymentId">Positive internal users.db UniquePay payment id.</param>
    /// <returns>An inline keyboard containing only the provisional-review action.</returns>
    /// <remarks>The callback carries no amount, user id, Hash ID, Ref ID, or provider credential.</remarks>
    private static InlineKeyboardMarkup BuildProvisionalUniquePayStartKeyboard(int paymentId)
        => new(new[]
        {
            new[] { InlineKeyboardButton.WithCallbackData("⚠️ تایید موقت شارژ", UniquePayProvisionalStartCallbackPrefix + paymentId) }
        });

    /// <summary>Builds the HTML-safe UniquePay payment report used by super-admin status and approval screens.</summary>
    /// <param name="payment">Local UniquePay row containing provider observations and provisional audit state.</param>
    /// <param name="settlement">Optional result from the immediately preceding official or provisional settlement attempt.</param>
    /// <returns>HTML text containing identifiers, amounts, status, fee contract, and audit flags without secrets.</returns>
    private static string BuildUniquePayPaymentInfo(
        UniquePayPaymentInfo payment,
        NowPaymentsSettlementResult settlement)
    {
        return "⚡ <b>وضعیت پرداخت UniquePay</b>\n\n" +
               $"شناسه داخلی: <code>UP:{payment.Id}</code>\n" +
               $"Hash ID: <code>{Html(payment.HashId)}</code>\n" +
               $"Ref ID: <code>{Html(payment.RefId)}</code>\n" +
               $"کاربر: <code>{payment.TelegramUserId}</code>\n" +
               $"هدف: <code>{Html(payment.PaymentPurpose)}</code>\n" +
               $"سفارش tenant: <code>{payment.TenantBotOrderId}</code>\n" +
               $"مبلغ پایه: <code>{Html(payment.BaseAmountToman.FormatCurrency())}</code>\n" +
               $"مبلغ provider: <code>{Html(payment.ProviderAmountToman?.FormatCurrency())}</code>\n" +
               $"کارمزد درگاه: <code>{Html(payment.ProviderFeeToman?.FormatCurrency())}</code>\n" +
               $"درصد کارمزد: <code>{payment.FeePercent}</code>\n" +
               $"پرداخت‌کننده کارمزد: <code>{Html(payment.FeePayer)}</code>\n" +
               $"واحد: <code>{Html(payment.Currency)}</code>\n" +
               $"وضعیت provider: <code>{Html(payment.PaymentStatus)}</code>\n" +
               $"خطای تطبیق: <code>{Html(payment.ErrorCode ?? "-")}</code>\n" +
               $"وضعیت اعمال: <code>{Html(settlement?.Status.ToString() ?? (payment.IsAddedToBalance ? "AlreadyAdded" : "not-applied"))}</code>\n" +
               $"تایید موقت: <code>{(payment.IsProvisionallyApproved ? "بله" : "خیر")}</code>\n" +
               $"تاییدکننده موقت: <code>{payment.ProvisionalApprovedByTelegramUserId}</code>\n" +
               $"زمان تایید موقت: <code>{Html(payment.ProvisionalApprovedAtUtc?.AddMinutes(210).ConvertToHijriShamsi())}</code>\n" +
               $"تایید رسمی بعدی: <code>{Html(payment.ProviderConfirmedAfterProvisionalAtUtc?.AddMinutes(210).ConvertToHijriShamsi())}</code>\n" +
               $"موجودی قبل: <code>{Html(payment.BalanceBefore?.FormatCurrency())}</code>\n" +
               $"موجودی بعد: <code>{Html(payment.BalanceAfter?.FormatCurrency())}</code>";
    }

    /// <summary>
    /// Builds an HTML-safe Tetraminator payment report for super-admin verification screens.
    /// </summary>
    /// <param name="payment">Local payment containing identifiers, provider status, amount, and audit flags.</param>
    /// <param name="settlement">Optional settlement result produced during this check.</param>
    /// <returns>HTML text containing no API key, callback secret, or raw provider response.</returns>
    private static string BuildTetraminatorPaymentInfo(
        TetraminatorPaymentInfo payment,
        NowPaymentsSettlementResult settlement)
    {
        return "💳 <b>وضعیت پرداخت تترامیناتور</b>\n\n" +
               $"شناسه داخلی: <code>{payment.Id}</code>\n" +
               $"Order ID: <code>{Html(payment.OrderId)}</code>\n" +
               $"Pay ID: <code>{Html(payment.PayId)}</code>\n" +
               $"کاربر: <code>{payment.TelegramUserId}</code>\n" +
               $"هدف: <code>{Html(payment.PaymentPurpose)}</code>\n" +
               $"مبلغ مورد انتظار: <code>{Html(payment.AmountToman.FormatCurrency())}</code>\n" +
               $"وضعیت provider: <code>{Html(payment.PaymentStatus)}</code>\n" +
               $"وضعیت اعمال: <code>{Html(settlement?.Status.ToString() ?? (payment.IsAddedToBalance ? "AlreadyAdded" : "not-applied"))}</code>\n" +
               $"تایید موقت: <code>{(payment.IsProvisionallyApproved ? "بله" : "خیر")}</code>\n" +
               $"خطای تطبیق: <code>{Html(payment.ErrorCode ?? "-")}</code>";
    }

    /// <summary>
    /// Rechecks HooshPay and applies the final super-admin provisional-credit decision for one wallet charge.
    /// </summary>
    /// <param name="botClient">Telegram client used to edit the two-stage approval message and restore the admin menu.</param>
    /// <param name="callbackQuery">Confirmed callback from the configured super-admin.</param>
    /// <param name="payment">Local HooshPay row selected by its internal users.db id.</param>
    /// <param name="mainMenu">Super-admin reply keyboard restored after the decision is recorded.</param>
    /// <param name="cancellationToken">Cancellation token for provider refresh, wallet settlement, ledger, and Telegram work.</param>
    /// <returns>A task that completes after the payment is officially settled, provisionally settled, or safely rejected.</returns>
    /// <remarks>
    /// The provider is refreshed a second time immediately before the financial decision. If it became paid meanwhile,
    /// normal official settlement is used. Otherwise only a non-final wallet-charge row may receive the documented
    /// provisional credit. Tenant orders are never eligible for this exception.
    /// </remarks>
    private async Task ConfirmProvisionalHooshPayAsync(
        ITelegramBotClient botClient,
        CallbackQuery callbackQuery,
        HooshPayPaymentInfo payment,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(payment.InvoiceUid))
                throw new InvalidOperationException("شناسه فاکتور HooshPay برای این پرداخت ثبت نشده است.");

            var invoice = await _hooshPay.GetInvoiceAsync(payment.InvoiceUid, cancellationToken);
            payment.Apply(invoice?.data);
            var verify = await _hooshPay.VerifyInvoiceAsync(payment.InvoiceUid, cancellationToken);
            payment.Apply(verify?.data);
            if (!string.IsNullOrWhiteSpace(verify?.status))
                payment.PaymentStatus = verify.status;
            payment.RawResponseJson = JsonConvert.SerializeObject(new { invoice, verify });
            await _workflow.SaveAsync(cancellationToken);

            if (verify?.paid == true || HooshPayStatuses.IsPaid(payment.PaymentStatus))
            {
                payment.PaymentStatus = HooshPayStatuses.Paid;
                await _workflow.SaveAsync(cancellationToken);
                await _hooshPaySettlementService.RecordProviderConfirmationAfterProvisionalAsync(
                    payment,
                    "admin-provisional-confirm-refresh",
                    cancellationToken);
                var officialSettlement = await _hooshPaySettlementService.ApplyFinishedPaymentAsync(
                    payment,
                    "admin-provisional-confirm-refresh",
                    payment.ChatId == 0 ? null : payment.ChatId,
                    cancellationToken);
                await EditProvisionalMessageAsync(
                    botClient,
                    callbackQuery,
                    "HooshPay در بررسی نهایی پرداخت را تایید کرد؛ شارژ رسمی اعمال شد.\n\n" +
                    BuildHooshPayPaymentInfo(payment, officialSettlement),
                    replyMarkup: null,
                    cancellationToken);
                await AnswerCallbackSafelyAsync(botClient, callbackQuery, "پرداخت درگاه تایید و تسویه شد.", false, cancellationToken);
                return;
            }

            if (!CanProvisionallyApproveHooshPay(payment))
            {
                await EditProvisionalMessageAsync(
                    botClient,
                    callbackQuery,
                    BuildHooshPayPaymentInfo(payment, settlement: null) +
                    "\n\nتایید موقت انجام نشد؛ وضعیت جدید درگاه اجازه این عملیات را نمی‌دهد.",
                    replyMarkup: null,
                    cancellationToken);
                await AnswerCallbackSafelyAsync(botClient, callbackQuery, "وضعیت درگاه اجازه تایید موقت نمی‌دهد.", true, cancellationToken);
                return;
            }

            var provisionalSettlement = await _hooshPaySettlementService.ApplyProvisionalWalletPaymentAsync(
                payment,
                callbackQuery.From.Id,
                payment.ChatId == 0 ? null : payment.ChatId,
                cancellationToken);
            var actor = await GetActivityActorAsync(callbackQuery.From.Id);
            await _activityLog.LogBotActionAsync(
                "hooshpay_provisional_wallet_approved",
                actor,
                true,
                new Dictionary<string, object>
                {
                    ["orderId"] = payment.OrderId ?? string.Empty,
                    ["invoiceUid"] = payment.InvoiceUid ?? string.Empty,
                    ["paymentStatus"] = payment.PaymentStatus ?? string.Empty,
                    ["settlementStatus"] = provisionalSettlement.Status.ToString(),
                    ["amountToman"] = payment.AmountToman,
                    ["approvedByTelegramUserId"] = callbackQuery.From.Id
                },
                cancellationToken);

            await EditProvisionalMessageAsync(
                botClient,
                callbackQuery,
                provisionalSettlement.Status == NowPaymentsSettlementStatus.Applied
                    ? "✅ شارژ موقت کیف پول با موفقیت ثبت شد.\n\n" + BuildHooshPayPaymentInfo(payment, provisionalSettlement)
                    : "شارژ موقت انجام نشد.\n\n" + BuildHooshPayPaymentInfo(payment, provisionalSettlement),
                replyMarkup: null,
                cancellationToken);
            await AnswerCallbackSafelyAsync(
                botClient,
                callbackQuery,
                provisionalSettlement.Status == NowPaymentsSettlementStatus.Applied ? "شارژ موقت ثبت شد." : "شارژ موقت اعمال نشد.",
                provisionalSettlement.Status != NowPaymentsSettlementStatus.Applied,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "HooshPay provisional wallet confirmation failed. paymentId={PaymentId}, orderId={OrderId}, approvedBy={ApprovedBy}",
                payment.Id,
                payment.OrderId,
                callbackQuery.From?.Id);
            await EditProvisionalMessageAsync(
                botClient,
                callbackQuery,
                "تایید موقت انجام نشد. خطا در بررسی نهایی HooshPay:\n<code>" + Html(ex.Message) + "</code>",
                replyMarkup: null,
                cancellationToken);
            await AnswerCallbackSafelyAsync(botClient, callbackQuery, "خطا در بررسی نهایی HooshPay.", true, cancellationToken);
        }
        finally
        {
            if (callbackQuery.Message?.Chat.Id is long chatId && chatId != 0)
            {
                try
                {
                    await botClient.SendMessage(chatId, "منوی اصلی", replyMarkup: mainMenu, cancellationToken: cancellationToken);
                }
                catch (ApiRequestException ex) when (ex.ErrorCode == 403 || ex.ErrorCode == 400)
                {
                    _logger.LogWarning(ex, "Could not restore the super-admin menu after HooshPay provisional decision. chatId={ChatId}", chatId);
                }
            }
        }
    }

    /// <summary>
    /// Determines whether a local HooshPay row is eligible for an admin provisional wallet credit.
    /// </summary>
    /// <param name="payment">Payment row whose latest provider status has already been refreshed.</param>
    /// <returns>
    /// <c>true</c> only for an unpaid, non-terminal wallet charge that has not already mutated the user's balance.
    /// </returns>
    /// <remarks>
    /// Tenant orders and paid provider rows use their own normal settlement paths. Final gateway failures are never
    /// overrideable through this control because the provisional action is for delayed confirmation, not failed payment.
    /// </remarks>
    private static bool CanProvisionallyApproveHooshPay(HooshPayPaymentInfo payment)
    {
        return payment != null &&
               !payment.IsAddedToBalance &&
               !string.Equals(payment.PaymentPurpose, TenantBotPaymentPurposes.TenantOrder, StringComparison.OrdinalIgnoreCase) &&
               !HooshPayStatuses.IsPaid(payment.PaymentStatus) &&
               !HooshPayStatuses.IsFinalFailure(payment.PaymentStatus) &&
               !string.IsNullOrWhiteSpace(payment.InvoiceUid);
    }

    /// <summary>
    /// Builds the first-stage inline keyboard for a pending HooshPay wallet charge that a super-admin may review.
    /// </summary>
    /// <param name="paymentId">Internal positive users.db primary key of the HooshPay payment row.</param>
    /// <returns>Inline keyboard containing the first-stage provisional approval action.</returns>
    /// <remarks>
    /// Only the internal numeric id is embedded in callback data, keeping it below Telegram limits and avoiding raw
    /// provider identifiers in callback payloads.
    /// </remarks>
    private static InlineKeyboardMarkup BuildProvisionalHooshPayStartKeyboard(int paymentId)
    {
        return new InlineKeyboardMarkup(new[]
        {
            new[]
            {
                InlineKeyboardButton.WithCallbackData("⚠️ تایید موقت شارژ", HooshPayProvisionalStartCallbackPrefix + paymentId)
            }
        });
    }

    /// <summary>
    /// Edits a provisional approval message while tolerating an unchanged Telegram message.
    /// </summary>
    /// <param name="botClient">Telegram client used for the edit.</param>
    /// <param name="callbackQuery">Callback that owns the editable message.</param>
    /// <param name="text">HTML-safe replacement text.</param>
    /// <param name="replyMarkup">Replacement inline keyboard, or null to remove approval actions.</param>
    /// <param name="cancellationToken">Cancellation token for Telegram delivery.</param>
    /// <returns>A task that completes after the edit succeeds or is safely skipped when unchanged.</returns>
    private static async Task EditProvisionalMessageAsync(
        ITelegramBotClient botClient,
        CallbackQuery callbackQuery,
        string text,
        InlineKeyboardMarkup replyMarkup,
        CancellationToken cancellationToken)
    {
        if (callbackQuery?.Message == null)
            return;

        try
        {
            await botClient.EditMessageText(
                callbackQuery.Message.Chat.Id,
                callbackQuery.Message.MessageId,
                text,
                parseMode: ParseMode.Html,
                replyMarkup: replyMarkup,
                cancellationToken: cancellationToken);
        }
        catch (ApiRequestException ex) when (ex.Message?.Contains("message is not modified", StringComparison.OrdinalIgnoreCase) == true)
        {
            // Telegram already shows the intended state; no financial retry is needed for this presentation-only edit.
        }
    }

    /// <summary>
    /// Answers an admin provisional-payment callback without allowing a stale Telegram query to interrupt settlement.
    /// </summary>
    /// <param name="botClient">Telegram client used to answer the callback.</param>
    /// <param name="callbackQuery">Callback query to answer. Null values are ignored.</param>
    /// <param name="text">Short user-facing callback toast text.</param>
    /// <param name="showAlert">Whether Telegram should show an alert rather than a transient toast.</param>
    /// <param name="cancellationToken">Cancellation token for Telegram delivery.</param>
    /// <returns>A task that completes after Telegram accepts or rejects the callback answer.</returns>
    private async Task AnswerCallbackSafelyAsync(
        ITelegramBotClient botClient,
        CallbackQuery callbackQuery,
        string text,
        bool showAlert,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(callbackQuery?.Id)) return;
        await TelegramCallbackAnswerPolicy.TryAnswerAsync(
            botClient, callbackQuery.Id, text, showAlert,
            cancellationToken: cancellationToken, logger: _logger,
            botId: BotContextAccessor.CurrentBotId, telegramUserId: callbackQuery.From?.Id,
            timeout: _interactionTimeouts.CallbackAnswer);
    }

    /// <summary>
    /// Checks whether a Telegram user id belongs to the configured super-admin allow-list.
    /// </summary>
    /// <param name="telegramUserId">Numeric Telegram user id supplied by an incoming callback.</param>
    /// <returns><c>true</c> only when the id is configured as a super-admin.</returns>
    private bool IsConfiguredSuperAdmin(long telegramUserId)
    {
        return telegramUserId > 0 && _appConfig.AdminsUserIds?.Contains(telegramUserId) == true;
    }

    /// <summary>
    /// Attempts to treat the admin payment-check input as a tenant storefront <c>OrderId</c>.
    /// </summary>
    /// <param name="botClient">Telegram client used to answer the super-admin.</param>
    /// <param name="message">Super-admin message containing the possible tenant order id.</param>
    /// <param name="currentUser">Bot-scoped admin flow state that should be cleared when the order is handled.</param>
    /// <param name="mainMenu">Admin reply keyboard shown after the check completes.</param>
    /// <param name="input">Raw identifier entered by the super-admin.</param>
    /// <param name="cancellationToken">Cancellation token for users.db, XUI, wallet, ledger, and Telegram work.</param>
    /// <returns>
    /// <c>true</c> when a tenant order was found and the manual confirmation/retry result was sent to the admin;
    /// otherwise <c>false</c> so the caller can continue reporting a normal payment-not-found message.
    /// </returns>
    /// <remarks>
    /// This path is intentionally part of the existing "Verify payment" admin flow. It lets super-admins recover a
    /// tenant order whose card receipt or gateway payment was accepted but XUI fulfillment timed out, without adding
    /// another account or another ledger row when the order is already fulfilled.
    /// </remarks>
    private async Task<bool> TryHandleTenantOrderManualConfirmationAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        string input,
        CancellationToken cancellationToken)
    {
        var resultText = await _tenantBotService.CONFIRMTENANTORDERBYSUPERADMINASYNC(
            input,
            message.From.Id,
            cancellationToken);
        if (resultText == null)
            return false;

        var actorCredUser = await GetActivityActorAsync(message.From.Id);
        await _activityLog.LogBotActionAsync(
            "tenant_order_superadmin_manual_confirmed",
            actorCredUser,
            true,
            new Dictionary<string, object>
            {
                ["orderId"] = input ?? string.Empty
            },
            cancellationToken);

        await FinishWithMessageAsync(
            botClient,
            message.Chat.Id,
            currentUser,
            mainMenu,
            resultText,
            cancellationToken,
            ParseMode.Html);
        return true;
    }

    /// <summary>Lists one target user's expired or depleted accounts and prepares an explicit deletion confirmation.</summary>
    /// <param name="botClient">Client for the active owned or tenant bot; required and never persisted in conversation state.</param>
    /// <param name="message">Incoming Telegram message from the current actor; required unless the route explicitly declines missing text.</param>
    /// <param name="currentUser">Detached administrator conversation snapshot belonging to the current BotId plus Telegram user id.</param>
    /// <param name="mainMenu">Reply markup for the caller's authorized main menu, or null to send without replacement markup.</param>
    /// <param name="cancellationToken">Cancellation of state persistence, panel lookups or mutations, and Telegram delivery for this execution.</param>
    /// <returns>A task completing after the documented state transition and any required Telegram or panel work.</returns>
    /// <remarks>The caller must establish the active bot context and authorize the actor before entry. Conversation writes use BotId plus TelegramUserId, preserving independent state for the same person in other bots. Network work is outside state-store transactions.</remarks>
    private async Task HandleDeleteExpiredTargetUserAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (await CancelIfNeededAsync(botClient, message, currentUser, mainMenu, cancellationToken))
            return;

        if (!long.TryParse(NormalizeDigits(message.Text?.Trim()), out var targetTelegramUserId) || targetTelegramUserId <= 0)
        {
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "تلگرام آیدی معتبر نیست. فقط آیدی عددی کاربر را بفرستید.",
                cancellationToken: cancellationToken);
            return;
        }

        var serverInfo = BuildConfiguredPanelServerInfo();
        var response = await ApiServicev3.GetClientsAsync(serverInfo, _configuration, cancellationToken);
        if (!response.Success)
        {
            await FinishWithMessageAsync(
                botClient,
                message.Chat.Id,
                currentUser,
                mainMenu,
                $"دریافت اطلاعات اکانت‌ها ناموفق بود.\n{response.Msg}",
                cancellationToken);
            return;
        }

        var expiredClients = response.Obj?
            .Where(client => ClientBelongsToUser(client, targetTelegramUserId))
            .Where(IsExpiredOrDepleted)
            .OrderBy(client => client.Email)
            .ToList() ?? new List<XuiV3Client>();

        if (expiredClients.Count == 0)
        {
            await FinishWithMessageAsync(
                botClient,
                message.Chat.Id,
                currentUser,
                mainMenu,
                "هیچ اکانت منقضی یا تمام‌شده‌ای برای این کاربر پیدا نشد.",
                cancellationToken);
            return;
        }

        await _state.SaveUserStatus(new User
        {
            Id = message.From.Id,
            Flow = FlowName,
            LastStep = StepDeleteExpiredConfirm,
            ConfigLink = targetTelegramUserId.ToString(),
            SubLink = JsonConvert.SerializeObject(expiredClients.Select(client => client.Email).ToList())
        });

        await botClient.SendMessage(
            chatId: message.Chat.Id,
            text: BuildDeleteExpiredConfirmationText(expiredClients, true, targetTelegramUserId),
            parseMode: ParseMode.Html,
            replyMarkup: BuildYesNoKeyboard("Yes Delete Expired!", "No Don't Delete!"),
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Applies the super-admin confirmation for deleting one user's revalidated expired XUI v3 accounts.
    /// </summary>
    /// <param name="botClient">Telegram client for the owned bot hosting the super-admin panel.</param>
    /// <param name="message">Confirmation message sent by the authenticated super-admin.</param>
    /// <param name="currentUser">Bot-scoped admin state containing target user id and candidate account emails.</param>
    /// <param name="mainMenu">Super-admin keyboard restored after cancellation, rejection, or completion.</param>
    /// <param name="cancellationToken">Token that cancels panel, database, audit, and Telegram operations.</param>
    /// <returns>A task that completes after the deletion result and central audit are delivered.</returns>
    /// <remarks>
    /// Target ownership and expiry are checked again against the live panel list before deletion. Success, partial
    /// success, and terminal list failure logs include accumulated panel API time and end-to-end operation time. This
    /// action has no wallet, order, payment, or ledger side effect.
    /// </remarks>
    private async Task HandleDeleteExpiredConfirmAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (message.Text == "No Don't Delete!" || IsCancel(message.Text))
        {
            await CancelAsync(botClient, message.Chat.Id, currentUser, cancellationToken, mainMenu);
            return;
        }

        if (message.Text != "Yes Delete Expired!")
        {
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "برای حذف اکانت‌های منقضی، گزینه تایید را بزنید.",
                replyMarkup: BuildYesNoKeyboard("Yes Delete Expired!", "No Don't Delete!"),
                cancellationToken: cancellationToken);
            return;
        }

        if (!long.TryParse(currentUser.ConfigLink, out var targetTelegramUserId))
        {
            await FinishWithMessageAsync(
                botClient,
                message.Chat.Id,
                currentUser,
                mainMenu,
                "تلگرام آیدی کاربر برای حذف معتبر نیست.",
                cancellationToken);
            return;
        }

        await botClient.SendMessage(
            chatId: message.Chat.Id,
            text: "در حال حذف اکانت‌های منقضی کاربر از پنل نسخه ۳...",
            replyMarkup: new ReplyKeyboardRemove(),
            cancellationToken: cancellationToken);

        using var operationTiming = XuiOperationTiming.Start();
        var serverInfo = BuildConfiguredPanelServerInfo();
        var clientsResponse = await ApiServicev3.GetClientsAsync(serverInfo, _configuration, cancellationToken);
        if (!clientsResponse.Success)
        {
            _logger.LogTelegramHtml(BuildAdminOperationFailureLogMessage(
                "حذف انبوه اکانت‌های منقضی نسخه ۳ توسط ادمین",
                message.From.Id,
                "دریافت لیست از پنل ناموفق بود",
                operationTiming.Snapshot()));
            await FinishWithMessageAsync(
                botClient,
                message.Chat.Id,
                currentUser,
                mainMenu,
                $"دریافت اطلاعات اکانت‌ها ناموفق بود.\n{clientsResponse.Msg}",
                cancellationToken);
            return;
        }

        var requestedEmails = DeserializeEmailList(currentUser.SubLink);
        var eligibleClients = clientsResponse.Obj?
            .Where(client => requestedEmails.Contains(client.Email, StringComparer.OrdinalIgnoreCase))
            .Where(client => ClientBelongsToUser(client, targetTelegramUserId))
            .Where(IsExpiredOrDepleted)
            .OrderBy(client => client.Email)
            .ToList() ?? new List<XuiV3Client>();

        if (eligibleClients.Count == 0)
        {
            await FinishWithMessageAsync(
                botClient,
                message.Chat.Id,
                currentUser,
                mainMenu,
                "اکانت منقضی قابل حذفی برای این کاربر پیدا نشد.",
                cancellationToken);
            return;
        }

        var eligibleEmails = eligibleClients.Select(client => client.Email).ToList();
        var bulkDeleteResponse = await ApiServicev3.BulkDeleteClientsAsync(serverInfo, _configuration, eligibleEmails, cancellationToken);
        var deleted = bulkDeleteResponse.Success ? eligibleEmails : new List<string>();
        var failed = bulkDeleteResponse.Success ? new List<string>() : eligibleEmails;

        var actorCredUser = await GetActivityActorAsync(message.From.Id);
        if (deleted.Count > 0)
        {
            await _activityLog.LogBotActionAsync(
                "xui_v3_admin_expired_accounts_deleted",
                actorCredUser,
                true,
                new Dictionary<string, object>
                {
                    ["targetTelegramUserId"] = targetTelegramUserId,
                    ["deletedCount"] = deleted.Count,
                    ["failedCount"] = failed.Count,
                    ["deletedAccounts"] = string.Join(",", deleted),
                    ["panelApiElapsedMs"] = (long)operationTiming.PanelApiElapsed.TotalMilliseconds,
                    ["totalElapsedMs"] = (long)operationTiming.TotalElapsed.TotalMilliseconds
                },
                cancellationToken);

            foreach (var deletedClient in eligibleClients)
            {
                var ownership = await ResolveGozargahOwnershipAsync(
                    deletedClient,
                    TryReadMetadata(deletedClient.Comment),
                    cancellationToken);
                if (ownership == null)
                    continue;

                try
                {
                    await _gozargahSiteSyncService.QueueDeleteAsync(
                        ownership.SiteOwnerTelegramUserId,
                        ownership.BuyerTelegramUserId,
                        deletedClient,
                        $"admin-delete-expired-{deletedClient.Email}-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}",
                        ownership.TenantBotId,
                        cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Admin Gozargah delete enqueue failed after panel deletion. email={Email}",
                        deletedClient.Email);
                }
            }
        }

        _logger.LogTelegramHtml(
            BuildAdminDeleteExpiredLogMessage(
                actorCredUser,
                targetTelegramUserId,
                deleted,
                failed,
                operationTiming.Snapshot()));

        await FinishWithMessageAsync(
            botClient,
            message.Chat.Id,
            currentUser,
            mainMenu,
            BuildDeleteExpiredResultText(deleted, failed, true, targetTelegramUserId),
            cancellationToken,
            ParseMode.Html);
    }

    private async Task HandleBlockUsersAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        bool shouldBlock,
        CancellationToken cancellationToken)
    {
        if (await CancelIfNeededAsync(botClient, message, currentUser, mainMenu, cancellationToken))
            return;

        var userIds = ParseTelegramUserIds(message.Text);
        if (userIds.Count == 0)
        {
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "هیچ آیدی عددی معتبری پیدا نشد. دوباره آیدی عددی تلگرام را بفرستید.",
                cancellationToken: cancellationToken);
            return;
        }

        var changedCount = await _credentialsDbContext.SetBlockedStatus(userIds, shouldBlock, message.From.Id);
        var actorCredUser = await GetActivityActorAsync(message.From.Id);
        await _activityLog.LogBotActionAsync(
            shouldBlock ? "admin_users_blocked" : "admin_users_unblocked",
            actorCredUser,
            true,
            new Dictionary<string, object>
            {
                ["targetTelegramUserIds"] = userIds,
                ["changedCount"] = changedCount
            },
            cancellationToken);

        var idsText = string.Join("\n", userIds.Select(id => $"<code>{id}</code>"));
        await FinishWithMessageAsync(
            botClient,
            message.Chat.Id,
            currentUser,
            mainMenu,
            shouldBlock
                ? $"کاربرهای زیر مسدود شدند:\n{idsText}"
                : $"مسدودی کاربرهای زیر برداشته شد:\n{idsText}",
            cancellationToken,
            ParseMode.Html);
    }

    /// <summary>Validates the target Telegram user before requesting an administrator private-message draft.</summary>
    /// <param name="botClient">Client for the active owned or tenant bot; required and never persisted in conversation state.</param>
    /// <param name="message">Incoming Telegram message from the current actor; required unless the route explicitly declines missing text.</param>
    /// <param name="currentUser">Detached administrator conversation snapshot belonging to the current BotId plus Telegram user id.</param>
    /// <param name="mainMenu">Reply markup for the caller's authorized main menu, or null to send without replacement markup.</param>
    /// <param name="cancellationToken">Cancellation of state persistence, panel lookups or mutations, and Telegram delivery for this execution.</param>
    /// <returns>A task completing after the documented state transition and any required Telegram or panel work.</returns>
    /// <remarks>The caller must establish the active bot context and authorize the actor before entry. Conversation writes use BotId plus TelegramUserId, preserving independent state for the same person in other bots. Network work is outside state-store transactions.</remarks>
    private async Task HandlePrivateMessageTargetAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (await CancelIfNeededAsync(botClient, message, currentUser, mainMenu, cancellationToken))
            return;

        if (!long.TryParse(NormalizeDigits(message.Text?.Trim()), out var targetTelegramUserId) ||
            targetTelegramUserId <= 0)
        {
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "آیدی عددی معتبر نیست. فقط آیدی عددی تلگرام کاربر را بفرستید.",
                cancellationToken: cancellationToken);
            return;
        }

        var targetUser = await _credentialsDbContext.GetUserStatusWithId(targetTelegramUserId);
        await _state.SaveUserStatus(new User
        {
            Id = message.From.Id,
            Flow = FlowName,
            LastStep = StepSendPrivateMessage,
            ConfigLink = targetTelegramUserId.ToString()
        });

        await botClient.SendMessage(
            chatId: message.Chat.Id,
            text: BuildPrivateMessageTargetText(targetTelegramUserId, targetUser),
            parseMode: ParseMode.Html,
            cancellationToken: cancellationToken);
    }

    /// <summary>Validates a nonempty private-message draft of at most 3900 characters and displays a confirmation preview.</summary>
    /// <param name="botClient">Client for the active owned or tenant bot; required and never persisted in conversation state.</param>
    /// <param name="message">Incoming Telegram message from the current actor; required unless the route explicitly declines missing text.</param>
    /// <param name="currentUser">Detached administrator conversation snapshot belonging to the current BotId plus Telegram user id.</param>
    /// <param name="mainMenu">Reply markup for the caller's authorized main menu, or null to send without replacement markup.</param>
    /// <param name="cancellationToken">Cancellation of state persistence, panel lookups or mutations, and Telegram delivery for this execution.</param>
    /// <returns>A task completing after the documented state transition and any required Telegram or panel work.</returns>
    /// <remarks>The caller must establish the active bot context and authorize the actor before entry. Conversation writes use BotId plus TelegramUserId, preserving independent state for the same person in other bots. Network work is outside state-store transactions.</remarks>
    private async Task HandlePrivateMessageTextAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (await CancelIfNeededAsync(botClient, message, currentUser, mainMenu, cancellationToken))
            return;

        var privateMessage = message.Text?.Trim();
        if (string.IsNullOrWhiteSpace(privateMessage))
        {
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "متن پیام خالی است. متن پیام خصوصی را بفرستید.",
                cancellationToken: cancellationToken);
            return;
        }

        if (privateMessage.Length > 3900)
        {
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "متن پیام خیلی طولانی است. لطفاً پیام را کوتاه‌تر از ۳۹۰۰ کاراکتر بفرستید.",
                cancellationToken: cancellationToken);
            return;
        }

        await _state.SaveUserStatus(new User
        {
            Id = message.From.Id,
            Flow = FlowName,
            LastStep = StepSendPrivateConfirm,
            SubLink = privateMessage
        });

        var targetUserId = long.TryParse(currentUser.ConfigLink, out var parsedTargetUserId)
            ? parsedTargetUserId
            : 0;
        var targetUser = targetUserId > 0
            ? await _credentialsDbContext.GetUserStatusWithId(targetUserId)
            : null;

        await botClient.SendMessage(
            chatId: message.Chat.Id,
            text: BuildPrivateMessagePreviewText(targetUserId, targetUser, privateMessage),
            parseMode: ParseMode.Html,
            replyMarkup: BuildYesNoKeyboard("Yes Send Private!", "No Don't Send!"),
            cancellationToken: cancellationToken);
    }

    private async Task HandlePrivateMessageConfirmAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (message.Text == "No Don't Send!" || IsCancel(message.Text))
        {
            await CancelAsync(botClient, message.Chat.Id, currentUser, cancellationToken, mainMenu);
            return;
        }

        if (message.Text != "Yes Send Private!")
        {
            await botClient.SendMessage(
                chatId: message.Chat.Id,
                text: "برای ارسال پیام خصوصی گزینه تایید را بزنید.",
                replyMarkup: BuildYesNoKeyboard("Yes Send Private!", "No Don't Send!"),
                cancellationToken: cancellationToken);
            return;
        }

        if (!long.TryParse(currentUser.ConfigLink, out var targetTelegramUserId) ||
            targetTelegramUserId <= 0 ||
            string.IsNullOrWhiteSpace(currentUser.SubLink))
        {
            await FinishWithMessageAsync(
                botClient,
                message.Chat.Id,
                currentUser,
                mainMenu,
                "اطلاعات ارسال پیام کامل نیست. لطفاً از ابتدا شروع کنید.",
                cancellationToken);
            return;
        }

        var targetUser = await _credentialsDbContext.GetUserStatusWithId(targetTelegramUserId);
        var targetChatId = targetUser?.ChatID > 0 ? targetUser.ChatID : targetTelegramUserId;
        var actorCredUser = await GetActivityActorAsync(message.From.Id);

        try
        {
            var sentMessage = await botClient.SendMessage(
                chatId: targetChatId,
                text: currentUser.SubLink,
                cancellationToken: cancellationToken);

            await _activityLog.LogBotActionAsync(
                "admin_private_message_sent",
                actorCredUser,
                true,
                new Dictionary<string, object>
                {
                    ["targetTelegramUserId"] = targetTelegramUserId,
                    ["targetChatId"] = targetChatId,
                    ["sentMessageId"] = sentMessage.MessageId,
                    ["messagePreview"] = ShortenForLog(currentUser.SubLink, 180)
                },
                cancellationToken);

            await FinishWithMessageAsync(
                botClient,
                message.Chat.Id,
                currentUser,
                mainMenu,
                $"پیام خصوصی با موفقیت ارسال شد.\n\nکاربر: <code>{targetTelegramUserId}</code>\nMessage ID: <code>{sentMessage.MessageId}</code>",
                cancellationToken,
                ParseMode.Html);
        }
        catch (ApiRequestException ex)
        {
            var blockedText = IsPrivateMessageBlockedError(ex)
                ? "\nاحتمالاً کاربر ربات را بلاک کرده یا چت با ربات را شروع نکرده است."
                : string.Empty;

            await _activityLog.LogWarningAsync(
                "admin_private_message_failed",
                actorCredUser,
                true,
                new Dictionary<string, object>
                {
                    ["targetTelegramUserId"] = targetTelegramUserId,
                    ["targetChatId"] = targetChatId,
                    ["telegramErrorCode"] = ex.ErrorCode,
                    ["telegramErrorMessage"] = ex.Message,
                    ["messagePreview"] = ShortenForLog(currentUser.SubLink, 180)
                },
                cancellationToken);

            await FinishWithMessageAsync(
                botClient,
                message.Chat.Id,
                currentUser,
                mainMenu,
                $"ارسال پیام خصوصی ناموفق بود.\n\nکاربر: <code>{targetTelegramUserId}</code>\nخطای تلگرام: <code>{ex.ErrorCode}</code>\n<code>{Html(ex.Message)}</code>{blockedText}",
                cancellationToken,
                ParseMode.Html);
        }
        catch (Exception ex)
        {
            await _activityLog.LogErrorAsync(
                "admin_private_message_failed",
                ex,
                actorCredUser,
                true,
                new Dictionary<string, object>
                {
                    ["targetTelegramUserId"] = targetTelegramUserId,
                    ["targetChatId"] = targetChatId,
                    ["messagePreview"] = ShortenForLog(currentUser.SubLink, 180)
                },
                cancellationToken);

            await FinishWithMessageAsync(
                botClient,
                message.Chat.Id,
                currentUser,
                mainMenu,
                $"ارسال پیام خصوصی ناموفق بود.\n\nکاربر: <code>{targetTelegramUserId}</code>\nخطا: <code>{Html(ex.Message)}</code>",
                cancellationToken,
                ParseMode.Html);
        }
    }

    private static string BuildPrivateMessageTargetText(long targetTelegramUserId, CredUser targetUser)
    {
        var builder = new StringBuilder();
        builder.AppendLine("کاربر مقصد انتخاب شد.");
        builder.AppendLine();
        builder.AppendLine($"آیدی عددی: <code>{targetTelegramUserId}</code>");

        if (targetUser != null)
        {
            if (!string.IsNullOrWhiteSpace(targetUser.Username))
                builder.AppendLine($"یوزرنیم: <code>@{Html(targetUser.Username.Trim().TrimStart('@'))}</code>");

            var fullName = string.Join(" ", new[] { targetUser.FirstName, targetUser.LastName }
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Select(item => item.Trim()));

            if (!string.IsNullOrWhiteSpace(fullName))
                builder.AppendLine($"نام: <code>{Html(fullName)}</code>");

            builder.AppendLine($"نقش: <code>{(targetUser.IsColleague ? "همکار" : "کاربر عادی")}</code>");
            builder.AppendLine($"وضعیت مسدودی: <code>{(targetUser.IsBlocked ? "مسدود" : "آزاد")}</code>");
        }
        else
        {
            builder.AppendLine("این کاربر در دیتابیس credentials پیدا نشد. اگر قبلاً ربات را start نکرده باشد، ارسال پیام از سمت تلگرام رد می‌شود.");
        }

        builder.AppendLine();
        builder.AppendLine("حالا متن پیام خصوصی را بفرستید:");
        return builder.ToString();
    }

    private static string BuildPrivateMessagePreviewText(long targetTelegramUserId, CredUser targetUser, string privateMessage)
    {
        var builder = new StringBuilder();
        builder.AppendLine("پیش‌نمایش پیام خصوصی");
        builder.AppendLine();
        builder.AppendLine($"مقصد: <code>{targetTelegramUserId}</code>");

        if (!string.IsNullOrWhiteSpace(targetUser?.Username))
            builder.AppendLine($"یوزرنیم: <code>@{Html(targetUser.Username.Trim().TrimStart('@'))}</code>");

        builder.AppendLine();
        builder.AppendLine("متن پیام:");
        builder.AppendLine($"<pre>{Html(privateMessage)}</pre>");
        builder.AppendLine();
        builder.AppendLine("برای ارسال، تایید نهایی را بزنید.");
        return builder.ToString();
    }

    private static bool IsPrivateMessageBlockedError(ApiRequestException ex)
    {
        if (ex == null)
            return false;

        var message = ex.Message ?? string.Empty;
        return ex.ErrorCode == 403 ||
               message.Contains("bot was blocked", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("user is deactivated", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("chat not found", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("forbidden", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCancel(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var normalized = text.Trim();
        return normalized.Equals("📑 Menu", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("Menu", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("منوی اصلی", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("انصراف", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("Cancel", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSkipCommentText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var value = text.Trim();
        return value.Equals(SkipCommentText, StringComparison.OrdinalIgnoreCase) ||
               value.Equals("رد کردن", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("بدون کامنت", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<bool> CancelIfNeededAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (!IsCancel(message.Text))
            return false;

        await CancelAsync(botClient, message.Chat.Id, currentUser, cancellationToken, mainMenu);
        return true;
    }

    /// <summary>Clears the current bot/user administrative conversation and returns its main menu.</summary>
    /// <param name="botClient">Client for the active owned or tenant bot; required and never persisted in conversation state.</param>
    /// <param name="chatId">Telegram destination chat id in the active bot, not an internal user or tenant database id.</param>
    /// <param name="currentUser">Detached administrator conversation snapshot belonging to the current BotId plus Telegram user id.</param>
    /// <param name="cancellationToken">Cancellation of state persistence, panel lookups or mutations, and Telegram delivery for this execution.</param>
    /// <param name="mainMenu">Reply markup for the caller's authorized main menu, or null to send without replacement markup.</param>
    /// <returns>A task completing after the documented state transition and any required Telegram or panel work.</returns>
    /// <remarks>The caller must establish the active bot context and authorize the actor before entry. Conversation writes use BotId plus TelegramUserId, preserving independent state for the same person in other bots. Network work is outside state-store transactions.</remarks>
    private async Task CancelAsync(
        ITelegramBotClient botClient,
        ChatId chatId,
        User currentUser,
        CancellationToken cancellationToken,
        ReplyMarkup mainMenu = null)
    {
        await _state.ClearUserStatus(currentUser);
        await botClient.SendMessage(
            chatId: chatId,
            text: "عملیات لغو شد.",
            replyMarkup: mainMenu ?? new ReplyKeyboardRemove(),
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Runs the super-admin initiated historical sync from XUI v3 panel clients into the Gozargah website API.
    /// </summary>
    /// <param name="botClient">Telegram client of the current admin bot that receives progress and summary messages.</param>
    /// <param name="message">Super-admin Telegram message that requested the historical sync command.</param>
    /// <param name="currentUser">Bot-scoped admin state row that is cleared after the command completes.</param>
    /// <param name="mainMenu">Admin menu keyboard returned after the one-shot command completes.</param>
    /// <param name="cancellationToken">Cancellation token for Telegram, database, panel, and website API calls.</param>
    /// <returns>A task that completes after all eligible panel clients have been queued and attempted once.</returns>
    /// <remarks>
    /// The command is intentionally manual and is not run at startup. Each eligible client is sent through the
    /// same outbox path used by realtime sync, so repeated historical runs are idempotent from the bot side and
    /// transient website API failures remain retryable in <c>GozargahSiteSyncEvents</c>.
    /// Semantic no-ops do not create events or HTTP requests. One completion diagnostic covers the entire run.
    /// </remarks>
    private async Task HandleGozargahHistoricalSyncAsync(
        ITelegramBotClient botClient,
        Message message,
        User currentUser,
        ReplyMarkup mainMenu,
        CancellationToken cancellationToken)
    {
        if (!_appConfig.GozargahSiteSyncEnabled)
        {
            await FinishWithMessageAsync(botClient, message.Chat.Id, currentUser, mainMenu, "Gozargah site sync is disabled in configuration.", cancellationToken);
            return;
        }

        await botClient.SendMessage(
            chatId: message.Chat.Id,
            text: "Starting Gozargah historical sync. This may take a while...",
            replyMarkup: new ReplyKeyboardRemove(),
            cancellationToken: cancellationToken);

        var serverInfo = BuildConfiguredPanelServerInfo();
        var clientsResponse = await ApiServicev3.GetClientsAsync(serverInfo, _configuration, cancellationToken);
        if (!clientsResponse.Success)
        {
            await FinishWithMessageAsync(botClient, message.Chat.Id, currentUser, mainMenu, $"XUI client read failed.\n{clientsResponse.Msg}", cancellationToken);
            return;
        }

        var checkedCount = 0;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var unchangedCount = 0;
        var queuedCount = 0;
        var succeededCount = 0;
        var skippedCount = 0;
        var failedCount = 0;

        foreach (var client in clientsResponse.Obj ?? new List<XuiV3Client>())
        {
            checkedCount++;

            if (ResolveServiceForClient(client) == null)
            {
                skippedCount++;
                continue;
            }

            var metadata = TryReadMetadata(client.Comment);
            var ownership = await ResolveGozargahOwnershipAsync(client, metadata, cancellationToken);
            if (ownership == null)
            {
                skippedCount++;
                continue;
            }

            GozargahSiteSyncEvent syncEvent = null;
            await QueueGozargahSyncBestEffortAsync(
                "historical-sync",
                async () => syncEvent = await _gozargahSiteSyncService.QueueUpdateAsync(
                    ownership.SiteOwnerTelegramUserId,
                    ownership.BuyerTelegramUserId,
                    client,
                    serverInfo,
                    null,
                    ownership.TenantBotId,
                    cancellationToken: cancellationToken));

            if (syncEvent == null)
            {
                skippedCount++;
                continue;
            }

            queuedCount++;
            if (syncEvent.WasUnchanged)
            {
                queuedCount--;
                unchangedCount++;
                continue;
            }
            if (string.Equals(syncEvent.Status, GozargahSiteSyncStatuses.Succeeded, StringComparison.OrdinalIgnoreCase))
                succeededCount++;
            else if (string.Equals(syncEvent.Status, GozargahSiteSyncStatuses.Skipped, StringComparison.OrdinalIgnoreCase))
                skippedCount++;
            else
                failedCount++;
        }

        var summary =
            "<b>Gozargah historical sync finished</b>\n\n" +
            $"Unchanged: <code>{unchangedCount}</code>\n" +
            $"Checked: <code>{checkedCount}</code>\n" +
            $"Queued: <code>{queuedCount}</code>\n" +
            $"Succeeded now: <code>{succeededCount}</code>\n" +
            $"Skipped: <code>{skippedCount}</code>\n" +
            $"Pending/failed for retry: <code>{failedCount}</code>";

        _logger.LogInformation("Gozargah bulk sync completed. scanned={Scanned} changed={Changed} skippedUnchanged={SkippedUnchanged} succeeded={Succeeded} failed={Failed} skipped={Skipped} elapsedMs={ElapsedMs}",
            checkedCount, queuedCount, unchangedCount, succeededCount, failedCount, skippedCount, elapsed.ElapsedMilliseconds);
        await FinishWithMessageAsync(botClient, message.Chat.Id, currentUser, mainMenu, summary, cancellationToken, ParseMode.Html);
    }

    private ReplyKeyboardMarkup BuildServiceReplyKeyboard()
    {
        var rows = _purchaseService.GetEnabledServices()
            .Select(service => new[]
            {
                new KeyboardButton($"{service.DisplayName} [{service.Key}]")
            })
            .Append(new[] { new KeyboardButton("📑 Menu") });

        return new ReplyKeyboardMarkup(rows) { ResizeKeyboard = true };
    }

    private XuiV3ServiceDefinition TryGetServiceFromText(string text)
    {
        var key = ExtractBracketValue(text);
        return _purchaseService.GetEnabledServices().FirstOrDefault(service =>
            string.Equals(service.Key, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(service.Key, text?.Trim(), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(service.DisplayName, text?.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private XuiV3ServiceDefinition FindService(string serviceKey)
    {
        var service = TryFindService(serviceKey);
        if (service == null)
            throw new InvalidOperationException($"XUI v3 service '{serviceKey}' was not found.");

        return service;
    }

    private XuiV3ServiceDefinition TryFindService(string serviceKey)
    {
        if (string.IsNullOrWhiteSpace(serviceKey))
            return null;

        return _purchaseService.GetEnabledServices().FirstOrDefault(service =>
            string.Equals(service.Key, serviceKey, StringComparison.OrdinalIgnoreCase));
    }

    private XuiV3ServiceDefinition ResolveServiceForClient(XuiV3Client client)
    {
        var metadata = TryReadMetadata(client?.Comment);
        var services = _purchaseService.GetEnabledServices();
        var clientInboundIds = GetClientInboundIds(client, metadata);

        if (clientInboundIds.Count == 0)
            return TryFindService(metadata?.ServiceKey);

        var nationalService = services.FirstOrDefault(service =>
            IsNationalService(service) && HasAnyInbound(clientInboundIds, service));
        if (nationalService != null)
        {
            Console.WriteLine($"[XUIv3] admin resolve service by inbound priority email={client.Email}, service={nationalService.Key}, inboundIds=[{string.Join(",", clientInboundIds)}]");
            return nationalService;
        }

        var unlimitedService = services.FirstOrDefault(service =>
            service.IsUnlimited && HasAnyInbound(clientInboundIds, service));
        if (unlimitedService != null)
        {
            Console.WriteLine($"[XUIv3] admin resolve service by inbound priority email={client.Email}, service={unlimitedService.Key}, inboundIds=[{string.Join(",", clientInboundIds)}]");
            return unlimitedService;
        }

        var normalService = services.FirstOrDefault(service =>
            IsNormalService(service) &&
            IsOnlyInServiceInbounds(clientInboundIds, service) &&
            HasAnyInbound(clientInboundIds, service));
        if (normalService != null)
        {
            Console.WriteLine($"[XUIv3] admin resolve service by inbound priority email={client.Email}, service={normalService.Key}, inboundIds=[{string.Join(",", clientInboundIds)}]");
            return normalService;
        }

        var meteredService = services.FirstOrDefault(service =>
            !service.IsUnlimited &&
            !IsNationalService(service) &&
            !IsNormalService(service) &&
            IsOnlyInServiceInbounds(clientInboundIds, service) &&
            HasAnyInbound(clientInboundIds, service));
        if (meteredService != null)
        {
            Console.WriteLine($"[XUIv3] admin resolve service by inbound fallback email={client.Email}, service={meteredService.Key}, inboundIds=[{string.Join(",", clientInboundIds)}]");
            return meteredService;
        }

        return TryFindService(metadata?.ServiceKey);
    }

    private static List<int> GetClientInboundIds(XuiV3Client client, XuiV3ClientMetadata metadata)
    {
        var inboundIds = new HashSet<int>();

        if (client?.InboundIds != null)
        {
            foreach (var id in client.InboundIds.Where(id => id > 0))
                inboundIds.Add(id);
        }

        if (metadata?.InboundIds != null)
        {
            foreach (var id in metadata.InboundIds.Where(id => id > 0))
                inboundIds.Add(id);
        }

        return inboundIds.OrderBy(id => id).ToList();
    }

    private static bool HasAnyInbound(IReadOnlyCollection<int> clientInboundIds, XuiV3ServiceDefinition service)
    {
        return service?.InboundIds != null &&
               service.InboundIds.Any(id => clientInboundIds.Contains(id));
    }

    private static bool IsOnlyInServiceInbounds(IReadOnlyCollection<int> clientInboundIds, XuiV3ServiceDefinition service)
    {
        if (clientInboundIds == null || clientInboundIds.Count == 0)
            return false;

        var serviceInboundIds = service?.InboundIds?
            .Where(id => id > 0)
            .ToHashSet() ?? new HashSet<int>();

        return serviceInboundIds.Count > 0 &&
               clientInboundIds.All(serviceInboundIds.Contains);
    }

    private static bool IsNationalService(XuiV3ServiceDefinition service)
    {
        return string.Equals(service?.Key, "national", StringComparison.OrdinalIgnoreCase) ||
               (service?.InboundProfileKeys?.Any(key => string.Equals(key, "national", StringComparison.OrdinalIgnoreCase)) ?? false);
    }

    private static bool IsNormalService(XuiV3ServiceDefinition service)
    {
        return string.Equals(service?.Key, "normal", StringComparison.OrdinalIgnoreCase) ||
               (service?.InboundProfileKeys?.Any(key => string.Equals(key, "normal", StringComparison.OrdinalIgnoreCase)) ?? false);
    }

    private static ReplyKeyboardMarkup BuildTrafficReplyKeyboard(XuiV3ServiceDefinition service)
    {
        var rows = service.TrafficOptionsGb
            .OrderBy(gb => gb)
            .Select(gb => new KeyboardButton($"{gb} GB"))
            .Chunk(3)
            .Select(chunk => chunk.ToArray())
            .Append(new[] { new KeyboardButton("📑 Menu") });

        return new ReplyKeyboardMarkup(rows) { ResizeKeyboard = true };
    }

    /// <summary>
    /// Builds the super-admin account-creation keyboard for enabled metered durations.
    /// </summary>
    /// <param name="service">
    /// Enabled global metered service selected by the super-admin. Its options come from the current XUI v3 catalog.
    /// </param>
    /// <returns>
    /// A reply keyboard containing enabled duration labels in ascending day order plus cancellation. The result can
    /// contain only cancellation when the service has no enabled durations.
    /// </returns>
    /// <remarks>
    /// This keyboard does not authorize account creation. The typed-value parser and central purchase resolver
    /// revalidate the option before XUI is called, which prevents old Telegram buttons from reviving disabled plans.
    /// </remarks>
    private static ReplyKeyboardMarkup BuildDurationReplyKeyboard(XuiV3ServiceDefinition service)
    {
        var rows = XuiV3PurchaseService.GetEnabledDurationOptions(service)
            .OrderBy(duration => duration.Days)
            .Select(duration => new KeyboardButton($"{duration.DisplayName} [{duration.Key}]"))
            .Chunk(2)
            .Select(chunk => chunk.ToArray())
            .Append(new[] { new KeyboardButton("📑 Menu") });

        return new ReplyKeyboardMarkup(rows) { ResizeKeyboard = true };
    }

    private static ReplyKeyboardMarkup BuildUnlimitedPlanReplyKeyboard(XuiV3ServiceDefinition service, bool isColleague)
    {
        var rows = service.UnlimitedPlans
            .Where(plan => plan.IsEnabled)
            .Select(plan => new KeyboardButton($"{plan.DisplayName} [{plan.Key}] - {plan.Price.GetForRole(isColleague).FormatCurrency()}"))
            .Chunk(1)
            .Select(chunk => chunk.ToArray())
            .Append(new[] { new KeyboardButton("📑 Menu") });

        return new ReplyKeyboardMarkup(rows) { ResizeKeyboard = true };
    }

    private static ReplyKeyboardMarkup BuildGenericDurationReplyKeyboard()
    {
        var rows = new[]
        {
            new[] { new KeyboardButton("نامحدود / لایف‌تایم [0]") },
            new[] { new KeyboardButton("30 روز [30]"), new KeyboardButton("60 روز [60]") },
            new[] { new KeyboardButton("90 روز [90]"), new KeyboardButton("180 روز [180]") },
            new[] { new KeyboardButton("📑 Menu") }
        };

        return new ReplyKeyboardMarkup(rows) { ResizeKeyboard = true };
    }

    private static ReplyKeyboardMarkup BuildYesNoKeyboard(string yesText, string noText)
    {
        return new ReplyKeyboardMarkup(new[]
        {
            new[] { new KeyboardButton(yesText), new KeyboardButton(noText) },
            new[] { new KeyboardButton("📑 Menu") }
        })
        {
            ResizeKeyboard = true
        };
    }

    private static ReplyKeyboardMarkup BuildAccountCountReplyKeyboard()
    {
        return new ReplyKeyboardMarkup(new[]
        {
            new[] { new KeyboardButton("1"), new KeyboardButton("2"), new KeyboardButton("3") },
            new[] { new KeyboardButton("5"), new KeyboardButton("10") },
            new[] { new KeyboardButton("انصراف") }
        })
        {
            ResizeKeyboard = true,
            OneTimeKeyboard = true
        };
    }

    private static ReplyKeyboardMarkup BuildOptionalCommentReplyKeyboard()
    {
        return new ReplyKeyboardMarkup(new[]
        {
            new[] { new KeyboardButton(SkipCommentText) },
            new[] { new KeyboardButton("انصراف") }
        })
        {
            ResizeKeyboard = true,
            OneTimeKeyboard = true
        };
    }

    private static bool TryGetIntFromText(string text, out int value)
    {
        value = 0;
        var normalized = NormalizeDigits(text);
        var digits = new string((normalized ?? string.Empty).Where(char.IsDigit).ToArray());
        return !string.IsNullOrWhiteSpace(digits) && int.TryParse(digits, out value);
    }

    private static List<long> ParseTelegramUserIds(string text)
    {
        var normalized = NormalizeDigits(text ?? string.Empty);
        return System.Text.RegularExpressions.Regex
            .Matches(normalized, @"\d+")
            .Select(match => long.TryParse(match.Value, out var id) ? id : 0)
            .Where(id => id > 0)
            .Distinct()
            .ToList();
    }

    private static bool TryGetTrafficGbFromText(string text, out int value)
    {
        value = 0;
        var normalized = NormalizeDigits(text)?.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
            return false;

        var match = System.Text.RegularExpressions.Regex.Match(
            normalized,
            @"^\s*(?<value>\d+)\s*(?<unit>.*)?$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        if (!match.Success || !int.TryParse(match.Groups["value"].Value, out value))
            return false;

        var unit = (match.Groups["unit"].Value ?? string.Empty)
            .Trim()
            .Replace(" ", string.Empty)
            .Replace("\u064a", "\u06cc")
            .Replace("\u0643", "\u06a9");

        return string.IsNullOrWhiteSpace(unit) ||
               unit.Equals("gb", StringComparison.OrdinalIgnoreCase) ||
               unit.Equals("g", StringComparison.OrdinalIgnoreCase) ||
               unit.Contains("\u06af\u06cc\u06af", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Matches a super-admin reply against an enabled metered duration.
    /// </summary>
    /// <param name="service">Current global service whose enabled duration options are authoritative.</param>
    /// <param name="text">
    /// Telegram text containing a bracketed duration key, raw key, or configured display label. Null and empty values
    /// are accepted but do not match.
    /// </param>
    /// <returns>
    /// The enabled detached duration definition that matches, or <c>null</c> when the duration is unknown or disabled.
    /// </returns>
    /// <remarks>
    /// Returning null keeps the admin state at duration selection and prevents any account-creation side effect.
    /// </remarks>
    private static XuiV3DurationOption TryGetDurationFromText(XuiV3ServiceDefinition service, string text)
    {
        var key = ExtractBracketValue(text);
        return XuiV3PurchaseService.GetEnabledDurationOptions(service).FirstOrDefault(duration =>
            string.Equals(duration.Key, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(duration.Key, text?.Trim(), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(duration.DisplayName, text?.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static XuiV3UnlimitedPlan TryGetUnlimitedPlanFromText(XuiV3ServiceDefinition service, string text)
    {
        var key = ExtractBracketValue(text);
        return service.UnlimitedPlans.FirstOrDefault(plan =>
            plan.IsEnabled &&
            (string.Equals(plan.Key, key, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(plan.Key, text?.Trim(), StringComparison.OrdinalIgnoreCase) ||
             string.Equals(plan.DisplayName, text?.Trim(), StringComparison.OrdinalIgnoreCase)));
    }

    private static int? TryGetGenericDurationDays(string text)
    {
        var key = ExtractBracketValue(text);
        if (int.TryParse(NormalizeDigits(key), out var days))
            return days;

        return TryGetIntFromText(text, out days) ? days : null;
    }

    /// <summary>Builds the admin issuance confirmation without applying the customer traffic minimum.</summary>
    /// <param name="user">Required bot-scoped administrator state containing the recipient and selected limits.</param>
    /// <param name="actorTelegramUserId">Authenticated Telegram sender id, checked against the global super-admin list.</param>
    /// <returns>HTML confirmation text; no account, wallet or state mutation is performed.</returns>
    /// <remarks>Recipient and colleague roles do not grant the exemption. Other catalog validation remains active.</remarks>
    /// <exception cref="UnauthorizedAccessException">The sender is not a configured super-admin.</exception>
    /// <exception cref="InvalidOperationException">The selected service or plan limits are invalid.</exception>
    /// <exception cref="OverflowException">The requested quantity times the public unit price exceeds signed 64-bit toman.</exception>
    /// <example><code>var html = BuildCreateSummary(state, senderId);</code></example>
    private string BuildCreateSummary(User user, long actorTelegramUserId)
    {
        var selection = BuildCreateSelection(user);
        var resolved = _purchaseService.ResolvePurchase(selection, false, actorTelegramUserId);
        var accountCount = XuiV3PurchaseService.NormalizeAccountCount(user.PendingAccountCount);
        var totalPrice = PricePolicy.ForAccounts(resolved.PriceToman, accountCount);
        var durationText = resolved.DurationDays <= 0 ? "نامحدود / لایف‌تایم" : $"{resolved.DurationDays} روز";
        var planText = resolved.IsUnlimited
            ? resolved.UnlimitedPlan?.DisplayName
            : resolved.Duration?.DisplayName;
        var commentText = string.IsNullOrWhiteSpace(user.PendingUserComment)
            ? "ندارد"
            : user.PendingUserComment;
        var trafficLabel = resolved.IsUnlimited ? "حد مصرف منصفانه هر اکانت" : "حجم هر اکانت";

        return "✅ خلاصه ساخت اکانت نسخه ۳\n\n" +
               $"👤 مالک اکانت: <code>{Html(user.ConfigLink)}</code>\n" +
               $"🧩 نوع سرویس: <code>{Html(resolved.Service.DisplayName)}</code>\n" +
               $"📌 پلن: <code>{Html(planText)}</code>\n" +
               $"📦 {trafficLabel}: <code>{Html(XuiV3PurchaseService.FormatTrafficSize(resolved.TrafficBytes, resolved.TrafficGb))}</code>\n" +
               $"⏳ زمان: <code>{Html(durationText)}</code>\n" +
               $"👥 محدودیت کاربر/IP: <code>{resolved.LimitIp}</code>\n" +
               $"🔢 تعداد اکانت: <code>{accountCount}</code>\n" +
               $"💰 قیمت واحد: <code>{Html(resolved.PriceToman.FormatCurrency())}</code>\n" +
               $"💳 قیمت کل: <code>{Html(totalPrice.FormatCurrency())}</code>\n" +
               $"📝 کامنت: <code>{Html(commentText)}</code>\n" +
               $"🔗 Inbound IDs: <code>{Html(string.Join(",", resolved.Service.InboundIds ?? new List<int>()))}</code>\n\n" +
               "برای سوپرادمین، از کیف پول مبلغی کم نمی‌شود.";
    }

    private XuiV3PurchaseSelection BuildCreateSelection(User user)
    {
        var service = FindService(user.SelectedCountry);
        return service.IsUnlimited
            ? new XuiV3PurchaseSelection
            {
                ServiceKey = service.Key,
                UnlimitedPlanKey = user.Type,
                AccountCount = XuiV3PurchaseService.NormalizeAccountCount(user.PendingAccountCount),
                UserComment = user.PendingUserComment
            }
            : new XuiV3PurchaseSelection
            {
                ServiceKey = service.Key,
                TrafficGb = int.TryParse(user.TotoalGB, out var trafficGb) ? trafficGb : 0,
                DurationKey = user.SelectedPeriod,
                AccountCount = XuiV3PurchaseService.NormalizeAccountCount(user.PendingAccountCount),
                UserComment = user.PendingUserComment
            };
    }

    /// <summary>Creates one free admin-issued account using the administrator's durable conversation intent.</summary>
    /// <param name="currentUser">Detached bot/admin state containing target Telegram owner and the selected plan.</param>
    /// <param name="actorTelegramUserId">Authenticated super-admin Telegram id recorded in creation metadata.</param>
    /// <param name="cancellationToken">Cancellation of intent persistence, panel work and metadata updates.</param>
    /// <returns>The verified account or safe failed result; no wallet debit is performed.</returns>
    /// <remarks>The session is saved before HTTP and its creation key is reused across duplicate confirmations.
    /// The configured super-admin actor, not the recipient, exempts issuance from the customer traffic minimum.</remarks>
    /// <exception cref="UnauthorizedAccessException">The actor is not a configured super-admin.</exception>
    /// <exception cref="InvalidOperationException">The recipient id or selected catalog limits are invalid.</exception>
    private async Task<XuiV3AccountCreationResult> CreateAdminAccountAsync(
        User currentUser,
        long actorTelegramUserId,
        CancellationToken cancellationToken)
    {
        if (!long.TryParse(currentUser.ConfigLink, out var targetTelegramUserId))
            throw new InvalidOperationException("Target telegram user id is not valid.");

        await EnsureAdminCreationSessionAsync(currentUser);
        var service = FindService(currentUser.SelectedCountry);
        var selection = service.IsUnlimited
            ? new XuiV3PurchaseSelection { ServiceKey = service.Key, UnlimitedPlanKey = currentUser.Type }
            : new XuiV3PurchaseSelection
            {
                ServiceKey = service.Key,
                TrafficGb = int.TryParse(currentUser.TotoalGB, out var trafficGb) ? trafficGb : 0,
                DurationKey = currentUser.SelectedPeriod
            };

        var targetUser = await _credentialsDbContext.GetUserStatusWithId(targetTelegramUserId)
                         ?? new CredUser
                         {
                             TelegramUserId = targetTelegramUserId,
                             ChatID = targetTelegramUserId,
                             AccountBalance = 0
                         };

        var serverInfo = BuildConfiguredPanelServerInfo();
        var creation = await _purchaseService.CreateAccountAsync(
            targetUser,
            serverInfo,
            selection,
            serverInfo.Url,
            cancellationToken,
            new XuiV3AccountMetadataOptions
            {
                OperationKey = $"admin-create:{BotContextAccessor.CurrentBotId}:{actorTelegramUserId}:{currentUser.PurchaseSessionId}:1",
                CreatedByTelegramUserId = actorTelegramUserId,
                LastUpdatedByTelegramUserId = actorTelegramUserId,
                LastAction = "admin-create",
                SaveUserStatus = false
            },
            adminActorTelegramUserId: actorTelegramUserId);

        if (!creation.Success)
            return creation;

        var clientResponse = await ApiServicev3.GetClientAsync(serverInfo, _configuration, creation.Email, cancellationToken);
        if (clientResponse.Success && clientResponse.Obj != null)
        {
            var client = clientResponse.Obj;
            var metadata = TryReadMetadata(client.Comment) ?? new XuiV3ClientMetadata();
            metadata.TelegramUserId = client.TgId == 0 ? targetTelegramUserId : client.TgId;
            metadata.CreatedByTelegramUserId = actorTelegramUserId;
            metadata.LastUpdatedByTelegramUserId = actorTelegramUserId;
            metadata.LastAction = "admin-create";

            var updatedPayload = CopyClientPayload(client);
            updatedPayload.Comment = JsonConvert.SerializeObject(metadata, Formatting.None);

            var updateResponse = await ApiServicev3.UpdateClientAsync(
                serverInfo,
                _configuration,
                client.Email,
                updatedPayload,
                cancellationToken);

            if (updateResponse.Success)
                creation.Comment = updatedPayload.Comment;
        }

        return creation;
    }

    /// <summary>Creates an admin-issued batch whose accounts share a durable confirmation-session identity.</summary>
    /// <param name="currentUser">Detached bot/admin state identifying the target customer, plan and account count.</param>
    /// <param name="actorTelegramUserId">Authenticated super-admin Telegram id; admin issuance does not debit a wallet.</param>
    /// <param name="cancellationToken">Cancellation of local reservation and external provisioning.</param>
    /// <returns>The verified subset of the batch and any safe failure; uncertain creation remains reserved for review.</returns>
    /// <remarks>Each account receives its own stable index under the persisted batch session key.
    /// The configured super-admin actor exempts every account from the customer traffic minimum, not other validation.</remarks>
    /// <exception cref="UnauthorizedAccessException">The actor is not a configured super-admin.</exception>
    /// <exception cref="InvalidOperationException">The recipient id or selected catalog limits are invalid.</exception>
    private async Task<XuiV3BulkCreationResult> CreateAdminAccountsAsync(
        User currentUser,
        long actorTelegramUserId,
        CancellationToken cancellationToken)
    {
        if (!long.TryParse(currentUser.ConfigLink, out var targetTelegramUserId))
            throw new InvalidOperationException("Target telegram user id is not valid.");

        await EnsureAdminCreationSessionAsync(currentUser);
        var selection = BuildCreateSelection(currentUser);
        var accountCount = XuiV3PurchaseService.NormalizeAccountCount(currentUser.PendingAccountCount);
        selection.AccountCount = accountCount;
        selection.UserComment = currentUser.PendingUserComment;

        var targetUser = await _credentialsDbContext.GetUserStatusWithId(targetTelegramUserId)
                         ?? new CredUser
                         {
                             TelegramUserId = targetTelegramUserId,
                             ChatID = targetTelegramUserId,
                             AccountBalance = 0
                         };
        var serverInfo = BuildConfiguredPanelServerInfo();
        return await _purchaseService.CreateBulkAccountsAsync(
            targetUser,
            serverInfo,
            selection,
            serverInfo.Url,
            new XuiV3BulkCreateOptions
            {
                BulkOrderId = $"admin-create:{BotContextAccessor.CurrentBotId}:{actorTelegramUserId}:{currentUser.PurchaseSessionId}",
                AccountCount = accountCount,
                UserComment = currentUser.PendingUserComment,
                CreatedByTelegramUserId = actorTelegramUserId,
                LastUpdatedByTelegramUserId = actorTelegramUserId,
                LastAction = "admin-create",
                NextAccountCounter = 0,
                SaveUserStatus = false
            },
            cancellationToken,
            adminActorTelegramUserId: actorTelegramUserId);
    }

    /// <summary>Persists an admin creation intent before the first panel mutation.</summary>
    /// <param name="state">Detached conversation keyed by the current bot and the admin's Telegram user id.</param>
    /// <returns>A task completing when a new session key is saved or the existing key is retained.</returns>
    /// <remarks>A cleared conversation starts a new intent; repeated confirmations reuse the same session.</remarks>
    private async Task EnsureAdminCreationSessionAsync(User state)
    {
        if (!string.IsNullOrWhiteSpace(state.PurchaseSessionId)) return;
        state.PurchaseSessionId = Guid.NewGuid().ToString("N");
        await _state.SaveUserStatus(state);
    }

    private static string BuildAdminCreateLogMessage(
        User currentUser,
        long actorTelegramUserId,
        XuiV3AccountCreationResult creation)
    {
        var targetUserId = string.IsNullOrWhiteSpace(currentUser?.ConfigLink) ? "unknown" : currentUser.ConfigLink.Trim();
        var metadata = TryReadMetadata(creation?.Comment);
        var sb = new StringBuilder();
        sb.AppendLine("ساخت اکانت نسخه ۳ توسط ادمین");
        sb.AppendLine($"ادمین `{actorTelegramUserId}`");
        sb.AppendLine($"مالک `{targetUserId}`");
        sb.AppendLine($"تاریخ ساخت `{FormatMetadataCreatedAt(metadata)}`");

        if (!string.IsNullOrWhiteSpace(metadata?.ServiceName))
            sb.AppendLine($"سرویس `{metadata.ServiceName}`");

        sb.AppendLine($"نام اکانت `{creation.Email}`");
        sb.AppendLine($"حجم `{creation.TrafficGb} GB`");
        sb.AppendLine($"انقضا `{FormatExpiry(creation.ExpiryTime)}`");
        sb.AppendLine($"سابلینک `{creation.SubLink}`");
        return sb.ToString();
    }

    /// <summary>
    /// Builds the bounded Telegram HTML audit for accounts created manually by a configured super-admin.
    /// </summary>
    /// <param name="currentUser">
    /// Bot-scoped admin conversation state whose <c>ConfigLink</c> contains the numeric Telegram user id that owns the
    /// created accounts. A missing value is represented as <c>unknown</c> in the protected audit.
    /// </param>
    /// <param name="actorTelegramUserId">
    /// Numeric Telegram user id of the configured super-admin who confirmed the XUI creation; it is global audit
    /// identity rather than a tenant, chat, bot, or panel id and must be positive at the caller.
    /// </param>
    /// <param name="result">
    /// Completed XUI bulk-creation result containing the local bulk order id, service and limit snapshot, successful
    /// account identifiers, and safe per-row failures. The result must not be null.
    /// </param>
    /// <param name="timing">Monotonic panel-API and end-to-end duration snapshot for the admin create activity.</param>
    /// <returns>
    /// Non-null HTML-safe text whose dynamic values are wrapped in Telegram <c>code</c> entities. The returned text is
    /// intended only for <see cref="LoggerExtensions.LogTelegramHtml"/> and must not be sent as Markdown.
    /// </returns>
    /// <remarks>
    /// User comments and provider-derived values are shortened where appropriate and HTML-encoded before formatting.
    /// The account count is bounded by <see cref="XuiV3PurchaseService.MaxBulkAccountCount"/>, keeping the audit below
    /// Telegram's single-message limit. This method has no database, panel, wallet, or Telegram side effects.
    /// </remarks>
    /// <example>
    /// <code>
    /// var audit = BuildAdminBulkCreateLogMessage(state, 123456789, bulkResult, timing.Snapshot());
    /// logger.LogTelegramHtml(audit);
    /// </code>
    /// </example>
    private static string BuildAdminBulkCreateLogMessage(
        User currentUser,
        long actorTelegramUserId,
        XuiV3BulkCreationResult result,
        XuiOperationTimingSnapshot timing)
    {
        var targetUserId = string.IsNullOrWhiteSpace(currentUser?.ConfigLink) ? "unknown" : currentUser.ConfigLink.Trim();
        var metadata = TryReadMetadata(result.CreatedAccounts.FirstOrDefault()?.Comment);
        var sb = new StringBuilder();
        sb.AppendLine("ساخت انبوه اکانت نسخه ۳ توسط ادمین");
        sb.AppendLine($"ادمین <code>{actorTelegramUserId}</code>");
        sb.AppendLine($"مالک <code>{Html(targetUserId)}</code>");
        sb.AppendLine($"شناسه سفارش <code>{Html(result.BulkOrderId)}</code>");
        sb.AppendLine($"تاریخ ساخت <code>{Html(FormatMetadataCreatedAt(metadata))}</code>");
        sb.AppendLine($"سرویس <code>{Html(result.ServiceName)}</code>");
        sb.AppendLine($"تعداد درخواست <code>{result.RequestedCount}</code>");
        sb.AppendLine($"تعداد موفق <code>{result.SuccessfulCount}</code>");
        sb.AppendLine($"{(string.Equals(metadata?.ServiceKind, XuiV3ServiceKinds.Unlimited, StringComparison.OrdinalIgnoreCase) ? "حد مصرف منصفانه هر اکانت" : "حجم هر اکانت")} <code>{Html(XuiV3PurchaseService.FormatTrafficSize(result.TrafficBytes, result.TrafficGb))}</code>");
        sb.AppendLine($"مدت <code>{Html(result.DurationDays <= 0 ? "نامحدود" : result.DurationDays + " روز")}</code>");

        if (!string.IsNullOrWhiteSpace(metadata?.UserComment))
            sb.AppendLine($"کامنت کاربر <code>{Html(ShortenForLog(metadata.UserComment, 120))}</code>");

        if (result.CreatedAccounts.Count > 0)
        {
            sb.AppendLine("اکانت‌های ساخته‌شده:");
            foreach (var account in result.CreatedAccounts)
                sb.AppendLine($"<code>{Html(account.Email)}</code>");
        }

        if (result.Failures.Count > 0)
        {
            sb.AppendLine("خطاها:");
            foreach (var failure in result.Failures)
                sb.AppendLine($"ردیف <code>{failure.Index}</code> - <code>{Html(ShortenForLog(XuiV3UserSafeError.ForAccountCreation(failure.Message), 120))}</code>");
        }

        sb.AppendLine();
        sb.Append(XuiOperationTiming.BuildHtmlLines(timing));

        return sb.ToString();
    }

    private static string BuildAdminBulkFailureText(XuiV3BulkCreationResult result)
    {
        var lines = new List<string>
        {
            "⚠️ بخشی از ساخت انبوه ناموفق بود.",
            "",
            $"تعداد درخواستی: <code>{result.RequestedCount}</code>",
            $"تعداد ساخته‌شده: <code>{result.SuccessfulCount}</code>"
        };

        foreach (var failure in result.Failures)
            lines.Add($"ردیف <code>{failure.Index}</code>: <code>{Html(ShortenForLog(XuiV3UserSafeError.ForAccountCreation(failure.Message), 160))}</code>");

        return string.Join("\n", lines);
    }

    private static string ShortenForLog(string value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var normalized = value.Trim().Replace("\r", " ").Replace("\n", " ");
        return normalized.Length <= maxLength ? normalized : normalized.Substring(0, maxLength) + "...";
    }

    /// <summary>
    /// Builds the HTML audit for one successful super-admin XUI renewal, including panel and end-to-end duration.
    /// </summary>
    /// <param name="currentUser">Bot-scoped admin state containing the selected target owner id.</param>
    /// <param name="actorTelegramUserId">Numeric Telegram id of the configured super-admin actor.</param>
    /// <param name="client">Renewed panel client after the accepted update and optional counter reset.</param>
    /// <param name="serverInfo">Panel descriptor used to rebuild the protected subscription link.</param>
    /// <param name="addTrafficGb">Traffic added or replaced, in GB.</param>
    /// <param name="addDays">Days added or replaced; zero represents lifetime behavior.</param>
    /// <param name="timing">Monotonic duration snapshot captured after customer/admin result delivery.</param>
    /// <returns>HTML-safe private-channel audit text; dynamic values are encoded before insertion.</returns>
    /// <remarks>This method formats only and has no XUI, database, Telegram, wallet, or order side effects.</remarks>
    private static string BuildAdminRenewLogMessage(
        User currentUser,
        long actorTelegramUserId,
        XuiV3Client client,
        ServerInfo serverInfo,
        int addTrafficGb,
        int addDays,
        XuiOperationTimingSnapshot timing)
    {
        var targetUserId = string.IsNullOrWhiteSpace(currentUser?.ConfigLink) ? client.TgId.ToString() : currentUser.ConfigLink.Trim();
        var metadata = TryReadMetadata(client?.Comment);
        var sb = new StringBuilder();
        sb.AppendLine("تمدید اکانت نسخه ۳ توسط ادمین");
        sb.AppendLine($"ادمین <code>{actorTelegramUserId}</code>");
        sb.AppendLine($"مالک <code>{Html(targetUserId)}</code>");
        sb.AppendLine($"تاریخ ساخت <code>{Html(FormatMetadataCreatedAt(metadata))}</code>");

        if (!string.IsNullOrWhiteSpace(metadata?.ServiceName))
            sb.AppendLine($"سرویس <code>{Html(metadata.ServiceName)}</code>");

        sb.AppendLine($"نام اکانت <code>{Html(client.Email)}</code>");
        sb.AppendLine($"حجم اضافه <code>{addTrafficGb} GB</code>");
        sb.AppendLine($"زمان اضافه <code>{Html(addDays <= 0 ? "نامحدود" : $"{addDays} روز")}</code>");
        sb.AppendLine($"سابلینک <code>{Html(ApiServicev3.BuildSubscriptionLink(serverInfo, client.SubId ?? client.Email))}</code>");
        sb.AppendLine();
        sb.Append(XuiOperationTiming.BuildHtmlLines(timing));
        return sb.ToString();
    }

    /// <summary>
    /// Builds a bounded HTML failure audit for a super-admin XUI mutation without exposing raw provider data.
    /// </summary>
    /// <param name="title">Fixed activity title identifying create, renew, delete, or edit behavior.</param>
    /// <param name="actorTelegramUserId">Numeric Telegram id of the configured super-admin actor.</param>
    /// <param name="result">Coarse safe outcome; raw response bodies and exception messages are forbidden.</param>
    /// <param name="timing">Monotonic API and total duration snapshot captured at failure.</param>
    /// <param name="accountEmail">Optional target account email/name; it may be null when lookup failed.</param>
    /// <returns>HTML-safe text for <see cref="LoggerExtensions.LogTelegramHtml"/>.</returns>
    /// <remarks>The method has no external or persistence side effects.</remarks>
    private static string BuildAdminOperationFailureLogMessage(
        string title,
        long actorTelegramUserId,
        string result,
        XuiOperationTimingSnapshot timing,
        string accountEmail = null)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"<b>{Html(title)}</b>");
        builder.AppendLine();
        builder.AppendLine($"ادمین: <code>{actorTelegramUserId}</code>");
        builder.AppendLine($"نتیجه: <code>{Html(result)}</code>");
        if (!string.IsNullOrWhiteSpace(accountEmail))
            builder.AppendLine($"اکانت: <code>{Html(accountEmail)}</code>");
        builder.AppendLine();
        builder.Append(XuiOperationTiming.BuildHtmlLines(timing));
        return builder.ToString();
    }

    /// <summary>
    /// Builds the HTML audit for one super-admin bulk deletion of expired XUI accounts.
    /// </summary>
    /// <param name="actor">Resolved super-admin credentials profile used for private audit attribution.</param>
    /// <param name="targetTelegramUserId">Numeric Telegram id whose owned expired accounts were revalidated.</param>
    /// <param name="deleted">Account emails accepted by the panel bulk-delete call; the collection may be empty.</param>
    /// <param name="failed">Account emails not deleted; the collection may be empty.</param>
    /// <param name="timing">Monotonic duration snapshot covering panel reads, delete call, and local result work.</param>
    /// <returns>HTML-safe text for the central Telegram logger channel.</returns>
    /// <remarks>The method formats only; it does not delete clients or modify state.</remarks>
    private static string BuildAdminDeleteExpiredLogMessage(
        CredUser actor,
        long targetTelegramUserId,
        IReadOnlyCollection<string> deleted,
        IReadOnlyCollection<string> failed,
        XuiOperationTimingSnapshot timing)
    {
        var sb = new StringBuilder();
        sb.AppendLine("حذف اکانت‌های منقضی نسخه ۳ توسط ادمین");
        sb.AppendLine($"تاریخ <code>{Html(DateTime.UtcNow.AddMinutes(210).ConvertToHijriShamsi())}</code>");
        sb.AppendLine($"ادمین <code>{Html(FormatActor(actor))}</code>");
        sb.AppendLine($"کاربر هدف <code>{targetTelegramUserId}</code>");
        sb.AppendLine($"تعداد حذف‌شده <code>{deleted?.Count ?? 0}</code>");
        sb.AppendLine($"تعداد ناموفق <code>{failed?.Count ?? 0}</code>");

        if (deleted != null && deleted.Count > 0)
        {
            sb.AppendLine("اکانت‌های حذف‌شده:");
            foreach (var email in deleted)
                sb.AppendLine($"- <code>{Html(email)}</code>");
        }

        if (failed != null && failed.Count > 0)
        {
            sb.AppendLine("اکانت‌های حذف‌نشده:");
            foreach (var email in failed)
                sb.AppendLine($"- <code>{Html(email)}</code>");
        }

        sb.AppendLine();
        sb.Append(XuiOperationTiming.BuildHtmlLines(timing));

        return sb.ToString();
    }

    private static string FormatActor(CredUser actor)
    {
        if (actor == null)
            return "unknown";

        var parts = new List<string> { actor.TelegramUserId.ToString() };
        if (!string.IsNullOrWhiteSpace(actor.Username))
            parts.Add("@" + actor.Username.Trim().TrimStart('@'));

        var fullName = string.Join(" ", new[] { actor.FirstName, actor.LastName }
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim()));

        if (!string.IsNullOrWhiteSpace(fullName))
            parts.Add(fullName);

        return string.Join(" - ", parts);
    }

    private static string FormatMetadataCreatedAt(XuiV3ClientMetadata metadata)
    {
        if (metadata == null)
            return "نامشخص";

        return metadata.CreatedAtUtc.AddMinutes(210).ConvertToHijriShamsi();
    }

    private static string BuildCreatedAccountInfo(XuiV3AccountCreationResult creation)
    {
        var expiryText = FormatExpiry(creation.ExpiryTime);
        var metadata = TryReadMetadata(creation.Comment);
        var trafficLabel = string.Equals(metadata?.ServiceKind, XuiV3ServiceKinds.Unlimited, StringComparison.OrdinalIgnoreCase)
            ? "حد مصرف منصفانه"
            : "حجم";
        var text = "✅ اکانت نسخه ۳ با موفقیت ساخته شد.\n\n" +
               $"👤 نام اکانت: <code>{Html(creation.Email)}</code>\n" +
               $"📦 {trafficLabel}: <code>{Html(XuiV3PurchaseService.FormatTrafficSize(creation.TrafficBytes, creation.TrafficGb))}</code>\n" +
               $"⏳ انقضا: <code>{Html(expiryText)}</code>\n" +
               $"🔗 Inbound IDs: <code>{Html(string.Join(",", creation.InboundIds ?? new List<int>()))}</code>\n\n" +
               "🔗 سابلینک:\n" +
               $"<code>{Html(creation.SubLink)}</code>";

        if (!string.IsNullOrWhiteSpace(metadata?.UserComment))
            text += $"\n\n📝 کامنت:\n<code>{Html(metadata.UserComment)}</code>";

        return text;
    }

    /// <summary>
    /// Builds the super-admin renewal preview from explicit traffic/day input and the latest XUI client state.
    /// </summary>
    /// <param name="user">
    /// Admin conversation state containing the target account email, resolved service key, traffic in GB, and duration
    /// in days. The account owner stored on XUI is preserved and is not replaced by this state's Telegram id.
    /// </param>
    /// <param name="cancellationToken">Token that cancels the read-only XUI lookup used to enrich the preview.</param>
    /// <returns>
    /// HTML-safe Persian summary describing exact traffic addition or expired-account replacement, reset behavior,
    /// and added duration. The method returns a plan-only fallback if panel lookup is unavailable.
    /// </returns>
    /// <remarks>
    /// This method does not update XUI. Unlimited calculations use the same shared policy as customer and tenant
    /// renewals: no quota is inferred from the final number of days.
    /// </remarks>
    private async Task<string> BuildRenewSummaryAsync(User user, CancellationToken cancellationToken)
    {
        var trafficGb = int.TryParse(user.TotoalGB, out var parsedTraffic) ? parsedTraffic : 0;
        var days = int.TryParse(user.SelectedPeriod, out var parsedDays) ? parsedDays : 0;
        var durationText = days <= 0 ? "نامحدود / لایف‌تایم" : $"{days} روز";
        XuiV3RenewalCalculation renewal = null;

        try
        {
            var serverInfo = BuildConfiguredPanelServerInfo();
            var clientResponse = await ApiServicev3.GetClientAsync(serverInfo, _configuration, user.ConfigLink, cancellationToken);
            if (clientResponse.Success && clientResponse.Obj != null)
            {
                var service = TryFindService(user.SelectedCountry) ?? ResolveServiceForClient(clientResponse.Obj);
                renewal = XuiV3RenewalPolicy.CalculateAdmin(clientResponse.Obj, service, trafficGb, days, "admin-renew-summary", user.Id);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[XUIv3] admin renew summary lookup failed actor={user.Id}, email={user.ConfigLink}: {ex.Message}");
        }

        var trafficLine = renewal?.IsUnlimited == true
            ? renewal.ShouldResetTraffic
                ? $"📦 حجم جدید بعد از ریست مصرف: <code>{Html(XuiV3PurchaseService.FormatTrafficSize(renewal.RenewedTrafficBytes))}</code>\n"
                : $"📦 حجم اضافه: <code>{Html(XuiV3PurchaseService.FormatTrafficSize(renewal.RenewedTrafficBytes))}</code>\n" +
                  $"📦 حجم کل بعد از تمدید: <code>{Html(XuiV3PurchaseService.FormatTrafficSize(renewal.TotalBytesAfterRenew))}</code>\n"
            : renewal?.ShouldResetTraffic == true
                ? $"📦 حجم جدید بعد از ریست مصرف: <code>{Html(XuiV3PurchaseService.FormatTrafficSize(renewal.TargetAvailableTrafficBytes))}</code>\n"
                : $"📦 حجم اضافه: <code>{trafficGb} GB</code>\n";

        var resetLine = renewal?.ShouldResetTraffic == true
            ? "🔄 اکانت منقضی شده است؛ مصرف قبلی ریست می‌شود و حجم تمدید جایگزین حجم قبلی خواهد شد.\n"
            : "";

        return "✅ خلاصه تمدید اکانت نسخه ۳\n\n" +
               $"👤 اکانت: <code>{Html(user.ConfigLink)}</code>\n" +
               trafficLine +
               resetLine +
               $"⏳ زمان اضافه: <code>{Html(durationText)}</code>\n\n" +
               "مالک اکانت از روی خود پنل حفظ می‌شود و به آیدی سوپرادمین تغییر نمی‌کند.";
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
    /// Reads the configured traffic limit for an XUI v3 client without requiring the nested traffic object.
    /// </summary>
    /// <param name="client">
    /// XUI v3 client returned by the panel. The value may be null or may have a null <c>Traffic</c> property
    /// when the panel omits traffic counters from an account-info response.
    /// </param>
    /// <returns>
    /// Traffic limit in bytes. Returns <c>0</c> when the panel did not provide a limit in top-level fields,
    /// nested traffic fields, or the raw <c>Extra</c> dictionary.
    /// </returns>
    /// <remarks>
    /// The lookup order matches the v3 payload variants seen in production: top-level <c>TotalGB</c> first,
    /// then <c>Traffic.TotalGB</c>, then <c>Traffic.Total</c>, and finally <c>Extra["totalGB"]</c>.
    /// Keeping this helper null-safe prevents admin account-status and renewal screens from crashing when
    /// <c>traffic == null</c>.
    /// </remarks>
    private static long GetTotalBytes(XuiV3Client client)
    {
        if (client == null)
            return 0;

        if (client.TotalGB > 0)
            return client.TotalGB;

        var traffic = client.Traffic;
        if (traffic?.TotalGB > 0)
            return traffic.TotalGB;

        if (traffic?.Total > 0)
            return traffic.Total;

        return ReadLongExtra(client, "totalGB");
    }

    /// <summary>
    /// Reads consumed upload and download bytes for an XUI v3 client without assuming traffic counters exist.
    /// </summary>
    /// <param name="client">
    /// XUI v3 client returned by the panel. The nested <c>Traffic</c> property may be null.
    /// </param>
    /// <returns>
    /// Sum of uploaded and downloaded bytes. Missing counters are treated as zero and then resolved from
    /// <c>Extra["up"]</c> and <c>Extra["down"]</c> when available.
    /// </returns>
    /// <remarks>
    /// Admin account-info rendering calls this method for every result row. It must never throw for partially
    /// populated v3 clients because those exceptions stop the Telegram update handler.
    /// </remarks>
    private static long GetUsedBytes(XuiV3Client client)
    {
        if (client == null)
            return 0;

        var traffic = client.Traffic;
        return (traffic?.Up ?? ReadLongExtra(client, "up")) +
               (traffic?.Down ?? ReadLongExtra(client, "down"));
    }

    private static bool IsExpired(long expiryTime)
    {
        return expiryTime > 0 &&
               DateTimeOffset.FromUnixTimeMilliseconds(expiryTime).UtcDateTime < DateTime.UtcNow;
    }

    private static bool IsExpiredOrDepleted(XuiV3Client client)
    {
        if (client == null)
            return false;

        if (IsExpired(GetExpiryTime(client)))
            return true;

        var totalBytes = GetTotalBytes(client);
        var usedBytes = GetUsedBytes(client);
        return totalBytes > 0 && usedBytes >= totalBytes;
    }

    private static bool ClientBelongsToUser(XuiV3Client client, long telegramUserId)
    {
        if (client == null)
            return false;

        if (client.TgId == telegramUserId)
            return true;

        var metadata = TryReadMetadata(client.Comment);
        return metadata?.TelegramUserId == telegramUserId;
    }

    private static bool TryParseTelegramIdAndAccountCounter(string input, out long telegramUserId, out int accountCounter)
    {
        telegramUserId = 0;
        accountCounter = 0;

        var values = ParseTelegramUserIds(input);
        if (values.Count < 2)
            return false;

        telegramUserId = values[0];
        if (values[1] > int.MaxValue)
            return false;

        accountCounter = (int)values[1];
        return telegramUserId > 0 && accountCounter > 0;
    }

    private static bool ClientHasAccountCounter(XuiV3Client client, int accountCounter)
    {
        if (client == null || accountCounter <= 0)
            return false;

        var metadata = TryReadMetadata(client.Comment);
        if (metadata?.AccountCounter == accountCounter)
            return true;

        var normalizedEmail = NormalizeDigits(client.Email ?? string.Empty).Trim();
        return normalizedEmail.EndsWith("_" + accountCounter, StringComparison.OrdinalIgnoreCase);
    }

    private static string GetExpiryOrTrafficReason(XuiV3Client client)
    {
        var reasons = new List<string>();
        if (IsExpired(GetExpiryTime(client)))
            reasons.Add("اتمام زمان");

        var totalBytes = GetTotalBytes(client);
        var usedBytes = GetUsedBytes(client);
        if (totalBytes > 0 && usedBytes >= totalBytes)
            reasons.Add("اتمام حجم");

        return reasons.Count == 0 ? "نامشخص" : string.Join(" + ", reasons);
    }

    private static string BuildDeleteExpiredConfirmationText(IReadOnlyCollection<XuiV3Client> clients, bool isAdmin, long telegramUserId)
    {
        var builder = new StringBuilder();
        builder.AppendLine(isAdmin
            ? "🗑 لیست اکانت‌های منقضی کاربر مورد نظر"
            : "🗑 لیست اکانت‌های منقضی شما");
        builder.AppendLine();
        builder.AppendLine($"👤 تلگرام آیدی: <code>{telegramUserId}</code>");
        builder.AppendLine($"📦 تعداد: <code>{clients.Count}</code>");
        builder.AppendLine();

        foreach (var client in clients)
        {
            builder.AppendLine($"• <code>{Html(client.Email)}</code>");
            builder.AppendLine($"  علت: <code>{Html(GetExpiryOrTrafficReason(client))}</code>");
            builder.AppendLine($"  انقضا: <code>{Html(FormatDeleteExpiry(client))}</code>");
            builder.AppendLine($"  مصرف: <code>{Html(FormatDeleteTraffic(client))}</code>");
        }

        builder.AppendLine();
        builder.AppendLine("در صورت تایید، این اکانت‌ها از پنل نسخه ۳ حذف می‌شوند.");
        return builder.ToString();
    }

    private static string BuildDeleteExpiredResultText(
        IReadOnlyCollection<string> deleted,
        IReadOnlyCollection<string> failed,
        bool isAdmin,
        long telegramUserId)
    {
        var builder = new StringBuilder();
        builder.AppendLine(isAdmin
            ? "✅ نتیجه حذف اکانت‌های منقضی کاربر"
            : "✅ نتیجه حذف اکانت‌های منقضی شما");
        builder.AppendLine();
        builder.AppendLine($"👤 تلگرام آیدی: <code>{telegramUserId}</code>");
        builder.AppendLine($"🗑 حذف‌شده: <code>{deleted.Count}</code>");
        builder.AppendLine($"⚠️ ناموفق: <code>{failed.Count}</code>");

        if (deleted.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("اکانت‌های حذف‌شده:");
            foreach (var email in deleted)
                builder.AppendLine($"• <code>{Html(email)}</code>");
        }

        if (failed.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("اکانت‌های حذف‌نشده:");
            foreach (var email in failed)
                builder.AppendLine($"• <code>{Html(email)}</code>");
        }

        return builder.ToString();
    }

    private static List<string> DeserializeEmailList(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new List<string>();

        try
        {
            return JsonConvert.DeserializeObject<List<string>>(raw) ?? new List<string>();
        }
        catch
        {
            return new List<string>();
        }
    }

    private static string FormatDeleteExpiry(XuiV3Client client)
    {
        var expiryTime = GetExpiryTime(client);
        if (expiryTime < 0)
            return $"{FormatFirstUseDurationDays(expiryTime)} روز بعد از اولین اتصال";

        if (expiryTime == 0)
            return "نامحدود";

        var expiryUtc = DateTimeOffset.FromUnixTimeMilliseconds(expiryTime).UtcDateTime;
        return expiryUtc.AddMinutes(210).ConvertToHijriShamsi();
    }

    private static string FormatDeleteTraffic(XuiV3Client client)
    {
        var usedBytes = GetUsedBytes(client);
        var totalBytes = GetTotalBytes(client);
        var usedText = $"{usedBytes.ConvertBytesToGB():0.##} GB";
        if (totalBytes <= 0)
            return $"{usedText} از نامحدود";

        return $"{usedText} از {totalBytes.ConvertBytesToGB():0.##} GB";
    }

    private static string ExtractBracketValue(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var start = text.LastIndexOf('[');
        var end = text.LastIndexOf(']');
        return start >= 0 && end > start
            ? text.Substring(start + 1, end - start - 1).Trim()
            : null;
    }

    private static string NormalizeDigits(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return text;

        var builder = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            var numericValue = char.GetNumericValue(ch);
            if (numericValue >= 0 && numericValue <= 9 && Math.Floor(numericValue) == numericValue)
                builder.Append((char)('0' + (int)numericValue));
            else
                builder.Append(ch);
        }

        return builder.ToString();
    }

    private static string NormalizeUserComment(string text)
    {
        return XuiV3PurchaseService.NormalizeOptionalUserComment(text) ?? string.Empty;
    }

    /// <summary>Clears the administrative conversation and sends its final result with the supplied menu.</summary>
    /// <param name="botClient">Client for the active owned or tenant bot; required and never persisted in conversation state.</param>
    /// <param name="chatId">Telegram destination chat id in the active bot, not an internal user or tenant database id.</param>
    /// <param name="currentUser">Detached administrator conversation snapshot belonging to the current BotId plus Telegram user id.</param>
    /// <param name="mainMenu">Reply markup for the caller's authorized main menu, or null to send without replacement markup.</param>
    /// <param name="text">Result text already prepared for the selected parse mode; escape user input when HTML or Markdown is used.</param>
    /// <param name="cancellationToken">Cancellation of state persistence, panel lookups or mutations, and Telegram delivery for this execution.</param>
    /// <param name="parseMode">Telegram parse mode matching the supplied text; null sends unformatted text.</param>
    /// <returns>A task completing after the documented state transition and any required Telegram or panel work.</returns>
    /// <remarks>The caller must establish the active bot context and authorize the actor before entry. Conversation writes use BotId plus TelegramUserId, preserving independent state for the same person in other bots. Network work is outside state-store transactions.</remarks>
    private async Task FinishWithMessageAsync(
        ITelegramBotClient botClient,
        ChatId chatId,
        User currentUser,
        ReplyMarkup mainMenu,
        string text,
        CancellationToken cancellationToken,
        ParseMode? parseMode = null)
    {
        await _state.ClearUserStatus(currentUser);
        await botClient.SendMessage(
            chatId: chatId,
            text: text,
            parseMode: parseMode ?? ParseMode.None,
            replyMarkup: mainMenu,
            cancellationToken: cancellationToken);
    }

    private static string BuildClientInfo(XuiV3Client client, ServerInfo serverInfo)
    {
        var subId = string.IsNullOrWhiteSpace(client.SubId) ? client.Email : client.SubId;
        var subLink = ApiServicev3.BuildSubscriptionLink(serverInfo, subId);
        var metadata = TryReadMetadata(client.Comment);

        var text = $"👤 اکانت: <code>{Html(client.Email)}</code>\n" +
                   $"🆔 Client ID: <code>{client.Id}</code>\n" +
                   $"📌 وضعیت: <code>{(client.Enable ? "active" : "disabled")}</code>\n" +
                   $"👥 تلگرام آیدی: <code>{client.TgId}</code>\n" +
                   $"📦 مصرف: <code>{FormatTraffic(client)}</code>\n" +
                   $"📅 انقضا: <code>{Html(FormatExpiry(GetExpiryTime(client)))}</code>\n" +
                   $"🔗 سابلینک: <code>{Html(subLink)}</code>\n";

        if (metadata != null)
        {
            var metadataTrafficLabel = string.Equals(metadata.ServiceKind, XuiV3ServiceKinds.Unlimited, StringComparison.OrdinalIgnoreCase)
                ? "حد مصرف منصفانه"
                : "حجم";
            text += "\n🧾 متادیتا:\n" +
                    $"نوع سرویس: <code>{Html(metadata.ServiceKey)}</code>\n" +
                    $"نام سرویس: <code>{Html(metadata.ServiceName)}</code>\n" +
                    $"پلن: <code>{Html(metadata.PlanKey)}</code>\n" +
                    $"{metadataTrafficLabel}: <code>{Html(XuiV3PurchaseService.FormatTrafficSize(metadata.TrafficBytes, metadata.TrafficGb))}</code>\n" +
                    $"مدت: <code>{metadata.DurationDays} days</code>\n" +
                    $"قیمت: <code>{Html(metadata.PriceToman.FormatCurrency())}</code>\n" +
                    $"اینباندها: <code>{Html(string.Join(",", metadata.InboundIds ?? new List<int>()))}</code>\n";

            if (!string.IsNullOrWhiteSpace(metadata.UserComment))
                text += $"کامنت کاربر: <code>{Html(metadata.UserComment)}</code>\n";
        }

        return text;
    }

    private static async Task SendAccountInfoResultsAsync(
        ITelegramBotClient botClient,
        ChatId chatId,
        IReadOnlyList<XuiV3Client> matches,
        ServerInfo serverInfo,
        CancellationToken cancellationToken)
    {
        if (matches.Count <= MaxDetailedAccountInfoMessages)
        {
            foreach (var client in matches)
            {
                await botClient.SendMessage(
                    chatId: chatId,
                    text: BuildClientInfo(client, serverInfo),
                    parseMode: ParseMode.Html,
                    cancellationToken: cancellationToken);
            }

            return;
        }

        foreach (var text in BuildCompactAccountInfoMessages(matches))
        {
            await botClient.SendMessage(
                chatId: chatId,
                text: text,
                parseMode: ParseMode.Html,
                cancellationToken: cancellationToken);
        }
    }

    private static IEnumerable<string> BuildCompactAccountInfoMessages(IReadOnlyList<XuiV3Client> clients)
    {
        var header = $"Found <code>{clients.Count}</code> accounts. Sending compact list to avoid Telegram flood limits.\n";
        header += "For full details, search the exact email/client name.\n\n";

        var builder = new StringBuilder(header);
        for (var index = 0; index < clients.Count; index++)
        {
            var line = BuildCompactAccountInfoLine(clients[index], index + 1);
            if (builder.Length > header.Length && builder.Length + line.Length > MaxTelegramTextLength)
            {
                yield return builder.ToString();
                builder.Clear();
                builder.Append(header);
            }

            builder.Append(line);
        }

        if (builder.Length > header.Length)
            yield return builder.ToString();
    }

    private static string BuildCompactAccountInfoLine(XuiV3Client client, int index)
    {
        var status = client.Enable ? "active" : "disabled";
        var email = string.IsNullOrWhiteSpace(client.Email) ? "-" : client.Email;
        var traffic = FormatTraffic(client);
        var expiry = FormatExpiry(GetExpiryTime(client));
        return $"{index}. <code>{Html(email)}</code> ID:<code>{client.Id}</code> <code>{status}</code> <code>{Html(traffic)}</code> exp:<code>{Html(expiry)}</code>\n";
    }

    /// <summary>
    /// Builds the HTML status report shown to super-admins after checking a NOWPayments row.
    /// </summary>
    /// <param name="payment">
    /// Local users.db NOWPayments row selected by order id, invoice id, or payment id.
    /// </param>
    /// <param name="data">
    /// Merged local/provider payment data used to show provider status, amount, currency, and hashes.
    /// </param>
    /// <param name="settlement">
    /// Optional settlement result. <see cref="NowPaymentsSettlementStatus.ProviderNotPaid"/> adds a warning that no
    /// balance was credited and the admin must confirm the payment inside NOWPayments first.
    /// </param>
    /// <returns>HTML-safe Telegram text for the super-admin manual status response.</returns>
    /// <remarks>
    /// This method is display-only. It must never mutate the payment row or settle a balance; settlement safety is
    /// enforced by <see cref="NowPaymentsSettlementService.ApplyManualConfirmationAsync"/>.
    /// </remarks>
    private static string BuildPaymentInfo(
        SwapinoPaymentInfo payment,
        NowPaymentsPaymentRecordData data,
        NowPaymentsSettlementResult settlement)
    {
        var providerNotPaidWarning = settlement?.Status == NowPaymentsSettlementStatus.ProviderNotPaid ||
                                     string.Equals(payment.ErrorCode, "nowpayments_provider_not_paid", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(payment.ErrorCode, "nowpayments_provider_check_failed", StringComparison.OrdinalIgnoreCase)
            ? "\n\n⚠️ <b>این پرداخت از سمت NOWPayments تایید کامل نشده است و هیچ مبلغی به موجودی کاربر اضافه نشد.</b>\n" +
              "اگر پرداخت ناقص، wrong asset یا مشکل‌دار است، ابتدا آن را داخل پنل NOWPayments تایید/Force کنید و سپس دوباره همین بررسی را در ربات انجام دهید.\n" +
              "به وضعیت محلی قبلی اعتماد نمی‌شود؛ معیار فقط وضعیت تازه‌ای است که NOWPayments در همین بررسی برمی‌گرداند.\n" +
              $"جزئیات خطا: <code>{Html(payment.ErrorMessage)}</code>"
            : string.Empty;

        return "وضعیت پرداخت NOWPayments\n\n" +
               $"Order ID: <code>{Html(payment.OrderId)}</code>\n" +
               $"Invoice ID: <code>{Html(payment.InvoiceId ?? data.InvoiceId)}</code>\n" +
               $"Payment ID: <code>{Html(payment.PaymentId ?? data.PaymentId)}</code>\n" +
               $"Telegram User: <code>{payment.TelegramUserId}</code>\n" +
               $"Amount Toman: <code>{Html(payment.AmountToman.FormatCurrency())}</code>\n" +
               $"Base: <code>{Html(FormatDecimal(payment.BaseAmount == 0 ? data.PriceAmount : payment.BaseAmount))} {Html(payment.BaseCurrency ?? data.PriceCurrency)}</code>\n" +
               $"Pay: <code>{Html(FormatDecimal(data.PayAmount))} {Html(payment.PayCurrency ?? data.PayCurrency)}</code>\n" +
               $"Actually Paid: <code>{Html(FormatDecimal(payment.ActuallyPaid == 0 ? data.ActuallyPaid : payment.ActuallyPaid))}</code>\n" +
               $"Status: <code>{Html(payment.PaymentStatus ?? data.PaymentStatus)}</code>\n" +
               $"Added To Balance: <code>{payment.IsAddedToBalance}</code>\n" +
               $"Settlement: <code>{Html(settlement?.Status.ToString() ?? "not-applied")}</code>\n" +
               $"Balance Before: <code>{Html(payment.BalanceBefore?.FormatCurrency())}</code>\n" +
               $"Balance After: <code>{Html(payment.BalanceAfter?.FormatCurrency())}</code>\n" +
               $"Payin Hash: <code>{Html(payment.PayinHash ?? data.PayinHash)}</code>\n" +
               $"Payout Hash: <code>{Html(payment.PayoutHash ?? data.PayoutHash)}</code>\n" +
               $"Invoice URL: <code>{Html(payment.InvoiceUrl ?? data.InvoiceUrl)}</code>" +
               providerNotPaidWarning;
    }

    /// <summary>
    /// Builds the HTML status summary shown to super-admins after a HooshPay manual check.
    /// </summary>
    /// <param name="payment">Local HooshPay payment row.</param>
    /// <param name="settlement">Optional settlement result when the payment was paid and settlement ran.</param>
    /// <returns>HTML-formatted payment status text.</returns>
    private static string BuildHooshPayPaymentInfo(
        HooshPayPaymentInfo payment,
        NowPaymentsSettlementResult settlement)
    {
        return "وضعیت پرداخت HooshPay\n\n" +
               $"Order ID: <code>{Html(payment.OrderId)}</code>\n" +
               $"Invoice UID: <code>{Html(payment.InvoiceUid)}</code>\n" +
               $"Telegram User: <code>{payment.TelegramUserId}</code>\n" +
               $"Chat ID: <code>{payment.ChatId}</code>\n" +
               $"Amount Toman: <code>{Html(payment.AmountToman.FormatCurrency())}</code>\n" +
               $"Payable Amount: <code>{Html(payment.PayableAmountToman.FormatCurrency())}</code>\n" +
               $"Merchant Credit: <code>{Html(payment.MerchantCreditToman.FormatCurrency())}</code>\n" +
               $"Fee: <code>{Html(payment.FeeAmountToman.FormatCurrency())}</code>\n" +
               $"Fee Percent: <code>{payment.FeePercent}</code>\n" +
               $"Fee Mode: <code>{Html(payment.FeeMode)}</code>\n" +
               $"Status: <code>{Html(payment.PaymentStatus)}</code>\n" +
               $"Tracking Code: <code>{Html(payment.TrackingCode)}</code>\n" +
               $"Added To Balance: <code>{payment.IsAddedToBalance}</code>\n" +
               $"Provisional Approval: <code>{payment.IsProvisionallyApproved}</code>\n" +
               $"Provisional Approved At: <code>{Html(payment.ProvisionalApprovedAtUtc?.AddMinutes(210).ConvertToHijriShamsi())}</code>\n" +
               $"Provisional Approved By: <code>{payment.ProvisionalApprovedByTelegramUserId}</code>\n" +
               $"Provider Confirmed After Provisional: <code>{Html(payment.ProviderConfirmedAfterProvisionalAtUtc?.AddMinutes(210).ConvertToHijriShamsi())}</code>\n" +
               $"Settlement: <code>{Html(settlement?.Status.ToString() ?? "not-applied")}</code>\n" +
               $"Balance Before: <code>{Html(payment.BalanceBefore?.FormatCurrency())}</code>\n" +
               $"Balance After: <code>{Html(payment.BalanceAfter?.FormatCurrency())}</code>\n" +
               $"Payment URL: <code>{Html(payment.PaymentUrl)}</code>";
    }

    /// <summary>
    /// Converts globally configured XuiV3 panel settings into the <see cref="ServerInfo"/> used by admin operations.
    /// </summary>
    /// <returns>Configured XuiV3 panel descriptor.</returns>
    private ServerInfo BuildConfiguredPanelServerInfo()
    {
        if (string.IsNullOrWhiteSpace(_appConfig.XuiV3ApiBaseUrl))
            throw new InvalidOperationException("XuiV3ApiBaseUrl is not configured.");

        return new ServerInfo
        {
            ApiVersion = "v3",
            ApiToken = _appConfig.XuiV3ApiToken,
            Url = _appConfig.XuiV3ApiBaseUrl.TrimEnd('/'),
            RootPath = (_appConfig.XuiV3ApiRootPath ?? string.Empty).Trim('/'),
            SubLinkUrl = string.IsNullOrWhiteSpace(_appConfig.XuiV3SubLinkBaseUrl)
                ? null
                : _appConfig.XuiV3SubLinkBaseUrl.TrimEnd('/'),
            Name = "Configured V3 Panel"
        };
    }

    /// <summary>
    /// Loads the credential user used as the actor in activity logs.
    /// </summary>
    /// <param name="telegramUserId">Telegram user id of the admin actor.</param>
    /// <returns>Credential user row, or a minimal fallback row when the admin is not in credentials.db.</returns>
    private async Task<CredUser> GetActivityActorAsync(long telegramUserId)
    {
        return await _credentialsDbContext.GetUserStatusWithId(telegramUserId)
               ?? new CredUser
               {
                   TelegramUserId = telegramUserId,
                   ChatID = telegramUserId
               };
    }

    /// <summary>
    /// Queues an optional Gozargah mirror without changing the result of a completed admin panel operation.
    /// </summary>
    /// <param name="operation">Short operation label used only for diagnostics.</param>
    /// <param name="enqueue">Outbox enqueue/send delegate.</param>
    /// <returns>A task that completes after the best-effort enqueue attempt.</returns>
    private async Task QueueGozargahSyncBestEffortAsync(string operation, Func<Task> enqueue)
    {
        try
        {
            await enqueue();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Admin Gozargah sync enqueue failed after panel operation. operation={Operation}", operation);
        }
    }

    /// <summary>
    /// Resolves the Gozargah website owner for an XUI client without changing the panel owner id.
    /// </summary>
    /// <param name="client">Fresh panel client whose Telegram id is the buyer/technical owner.</param>
    /// <param name="metadata">Parsed panel metadata containing the creating bot id and buyer id.</param>
    /// <param name="cancellationToken">Token used when the persisted tenant registry must be consulted.</param>
    /// <returns>
    /// Tenant-aware ownership when the buyer id is valid; <c>null</c> when a tenant owner is missing or the client
    /// has no usable Telegram id.
    /// </returns>
    /// <remarks>
    /// A tenant account is registered on the website under the colleague that owns the storefront, while the buyer
    /// remains the panel <c>tguserid</c>. Missing tenant ownership is fail-closed so an account cannot be attributed
    /// to the wrong website user during admin renewal or historical repair.
    /// </remarks>
    private async Task<GozargahSyncOwnership> ResolveGozargahOwnershipAsync(
        XuiV3Client client,
        XuiV3ClientMetadata metadata,
        CancellationToken cancellationToken)
    {
        var buyerTelegramUserId = client?.TgId > 0
            ? client.TgId
            : metadata?.TelegramUserId ?? 0;
        if (buyerTelegramUserId <= 0)
            return null;

        var createdByBotId = metadata?.CreatedByBotId?.Trim();
        if (string.IsNullOrWhiteSpace(createdByBotId))
            return new GozargahSyncOwnership(buyerTelegramUserId, buyerTelegramUserId);

        var configuredBot = _botRegistry.Bots.FirstOrDefault(bot =>
            string.Equals(bot.Id, createdByBotId, StringComparison.OrdinalIgnoreCase));
        if (configuredBot?.Type == null ||
            !string.Equals(configuredBot.Type, BotInstanceTypes.Tenant, StringComparison.OrdinalIgnoreCase))
        {
            var persistedBot = await _workflow.ReadAsync(async db => await db.BotInstances
                .AsNoTracking()
                .FirstOrDefaultAsync(bot => bot.Id == createdByBotId, cancellationToken));
            if (persistedBot == null ||
                !string.Equals(persistedBot.Type, BotInstanceTypes.Tenant, StringComparison.OrdinalIgnoreCase))
            {
                if (createdByBotId.StartsWith("tenant-", StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogWarning(
                        "Cannot verify tenant bot ownership for Gozargah sync. tenantBotId={TenantBotId}, buyerTelegramUserId={BuyerTelegramUserId}, email={Email}",
                        createdByBotId,
                        buyerTelegramUserId,
                        client?.Email);
                    return null;
                }

                return new GozargahSyncOwnership(buyerTelegramUserId, buyerTelegramUserId);
            }

            if (persistedBot.OwnerTelegramUserId.GetValueOrDefault() <= 0)
            {
                _logger.LogWarning(
                    "Cannot resolve Gozargah owner for tenant client. tenantBotId={TenantBotId}, buyerTelegramUserId={BuyerTelegramUserId}, email={Email}",
                    createdByBotId,
                    buyerTelegramUserId,
                    client?.Email);
                return null;
            }

            return new GozargahSyncOwnership(
                persistedBot.OwnerTelegramUserId.Value,
                buyerTelegramUserId,
                persistedBot.Id);
        }

        if (configuredBot.OwnerTelegramUserId.GetValueOrDefault() <= 0)
        {
            _logger.LogWarning(
                "Cannot resolve Gozargah owner for configured tenant client. tenantBotId={TenantBotId}, buyerTelegramUserId={BuyerTelegramUserId}, email={Email}",
                configuredBot.Id,
                buyerTelegramUserId,
                client?.Email);
            return null;
        }

        return new GozargahSyncOwnership(
            configuredBot.OwnerTelegramUserId.Value,
            buyerTelegramUserId,
            configuredBot.Id);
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

    /// <summary>
    /// Formats traffic usage for admin account-info messages.
    /// </summary>
    /// <param name="client">
    /// XUI v3 client whose traffic may be present only in top-level fields or the raw <c>Extra</c> dictionary.
    /// </param>
    /// <returns>
    /// Human-readable traffic usage such as <c>1.25 GB / 10.00 GB</c> or <c>1.25 GB / unlimited</c>.
    /// </returns>
    /// <remarks>
    /// This method delegates to the null-safe traffic helpers so rendering admin account details remains stable
    /// for panel responses that omit <c>traffic</c>.
    /// </remarks>
    private static string FormatTraffic(XuiV3Client client)
    {
        var usedBytes = GetUsedBytes(client);
        var totalBytes = GetTotalBytes(client);
        if (totalBytes <= 0)
            return $"{usedBytes.ConvertBytesToGB():F2} GB / unlimited";

        return $"{usedBytes.ConvertBytesToGB():F2} GB / {totalBytes.ConvertBytesToGB():F2} GB";
    }

    /// <summary>
    /// Reads the client expiry timestamp without requiring the nested XUI traffic object.
    /// </summary>
    /// <param name="client">
    /// XUI v3 client returned by the panel. The value may be null, and <c>Traffic</c> may be absent.
    /// </param>
    /// <returns>
    /// Expiry timestamp in Unix milliseconds, <c>0</c> for unlimited/no expiry, or a negative first-use duration
    /// when the panel stores first-connection validity.
    /// </returns>
    /// <remarks>
    /// Lookup order is top-level <c>ExpiryTime</c>, nested <c>Traffic.ExpiryTime</c>, then
    /// <c>Extra["expiryTime"]</c>. The null guard is required because admin account status must not crash when
    /// 3x-ui returns <c>traffic: null</c>.
    /// </remarks>
    private static long GetExpiryTime(XuiV3Client client)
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

    private static string FormatExpiry(long expiryTime)
    {
        if (expiryTime < 0)
            return $"{FormatFirstUseDurationDays(expiryTime)} روز بعد از اولین اتصال";

        if (expiryTime == 0)
            return "نامحدود";

        return DateTimeOffset.FromUnixTimeMilliseconds(expiryTime)
            .UtcDateTime
            .AddMinutes(210)
            .ConvertToHijriShamsi();
    }

    private static int FormatFirstUseDurationDays(long expiryTime)
    {
        return Math.Max(1, (int)Math.Ceiling(Math.Abs(expiryTime) / (double)TimeSpan.FromDays(1).TotalMilliseconds));
    }

    private static long ReadLongExtra(XuiV3Client client, string key)
    {
        if (client?.Extra == null || !client.Extra.TryGetValue(key, out var token) || token == null)
            return 0;

        return token.Type == Newtonsoft.Json.Linq.JTokenType.Integer ||
               token.Type == Newtonsoft.Json.Linq.JTokenType.Float ||
               token.Type == Newtonsoft.Json.Linq.JTokenType.String
            ? token.ToObject<long>()
            : 0;
    }

    private static string Html(string value)
    {
        return System.Net.WebUtility.HtmlEncode(value ?? string.Empty);
    }

    private static string FormatDecimal(decimal value)
    {
        return value.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture);
    }
}
