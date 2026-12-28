using System.Text;
using Adminbot.Application.Access;
using Adminbot.Application.Conversations;
using AppRouting = Adminbot.Application.Routing;
using Adminbot.Domain;
using Adminbot.Domain.Access;
using Adminbot.Domain.Conversations;
using Adminbot.Domain.Routing;
using Adminbot.Telegram.Access;
using Adminbot.Telegram.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Requests.Abstractions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;
using Xunit;
using TelegramUser = Telegram.Bot.Types.User;

/// <summary>
/// Unit and real-SQLite integration coverage for Phase 6 routing, access control, emergency admin control plane,
/// durable queue fairness/recovery, and strictly scoped conversation resets (ADR-007, ADR-008, and risk R1).
/// </summary>
public sealed class RoutingAndConversationTests
{
    /// <summary>Verifies bot ownership parsing fails closed on unknown values while preserving legacy blank=Owned.</summary>
    [Fact]
    public void BotOwnershipKindParser_parses_known_values_and_rejects_unknown_non_empty_types()
    {
        Assert.True(BotOwnershipKindParser.TryParse("owned", out var owned) && owned == BotOwnershipKind.Owned);
        Assert.True(BotOwnershipKindParser.TryParse(" TENANT ", out var tenant) && tenant == BotOwnershipKind.Tenant);
        Assert.True(BotOwnershipKindParser.TryParse("Sales_Assistant", out var assistant) && assistant == BotOwnershipKind.SalesAssistant);
        Assert.False(BotOwnershipKindParser.TryParse("", out _));
        Assert.False(BotOwnershipKindParser.TryParse("unknown", out _));

        Assert.Equal(BotOwnershipKind.Owned, BotOwnershipKindParser.ResolveOrOwned(null));
        Assert.Equal(BotOwnershipKind.Owned, BotOwnershipKindParser.ResolveOrOwned("  "));
        Assert.Equal(BotOwnershipKind.Tenant, BotOwnershipKindParser.ResolveOrOwned("tenant"));
        Assert.Throws<ArgumentException>(() => BotOwnershipKindParser.ResolveOrOwned("rogue"));
    }

    /// <summary>Verifies global super-admin, customer block, emergency control, phone verification, and stale TBM owner checks.</summary>
    [Fact]
    public void TelegramAccessPolicy_enforces_fail_closed_authority_boundaries()
    {
        long[] admins = [1001L, 2002L];

        Assert.True(TelegramAccessPolicy.IsGlobalSuperAdmin(1001L, admins));
        Assert.False(TelegramAccessPolicy.IsGlobalSuperAdmin(9999L, admins));
        Assert.False(TelegramAccessPolicy.IsGlobalSuperAdmin(0L, admins));
        Assert.False(TelegramAccessPolicy.IsGlobalSuperAdmin(-5L, admins));
        Assert.False(TelegramAccessPolicy.IsGlobalSuperAdmin(1001L, null));

        // Blocked regular customers fail closed; configured super-admins are never locked out by a customer block flag.
        Assert.True(TelegramAccessPolicy.IsGloballyBlocked(isSuperAdmin: false, isProfileBlocked: true));
        Assert.False(TelegramAccessPolicy.IsGloballyBlocked(isSuperAdmin: true, isProfileBlocked: true));
        Assert.False(TelegramAccessPolicy.IsGloballyBlocked(isSuperAdmin: false, isProfileBlocked: false));

        // Emergency inbox control requires private chat + exact default owned bot + explicit global super-admin.
        Assert.True(TelegramAccessPolicy.CanAccessEmergencyInboxControl("main-bot", "main-bot", BotOwnershipKind.Owned, 1001L, true, admins));
        Assert.False(TelegramAccessPolicy.CanAccessEmergencyInboxControl("main-bot", "main-bot", BotOwnershipKind.Owned, 1001L, false, admins));
        Assert.False(TelegramAccessPolicy.CanAccessEmergencyInboxControl("tenant-1", "main-bot", BotOwnershipKind.Owned, 1001L, true, admins));
        Assert.False(TelegramAccessPolicy.CanAccessEmergencyInboxControl("tenant-1", "tenant-1", BotOwnershipKind.Tenant, 1001L, true, admins));
        Assert.False(TelegramAccessPolicy.CanAccessEmergencyInboxControl("", "main-bot", BotOwnershipKind.Owned, 1001L, true, admins));
        Assert.False(TelegramAccessPolicy.CanAccessEmergencyInboxControl("main-bot", "", BotOwnershipKind.Owned, 1001L, true, admins));
        Assert.False(TelegramAccessPolicy.CanAccessEmergencyInboxControl("main-bot", "main-bot", BotOwnershipKind.Owned, 5555L, true, admins));

        // Owned super-admin panel and private controls never admit tenant bots or mismatched chats.
        Assert.True(TelegramAccessPolicy.CanAccessOwnedSuperAdminPanel(BotOwnershipKind.Owned, 1001L, admins));
        Assert.False(TelegramAccessPolicy.CanAccessOwnedSuperAdminPanel(BotOwnershipKind.Tenant, 1001L, admins));
        Assert.True(TelegramAccessPolicy.CanAccessPrivateOwnedSuperAdminControl(BotOwnershipKind.Owned, true, 1001L, 1001L, admins));
        Assert.False(TelegramAccessPolicy.CanAccessPrivateOwnedSuperAdminControl(BotOwnershipKind.Owned, true, 9999L, 1001L, admins));
        Assert.False(TelegramAccessPolicy.CanAccessPrivateOwnedSuperAdminControl(BotOwnershipKind.Owned, false, 1001L, 1001L, admins));

        Assert.True(TelegramAccessPolicy.NeedsOwnedPhoneVerification(true, null));
        Assert.True(TelegramAccessPolicy.NeedsOwnedPhoneVerification(true, "   "));
        Assert.False(TelegramAccessPolicy.NeedsOwnedPhoneVerification(true, "+989123456789"));
        Assert.False(TelegramAccessPolicy.NeedsOwnedPhoneVerification(false, null));

        // Risk R1: stale revision, wrong store number, or wrong owner never authorizes storefront owner mutations.
        Assert.True(TelegramAccessPolicy.IsStorefrontOwnerCallbackAuthorized(77L, 77L, 2, 2, 12345L, 12345L, requireExactRevision: true));
        Assert.False(TelegramAccessPolicy.IsStorefrontOwnerCallbackAuthorized(77L, 77L, 2, 2, 12345L, 99999L, requireExactRevision: true));
        Assert.True(TelegramAccessPolicy.IsStorefrontOwnerCallbackAuthorized(77L, 77L, 2, 2, 12345L, 99999L, requireExactRevision: false));
        Assert.False(TelegramAccessPolicy.IsStorefrontOwnerCallbackAuthorized(88L, 77L, 2, 2, 12345L, 12345L, requireExactRevision: true));
        Assert.False(TelegramAccessPolicy.IsStorefrontOwnerCallbackAuthorized(77L, 77L, 2, 1, 12345L, 12345L, requireExactRevision: true));
        Assert.False(TelegramAccessPolicy.IsStorefrontOwnerCallbackAuthorized(0L, 0L, 2, 2, 12345L, 12345L, requireExactRevision: true));
        Assert.False(TelegramAccessPolicy.IsStorefrontOwnerCallbackAuthorized(77L, 77L, null, 2, 12345L, 12345L, requireExactRevision: true));
    }

    /// <summary>Verifies Iranian mobile normalization accepts Persian/Arabic digits and rejects foreign/landline numbers.</summary>
    [Fact]
    public void IranianPhoneNumber_normalizes_iranian_mobiles_and_rejects_foreign_numbers()
    {
        Assert.True(IranianPhoneNumber.TryNormalize("09123456789", out var p1) && p1 == "+989123456789");
        Assert.True(IranianPhoneNumber.TryNormalize("+98 (912) 345-67.89", out var p2) && p2 == "+989123456789");
        Assert.True(IranianPhoneNumber.TryNormalize("0098 912 345 6789", out var p3) && p3 == "+989123456789");
        Assert.True(IranianPhoneNumber.TryNormalize("989123456789", out var p4) && p4 == "+989123456789");
        Assert.True(IranianPhoneNumber.TryNormalize("۰۹۱۲۳۴۵۶۷۸۹", out var p5) && p5 == "+989123456789");
        Assert.True(IranianPhoneNumber.TryNormalize("٠٩١٢٣٤٥٦٧٨٩", out var p6) && p6 == "+989123456789");

        Assert.False(IranianPhoneNumber.TryNormalize(null, out _));
        Assert.False(IranianPhoneNumber.TryNormalize("+14155551234", out _));
        Assert.False(IranianPhoneNumber.TryNormalize("02188776655", out _));
        Assert.False(IranianPhoneNumber.TryNormalize("9123456789", out _));
        Assert.False(IranianPhoneNumber.TryNormalize("0912345abc", out _));
        Assert.False(IranianPhoneNumber.TryNormalize("0912345", out _));
    }

    /// <summary>
    /// Verifies ADR-008 composite keying, partial-update null preservation, store-switch draft cancellation,
    /// transient clear preservation of long-lived fields, and readiness predicates.
    /// </summary>
    [Fact]
    public void ConversationStateTransition_preserves_long_lived_fields_and_cancels_drafts_on_store_switch()
    {
        var userKey = ConversationKey.Create("  vpnetiranbot  ", 42L);
        Assert.Equal("vpnetiranbot", userKey.BotId);
        Assert.True(userKey.IsUserConversation);
        Assert.Equal("vpnetiranbot:42", userKey.ToStorageKey());

        var fallbackKey = ConversationKey.Create("", 0L, "vpnetiranbot");
        Assert.False(fallbackKey.IsUserConversation);
        Assert.Equal("vpnetiranbot:0", fallbackKey.ToStorageKey());

        Assert.Throws<ArgumentException>(() => ConversationKey.Create(" ", 42L));
        Assert.Throws<ArgumentOutOfRangeException>(() => ConversationKey.Create("bot", -1L));

        var trialTime = new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc);
        var initial = new ConversationStateSnapshot
        {
            OwnerStoreId = "store-a",
            OwnerDiscountDraftJson = "{\"code\":\"SAVE10\"}",
            OwnerPricingDraftJson = "{\"mode\":\"manual\"}",
            RenewalDiscountSelectionJson = "{\"code\":\"REN10\"}",
            PurchaseDiscountQuoteId = 77,
            SelectedCountry = "normal",
            SelectedPeriod = "m1",
            Type = "v3",
            Flow = "purchase",
            LastStep = "confirm",
            TotalGb = "30",
            ConfigLink = "acc@example",
            SubLink = "https://sub.example/1",
            Email = "acc@example",
            ConfigPrice = "120000",
            PaymentMethod = "wallet",
            RenewTargetUuid = "uuid-1",
            RenewalSessionId = "rs-1",
            PurchaseSessionId = "ps-1",
            RenewalServiceResolutionMode = "metadata",
            PendingAccountCount = 2,
            PendingUserComment = "note",
            AccountCounter = 5,
            LastFreeAcc = trialTime,
            LastFreeNationalAcc = trialTime.AddDays(1),
            LastFreeNormalAcc = trialTime.AddDays(2),
            PendingReceiptOrderDbId = 909
        };

        // Null fields preserve existing values; switching store cancels both owner drafts even if supplied in partial.
        var switched = ConversationStateTransition.ApplyPartial(initial, new ConversationStateSnapshot
        {
            OwnerStoreId = "store-b",
            OwnerDiscountDraftJson = "{\"code\":\"FORGED\"}",
            OwnerPricingDraftJson = "{\"mode\":\"FORGED\"}",
            LastStep = "panel",
            AccountCounter = 3, // Lower counter must not overwrite higher monotonic counter.
            PendingReceiptOrderDbId = 1 // Partial update must never touch PendingReceiptOrderDbId.
        });

        Assert.Equal("store-b", switched.OwnerStoreId);
        Assert.Null(switched.OwnerDiscountDraftJson);
        Assert.Null(switched.OwnerPricingDraftJson);
        Assert.Equal("panel", switched.LastStep);
        Assert.Equal("normal", switched.SelectedCountry);
        Assert.Equal(5, switched.AccountCounter);
        Assert.Equal(77, switched.PurchaseDiscountQuoteId);
        Assert.Equal(909, switched.PendingReceiptOrderDbId);

        // Same-store partial update can install drafts and increment counters.
        var editedSameStore = ConversationStateTransition.ApplyPartial(switched, new ConversationStateSnapshot
        {
            OwnerStoreId = "store-b",
            OwnerDiscountDraftJson = "{\"code\":\"B10\"}",
            OwnerPricingDraftJson = "{\"mode\":\"percent\"}",
            AccountCounter = 6,
            PendingAccountCount = 4
        });
        Assert.Equal("{\"code\":\"B10\"}", editedSameStore.OwnerDiscountDraftJson);
        Assert.Equal("{\"mode\":\"percent\"}", editedSameStore.OwnerPricingDraftJson);
        Assert.Equal(6, editedSameStore.AccountCounter);
        Assert.Equal(4, editedSameStore.PendingAccountCount);

        // Clearing transient state wipes all temporary selections/locks/drafts while keeping long-lived facts.
        var cleared = ConversationStateTransition.ClearTransient(editedSameStore);
        Assert.Equal("", cleared.OwnerStoreId);
        Assert.Null(cleared.OwnerDiscountDraftJson);
        Assert.Null(cleared.OwnerPricingDraftJson);
        Assert.Null(cleared.RenewalDiscountSelectionJson);
        Assert.Null(cleared.PurchaseDiscountQuoteId);
        Assert.Equal("", cleared.LastStep);
        Assert.Equal("", cleared.Flow);
        Assert.Equal("", cleared.RenewTargetUuid);
        Assert.Equal("", cleared.RenewalSessionId);
        Assert.Equal("", cleared.PurchaseSessionId);
        Assert.Equal("0", cleared.ConfigPrice);
        Assert.Equal("credit", cleared.PaymentMethod);
        Assert.Equal(0, cleared.PendingAccountCount);
        Assert.Equal(6, cleared.AccountCounter);
        Assert.Equal(trialTime, cleared.LastFreeAcc);
        Assert.Equal(trialTime.AddDays(1), cleared.LastFreeNationalAcc);
        Assert.Equal(trialTime.AddDays(2), cleared.LastFreeNormalAcc);
        Assert.Equal(909, cleared.PendingReceiptOrderDbId);

        // Readiness checks distinguish realityv6 from metered traffic requirements.
        Assert.True(ConversationStateTransition.IsReadyToCreate(initial));
        Assert.True(ConversationStateTransition.IsReadyToUpdate(initial));
        Assert.True(ConversationStateTransition.IsReadyToCreate(new ConversationStateSnapshot
        {
            LastStep = "s", SelectedCountry = "c", SelectedPeriod = "1m", Type = "realityv6", TotalGb = ""
        }));
        Assert.False(ConversationStateTransition.IsReadyToCreate(new ConversationStateSnapshot
        {
            LastStep = "s", SelectedCountry = "c", SelectedPeriod = "1m", Type = "tunnel", TotalGb = ""
        }));
        Assert.False(ConversationStateTransition.IsReadyToUpdate(null));
    }

    /// <summary>Verifies bounded queue limit validation, terminal status classification, and round-robin bot/user fairness.</summary>
    [Fact]
    public void Queue_policy_validates_bounds_classifies_terminal_outcomes_and_rotates_fairly()
    {
        new TelegramQueueLimits(1, 1, 1).Validate();
        new TelegramQueueLimits(256, 100000, 600).Validate();

        Assert.Throws<ArgumentOutOfRangeException>(() => new TelegramQueueLimits(0, 100, 10).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new TelegramQueueLimits(257, 100, 10).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new TelegramQueueLimits(4, 0, 10).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new TelegramQueueLimits(4, 100001, 10).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new TelegramQueueLimits(4, 100, 0).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new TelegramQueueLimits(4, 100, 601).Validate());

        Assert.Equal(TelegramInboxStatuses.Completed, TelegramInboxTerminalPolicy.ClassifyStatus(null));
        Assert.Equal(TelegramInboxStatuses.CompletedWithReview, TelegramInboxTerminalPolicy.ClassifyStatus(TelegramInboxTerminalPolicy.CreationRequiresReview));
        Assert.Equal(TelegramInboxStatuses.CompletedWithReview, TelegramInboxTerminalPolicy.ClassifyStatus(TelegramInboxTerminalPolicy.ProcessInterrupted));
        Assert.Equal(TelegramInboxStatuses.CompletedWithReview, TelegramInboxTerminalPolicy.ClassifyStatus(TelegramInboxTerminalPolicy.ExecutionCancelled));
        Assert.Equal(TelegramInboxStatuses.CompletedWithError, TelegramInboxTerminalPolicy.ClassifyStatus("execution_failed"));

        var cursors = new Dictionary<string, long>(StringComparer.Ordinal) { ["idle-bot"] = 99L };
        var eligible = new List<TelegramLaneHead>
        {
            new(1, "bot-a", 10),
            new(2, "bot-a", 20),
            new(3, "bot-b", 5),
            new(4, "bot-b", 15)
        };

        TelegramLaneFairScheduler.PruneIdleCursors(eligible, cursors);
        Assert.False(cursors.ContainsKey("idle-bot"));

        string? lastBot = null;
        var order = new List<long>();
        while (eligible.Count > 0)
        {
            var next = TelegramLaneFairScheduler.SelectNext(eligible, lastBot, cursors);
            lastBot = next.BotId;
            eligible.Remove(next);
            order.Add(next.Sequence);
        }

        // Alternates bot-a (user 10) -> bot-b (user 5) -> bot-a (user 20) -> bot-b (user 15).
        Assert.Equal(new long[] { 1, 3, 2, 4 }, order);
        Assert.Throws<InvalidOperationException>(() => TelegramLaneFairScheduler.SelectNext([], null, cursors));
    }

    /// <summary>Verifies navigation/payment-return parsing, emergency command parsing, TBM envelope expiry, and membership cache.</summary>
    [Fact]
    public void Application_routing_and_access_policies_enforce_bot_scoping_and_freshness()
    {
        // /start accepts mentions matching current bot and payloads; /refresh is owned-only and payload-free.
        Assert.True(AppRouting.TelegramNavigationCommandParser.TryParse(" /start@ShopBot ref_ab12 ", "ShopBot", false, out var startCmd));
        Assert.Equal(AppRouting.TelegramNavigationCommandKind.Start, startCmd.Kind);
        Assert.Equal("ref_ab12", startCmd.Payload);
        Assert.True(AppRouting.TelegramNavigationCommandParser.TryParse("/start=payment_success", "ShopBot", false, out var eqStart));
        Assert.True(eqStart.HasPayloadToken("payment_success"));
        Assert.False(AppRouting.TelegramNavigationCommandParser.TryParse("/start=a b", "ShopBot", false, out _));
        Assert.False(AppRouting.TelegramNavigationCommandParser.TryParse("/start@OtherBot", "ShopBot", true, out _));
        Assert.False(AppRouting.TelegramNavigationCommandParser.TryParse("/start@", "ShopBot", true, out _));
        Assert.True(AppRouting.TelegramNavigationCommandParser.TryParse("/refresh@ShopBot", "@ShopBot", allowRefresh: true, out var refreshCmd));
        Assert.Equal(AppRouting.TelegramNavigationCommandKind.Refresh, refreshCmd.Kind);
        Assert.False(refreshCmd.HasPayloadToken("payment_success"));
        Assert.False(AppRouting.TelegramNavigationCommandParser.TryParse("/refresh payload", "ShopBot", allowRefresh: true, out _));
        Assert.False(AppRouting.TelegramNavigationCommandParser.TryParse("/refresh", "ShopBot", allowRefresh: false, out _));

        // Payment return requires exact token boundaries.
        Assert.True(AppRouting.TelegramNavigationCommandParser.TryParsePaymentReturn("payment_success", "ShopBot", out var ok1) && ok1);
        Assert.True(AppRouting.TelegramNavigationCommandParser.TryParsePaymentReturn("payment_cancel", "ShopBot", out var ok2) && !ok2);
        Assert.True(AppRouting.TelegramNavigationCommandParser.TryParsePaymentReturn("/start@ShopBot payment_success extra", "ShopBot", out var ok3) && ok3);
        Assert.True(AppRouting.TelegramNavigationCommandParser.TryParsePaymentReturn("/start payment_cancel", "ShopBot", out var ok4) && !ok4);
        Assert.False(AppRouting.TelegramNavigationCommandParser.TryParsePaymentReturn("/start payment_success_fake", "ShopBot", out _));
        Assert.False(AppRouting.TelegramNavigationCommandParser.TryParsePaymentReturn("/start@OtherBot payment_success", "ShopBot", out _));

        // Pre-access reset decision: /refresh resets owned only; /start resets both; foreign mentions reset neither.
        Assert.True(ConversationResetCoordinator.EvaluatePreAccessReset(BotOwnershipKind.Owned, "/refresh", "OwnedBot").ShouldResetConversation);
        Assert.False(ConversationResetCoordinator.EvaluatePreAccessReset(BotOwnershipKind.Tenant, "/refresh", "TenantBot").ShouldResetConversation);
        Assert.True(ConversationResetCoordinator.EvaluatePreAccessReset(BotOwnershipKind.Tenant, "/start", "TenantBot").ShouldResetConversation);
        Assert.True(ConversationResetCoordinator.EvaluatePreAccessReset(BotOwnershipKind.Owned, "payment_success", "OwnedBot").ShouldResetConversation);
        Assert.False(ConversationResetCoordinator.EvaluatePreAccessReset(BotOwnershipKind.Tenant, "payment_success", "TenantBot").ShouldResetConversation);
        Assert.False(ConversationResetCoordinator.EvaluatePreAccessReset(BotOwnershipKind.Owned, "/start@ForeignBot", "OwnedBot").ShouldResetConversation);

        // Emergency inbox command parser and review-N ticket validation.
        Assert.True(AppRouting.TelegramEmergencyCommandParser.TryParseInboxCommand("/inbox_uncertain@MainBot page 5", out var e1) &&
                    e1.Kind == AppRouting.TelegramEmergencyInboxCommandKind.InboxUncertain && e1.Tokens.Length == 3);
        Assert.True(AppRouting.TelegramEmergencyCommandParser.TryParseInboxCommand("/inbox_resolve 12 review-7", out var e2) &&
                    e2.Kind == AppRouting.TelegramEmergencyInboxCommandKind.InboxResolve);
        Assert.True(AppRouting.TelegramEmergencyCommandParser.TryParseInboxCommand("/inbox_reconcile 12", out var e3) &&
                    e3.Kind == AppRouting.TelegramEmergencyInboxCommandKind.InboxReconcile);
        Assert.True(AppRouting.TelegramEmergencyCommandParser.TryParseInboxCommand("/inbox_reject_creation 12 review-7", out var e4) &&
                    e4.Kind == AppRouting.TelegramEmergencyInboxCommandKind.InboxRejectCreation);
        Assert.True(AppRouting.TelegramEmergencyCommandParser.TryParseInboxCommand("/inbox_retry_tenant_order 12 review-7", out var e5) &&
                    e5.Kind == AppRouting.TelegramEmergencyInboxCommandKind.InboxRetryTenantOrder);
        Assert.False(AppRouting.TelegramEmergencyCommandParser.TryParseInboxCommand("/start", out _));
        Assert.True(AppRouting.TelegramEmergencyCommandParser.IsValidReviewReference("review-1"));
        Assert.True(AppRouting.TelegramEmergencyCommandParser.IsValidReviewReference("review-123456789012"));
        Assert.False(AppRouting.TelegramEmergencyCommandParser.IsValidReviewReference("review-1234567890123"));
        Assert.False(AppRouting.TelegramEmergencyCommandParser.IsValidReviewReference("review-abc"));
        Assert.False(AppRouting.TelegramEmergencyCommandParser.IsValidReviewReference(null));

        // TBM owner callback envelope enforces 64-byte UTF-8 limit and 10-minute expiry window.
        var issuedAt = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        var rev = new DateTime(2026, 12, 1, 11, 0, 0, DateTimeKind.Utc).Ticks;
        var encodedSetting = AppRouting.TenantOwnerCallbackEnvelope.Encode(3, rev, "TBM:set-setting:join:1", issuedAt);
        var encodedEnable = AppRouting.TenantOwnerCallbackEnvelope.Encode(3, rev, "set-enabled:0", issuedAt);
        var encodedBroadcast = AppRouting.TenantOwnerCallbackEnvelope.Encode(3, rev, "broadcast-send:9", issuedAt);

        Assert.True(Encoding.UTF8.GetByteCount(encodedSetting) <= 64);
        Assert.True(AppRouting.TenantOwnerCallbackEnvelope.TryDecode(encodedSetting, out var decSetting, issuedAt.AddSeconds(120)));
        Assert.Equal(3, decSetting.StoreNumber);
        Assert.Equal(rev, decSetting.RevisionTicks);
        Assert.StartsWith("set-setting:join:1:", decSetting.Action, StringComparison.Ordinal);

        Assert.True(AppRouting.TenantOwnerCallbackEnvelope.TryDecode(encodedEnable, out var decEnable, issuedAt));
        Assert.StartsWith("set-enabled:0:", decEnable.Action, StringComparison.Ordinal);

        Assert.True(AppRouting.TenantOwnerCallbackEnvelope.TryDecode(encodedBroadcast, out var decBroadcast, issuedAt));
        Assert.Equal("broadcast-send:9", decBroadcast.Action);

        // Stale (>600s) and future-dated (<-60s) envelopes fail closed.
        Assert.False(AppRouting.TenantOwnerCallbackEnvelope.TryDecode(encodedSetting, out _, issuedAt.AddSeconds(601)));
        Assert.False(AppRouting.TenantOwnerCallbackEnvelope.TryDecode(encodedSetting, out _, issuedAt.AddSeconds(-61)));
        Assert.False(AppRouting.TenantOwnerCallbackEnvelope.TryDecode("TBM:panel", out _, issuedAt));
        Assert.Throws<ArgumentException>(() => AppRouting.TenantOwnerCallbackEnvelope.Encode(0, rev, "panel", issuedAt));
        Assert.Throws<ArgumentException>(() => AppRouting.TenantOwnerCallbackEnvelope.Encode(1, rev, new string('x', 70), issuedAt));

        // Mandatory-join positive-only cache isolates bots/users/channels and expires after 30s.
        var cache = new MandatoryJoinMembershipCache();
        cache.RememberPositiveAt("bot-a", 10L, ["@ChanB", "@chana", " "], nowTicks: 1000L);
        Assert.Equal(1, cache.Count);
        Assert.True(cache.TryGetPositiveAt("bot-a", 10L, ["@CHANA", "@chanb"], nowTicks: 30999L));
        Assert.False(cache.TryGetPositiveAt("bot-b", 10L, ["@chana", "@chanb"], nowTicks: 2000L));
        Assert.False(cache.TryGetPositiveAt("bot-a", 11L, ["@chana", "@chanb"], nowTicks: 2000L));
        Assert.False(cache.TryGetPositiveAt("bot-a", 10L, ["@chana"], nowTicks: 2000L));
        Assert.False(cache.TryGetPositiveAt("bot-a", 10L, ["@chana", "@chanb"], nowTicks: 31000L));
        Assert.Equal(0, cache.Count);
        cache.RememberPositiveAt("", 10L, ["@a"], nowTicks: 1000L);
        cache.RememberPositiveAt("bot-a", 0L, ["@a"], nowTicks: 1000L);
        cache.RememberPositiveAt("bot-a", 10L, [], nowTicks: 1000L);
        Assert.Equal(0, cache.Count);
    }

    /// <summary>Verifies Telegram admission, actor extraction, error classification, callback routing, coalescing, and contact validation.</summary>
    [Fact]
    public void Telegram_routing_adapters_preserve_admission_actor_error_callback_coalescing_and_contact_contracts()
    {
        // Admission admits only Message and CallbackQuery and returns a fresh AllowedUpdates array.
        var allowed1 = TelegramUpdateAdmission.AllowedUpdates;
        allowed1[0] = UpdateType.ChannelPost;
        Assert.Equal(new[] { UpdateType.Message, UpdateType.CallbackQuery }, TelegramUpdateAdmission.AllowedUpdates);
        Assert.True(TelegramUpdateAdmission.RequiresHandling(new Update { Message = new Message() }));
        Assert.True(TelegramUpdateAdmission.RequiresHandling(new Update { CallbackQuery = new CallbackQuery() }));
        Assert.False(TelegramUpdateAdmission.RequiresHandling(new Update { ChannelPost = new Message() }));
        Assert.False(TelegramUpdateAdmission.RequiresHandling(null));

        // Actor resolution separates real senders from anonymous/channel SenderChat fallback lane 0.
        Assert.Equal(500L, TelegramUpdateActorResolver.ResolveInboxLaneUserId(new Update
        {
            Message = new Message { From = new TelegramUser { Id = 500L } }
        }));
        Assert.Equal(0L, TelegramUpdateActorResolver.ResolveInboxLaneUserId(new Update
        {
            Message = new Message { From = new TelegramUser { Id = 1087968824L }, SenderChat = new Chat { Id = -1001L } }
        }));
        Assert.Equal(777L, TelegramUpdateActorResolver.ResolveInboxLaneUserId(new Update
        {
            CallbackQuery = new CallbackQuery { From = new TelegramUser { Id = 777L } }
        }));
        Assert.Equal(777L, TelegramUpdateActorResolver.ResolveInteractionActorId(new Update
        {
            CallbackQuery = new CallbackQuery { From = new TelegramUser { Id = 777L } }
        }));
        Assert.Null(TelegramUpdateActorResolver.ResolveInteractionActorId(null));

        // Delivery error classification maps Telegram API errors into closed payload-free codes.
        Assert.Equal("telegram_api_unknown", TelegramDeliveryErrorClassifier.ClassifyApiFailure(null));
        Assert.Equal("telegram_api_429", TelegramDeliveryErrorClassifier.ClassifyApiFailure(new ApiRequestException("Too Many Requests", 429)));
        Assert.Equal("telegram_api_5xx", TelegramDeliveryErrorClassifier.ClassifyApiFailure(new ApiRequestException("Bad Gateway", 502)));
        Assert.Equal("telegram_bot_blocked_by_user", TelegramDeliveryErrorClassifier.ClassifyApiFailure(new ApiRequestException("Forbidden: bot was blocked by the user", 403)));
        Assert.Equal("telegram_user_deactivated", TelegramDeliveryErrorClassifier.ClassifyApiFailure(new ApiRequestException("Forbidden: user is deactivated", 403)));
        Assert.Equal("telegram_chat_not_found", TelegramDeliveryErrorClassifier.ClassifyApiFailure(new ApiRequestException("Bad Request: chat not found", 400)));
        Assert.Equal("telegram_forbidden", TelegramDeliveryErrorClassifier.ClassifyApiFailure(new ApiRequestException("Forbidden: kicked", 403)));
        Assert.Equal("telegram_api_400_other", TelegramDeliveryErrorClassifier.ClassifyApiFailure(new ApiRequestException("Bad Request: something", 400)));
        Assert.Equal("telegram_api_401", TelegramDeliveryErrorClassifier.ClassifyApiFailure(new ApiRequestException("Unauthorized", 401)));
        Assert.Equal("telegram_message_not_modified", TelegramDeliveryErrorClassifier.ClassifySchedulerApiFailure(new ApiRequestException("Bad Request: message is not modified", 400)));
        Assert.True(TelegramDeliveryErrorClassifier.IsEditTargetMissing(400, "Bad Request: message to edit not found"));
        Assert.True(TelegramDeliveryErrorClassifier.IsHarmlessStaleCallback(new ApiRequestException("Bad Request: query is too old", 400)));
        Assert.True(TelegramDeliveryErrorClassifier.IsHarmlessStaleCallback(new ApiRequestException("Bad Request: query ID is invalid", 400)));
        Assert.True(TelegramDeliveryErrorClassifier.IsHarmlessStaleCallback(new ApiRequestException("Bad Request: response timeout expired", 400)));
        Assert.False(TelegramDeliveryErrorClassifier.IsHarmlessStaleCallback(new ApiRequestException("Forbidden", 403)));

        // Callback classification separates repeatable navigation from stateful/financial actions.
        var navGuide = TelegramCallbackRouter.Classify("owned:tutorial:guide:android");
        Assert.Equal(TelegramCallbackFamily.ConnectionGuide, navGuide.Family);
        Assert.True(navGuide.IsRepeatableNavigation);
        Assert.False(navGuide.RequiresAuthorityRevalidation);

        var navDownload = TelegramCallbackRouter.Classify("APPDL:menu");
        Assert.Equal(TelegramCallbackFamily.ClientDownloadNavigation, navDownload.Family);
        Assert.True(navDownload.IsRepeatableNavigation);

        var navPreview = TelegramCallbackRouter.Classify("PUI:preview");
        Assert.Equal(TelegramCallbackFamily.PremiumUiPreview, navPreview.Family);
        Assert.True(navPreview.IsRepeatableNavigation);

        var financialTenant = TelegramCallbackRouter.Classify("TN:PAYHP:123");
        Assert.Equal(TelegramCallbackFamily.TenantCustomer, financialTenant.Family);
        Assert.False(financialTenant.IsRepeatableNavigation);
        Assert.True(financialTenant.RequiresAuthorityRevalidation);

        var financialOwned = TelegramCallbackRouter.Classify("x3:ok");
        Assert.Equal(TelegramCallbackFamily.XuiV3, financialOwned.Family);
        Assert.True(financialOwned.RequiresAuthorityRevalidation);

        var ownerAction = TelegramCallbackRouter.Classify("TBM:1:A:B:panel");
        Assert.Equal(TelegramCallbackFamily.TenantOwner, ownerAction.Family);
        Assert.True(ownerAction.RequiresAuthorityRevalidation);

        var paymentVerify = TelegramCallbackRouter.Classify("hpchk_42");
        Assert.Equal(TelegramCallbackFamily.PaymentVerification, paymentVerify.Family);
        Assert.True(paymentVerify.RequiresAuthorityRevalidation);

        Assert.Equal(TelegramCallbackFamily.Unknown, TelegramCallbackRouter.Classify(new string('a', 65)).Family);
        Assert.True(TelegramCallbackRouter.IsTenantRenewCallbackAction("aren"));
        Assert.True(TelegramCallbackRouter.IsTenantRenewCallbackAction("asren"));
        Assert.True(TelegramCallbackRouter.IsTenantRenewCallbackAction("auren"));
        Assert.True(TelegramCallbackRouter.IsTenantRenewCallbackAction("rgo"));
        Assert.False(TelegramCallbackRouter.IsTenantRenewCallbackAction("ok"));
        Assert.True(TelegramCallbackRouter.IsOwnedEntryMenuAction("عضو شدم!"));
        Assert.True(TelegramCallbackRouter.IsOwnedEntryMenuAction("🏠منو"));
        Assert.False(TelegramCallbackRouter.IsOwnedEntryMenuAction("خرید اکانت"));

        // Renewal selector coalescing suppresses only in-flight bursts for identical x3:aren/asren clicks.
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 1, 12, 0, 10, TimeSpan.Zero));
        var coalescer = new RenewalSelectorCoalescer(clock);
        var laneKey = new ConversationKey("vpnetiranbot", 55L);
        var first = BuildSelectorUpdate(1, laneKey, 55L, 100L, 10, "x3:aren:77:0", new DateTime(2026, 12, 1, 12, 0, 5, DateTimeKind.Utc));
        var burstRepeat = BuildSelectorUpdate(2, laneKey, 55L, 100L, 10, "x3:aren:77:0", new DateTime(2026, 12, 1, 12, 0, 8, DateTimeKind.Utc));
        var deliberateLater = BuildSelectorUpdate(3, laneKey, 55L, 100L, 10, "x3:aren:77:0", new DateTime(2026, 12, 1, 12, 0, 12, DateTimeKind.Utc));
        var paymentAction = BuildSelectorUpdate(4, laneKey, 55L, 100L, 10, "x3:ok", new DateTime(2026, 12, 1, 12, 0, 9, DateTimeKind.Utc));

        Assert.False(coalescer.ShouldCoalesce(first));
        coalescer.RecordSuccess(first);
        Assert.True(coalescer.ShouldCoalesce(burstRepeat));
        Assert.False(coalescer.ShouldCoalesce(deliberateLater)); // Accepted after completion -> runs normally and clears state.
        coalescer.RecordSuccess(first);
        Assert.False(coalescer.ShouldCoalesce(paymentAction)); // Financial callback is never coalesced and invalidates burst.

        // Phone contact validator verifies ownership and exact Persian rejection copy.
        var validContact = TelegramPhoneContactValidator.Validate(
            new Message { From = new TelegramUser { Id = 10L }, Contact = new Contact { UserId = 10L, PhoneNumber = "۰۹۱۲۳۴۵۶۷۸۹" } },
            "@support",
            new ReplyKeyboardMarkup("🏠منو"));
        Assert.Equal(PhoneContactValidationStatus.Valid, validContact.Status);
        Assert.Equal("+989123456789", validContact.NormalizedPhoneNumber);
        Assert.Null(validContact.RejectionMessage);

        var mismatchedContact = TelegramPhoneContactValidator.Validate(
            new Message { From = new TelegramUser { Id = 10L }, Contact = new Contact { UserId = 20L, PhoneNumber = "09123456789" } },
            "@support",
            new ReplyKeyboardMarkup("🏠منو"));
        Assert.Equal(PhoneContactValidationStatus.OwnerMismatch, mismatchedContact.Status);
        Assert.Contains("متعلق به همین حساب تلگرام باشد", mismatchedContact.RejectionMessage!.Text);
        Assert.IsType<ReplyKeyboardMarkup>(mismatchedContact.RejectionMessage.ReplyMarkup);

        var foreignContact = TelegramPhoneContactValidator.Validate(
            new Message { From = new TelegramUser { Id = 10L }, Contact = new Contact { UserId = 10L, PhoneNumber = "+14155551234" } },
            "<a href=\"https://t.me/help\">@help</a>",
            new ReplyKeyboardMarkup("🏠منو"));
        Assert.Equal(PhoneContactValidationStatus.NonIranianNumber, foreignContact.Status);
        Assert.Equal(ParseMode.Html, foreignContact.RejectionMessage!.ParseMode);
        Assert.Contains("شماره‌های غیرایرانی به‌صورت خودکار تأیید نمی‌شوند", foreignContact.RejectionMessage.Text);
        Assert.Contains("@help", foreignContact.RejectionMessage.Text);
    }

    /// <summary>
    /// Regression test (ADR-008): verifies that /refresh clears only the active owned bot conversation while leaving
    /// tenant conversations, disposable sessions of other bots, trial timestamps, counters, and PendingReceiptOrderDbId
    /// untouched, and that /refresh in a tenant bot or /start@OtherBot never resets active state.
    /// </summary>
    /// <returns>Completes after reset scopes and the surviving durable records have been checked in both bots.</returns>
    [Fact]
    public async Task Conversation_reset_scopes_start_and_refresh_per_bot_and_preserves_durable_evidence()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "adminbot-phase6-state-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var dbPath = Path.Combine(tempDir, "users.db");
            var options = new DbContextOptionsBuilder<UserDbContext>()
                .UseSqlite(SqliteOperation.ConnectionString(dbPath))
                .Options;
            var factory = new UserDbContextFactory(options);
            await using (var db = factory.CreateDbContext())
                await db.Database.MigrateAsync();

            var stateStore = new UserStateStore(factory);
            var sessions = new XuiV3PurchaseSessionStore();
            var contextAccessor = new BotContextAccessor();
            const long userId = 880123L;
            var ownedTrial = new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc);
            var tenantTrial = new DateTime(2026, 11, 2, 9, 0, 0, DateTimeKind.Utc);

            // Seed independent conversations + purchase sessions + durable PendingReceiptOrderDbId in BOTH bots.
            using (contextAccessor.Push(new BotRuntimeContext { Config = new BotInstanceConfig { Id = "owned-main", Username = "OwnedMainBot", Type = BotInstanceTypes.Owned } }))
            {
                await stateStore.SaveUserStatus(new User
                {
                    Id = userId,
                    Flow = "xui-v3-purchase",
                    LastStep = "enter-comment",
                    SelectedCountry = "normal",
                    RenewTargetUuid = "owned-uuid",
                    AccountCounter = 7,
                    LastFreeNormalAcc = ownedTrial
                });
                await stateStore.SetPendingReceiptTargetAsync(userId, 501);
                sessions.Set(userId, new XuiV3PurchaseSelection { ServiceKey = "normal", TrafficGb = 50 });
            }

            using (contextAccessor.Push(new BotRuntimeContext { Config = new BotInstanceConfig { Id = "tenant-shop", Username = "TenantShopBot", Type = BotInstanceTypes.Tenant } }))
            {
                await stateStore.SaveUserStatus(new User
                {
                    Id = userId,
                    Flow = "TENANTBOT-purchase",
                    LastStep = "purchase-duration",
                    SelectedCountry = "normal",
                    RenewTargetUuid = "tenant-uuid",
                    AccountCounter = 3,
                    LastFreeNormalAcc = tenantTrial
                });
                await stateStore.SetPendingReceiptTargetAsync(userId, 702);
                sessions.Set(userId, new XuiV3PurchaseSelection { ServiceKey = "national", TrafficGb = 20 });
            }

            // 1. /refresh in tenant bot MUST NOT trigger reset.
            Assert.False(ConversationResetCoordinator.EvaluatePreAccessReset(BotOwnershipKind.Tenant, "/refresh", "TenantShopBot").ShouldResetConversation);
            // 2. Foreign /start@OtherBot MUST NOT trigger reset.
            Assert.False(ConversationResetCoordinator.EvaluatePreAccessReset(BotOwnershipKind.Owned, "/start@OtherBot", "OwnedMainBot").ShouldResetConversation);

            // 3. /refresh in owned bot resets ONLY owned-main transient state & session; tenant-shop & durable markers stay intact.
            var ownedDecision = ConversationResetCoordinator.EvaluatePreAccessReset(BotOwnershipKind.Owned, "/refresh", "OwnedMainBot");
            Assert.True(ownedDecision.ShouldResetConversation);
            await ConversationResetCoordinator.ResetConversationAsync(
                ConversationKey.Create("owned-main", userId),
                stateStore,
                sessions,
                draftReset: null,
                CancellationToken.None);

            using (contextAccessor.Push(new BotRuntimeContext { Config = new BotInstanceConfig { Id = "owned-main", Username = "OwnedMainBot", Type = BotInstanceTypes.Owned } }))
            {
                var ownedAfter = await stateStore.GetUserStatus(userId);
                Assert.Equal("", ownedAfter.Flow);
                Assert.Equal("", ownedAfter.LastStep);
                Assert.Equal("", ownedAfter.RenewTargetUuid);
                Assert.Equal(7, ownedAfter.AccountCounter);
                Assert.Equal(ownedTrial, ownedAfter.LastFreeNormalAcc);
                Assert.Equal(501, await stateStore.GetPendingReceiptTargetAsync(userId));
                Assert.False(sessions.TryGet(userId, out _));
            }

            using (contextAccessor.Push(new BotRuntimeContext { Config = new BotInstanceConfig { Id = "tenant-shop", Username = "TenantShopBot", Type = BotInstanceTypes.Tenant } }))
            {
                var tenantUntouched = await stateStore.GetUserStatus(userId);
                Assert.Equal("TENANTBOT-purchase", tenantUntouched.Flow);
                Assert.Equal("purchase-duration", tenantUntouched.LastStep);
                Assert.Equal("tenant-uuid", tenantUntouched.RenewTargetUuid);
                Assert.Equal(702, await stateStore.GetPendingReceiptTargetAsync(userId));
                Assert.True(sessions.TryGet(userId, out var tenantSession));
                Assert.Equal("national", tenantSession.ServiceKey);
            }

            // 4. /start in tenant-shop resets ONLY tenant-shop transient state & session while keeping PendingReceiptOrderDbId.
            var tenantDecision = ConversationResetCoordinator.EvaluatePreAccessReset(BotOwnershipKind.Tenant, "/start@TenantShopBot", "TenantShopBot");
            Assert.True(tenantDecision.ShouldResetConversation);
            await ConversationResetCoordinator.ResetConversationAsync(
                ConversationKey.Create("tenant-shop", userId),
                stateStore,
                sessions,
                draftReset: null,
                CancellationToken.None);

            using (contextAccessor.Push(new BotRuntimeContext { Config = new BotInstanceConfig { Id = "tenant-shop", Username = "TenantShopBot", Type = BotInstanceTypes.Tenant } }))
            {
                var tenantAfter = await stateStore.GetUserStatus(userId);
                Assert.Equal("", tenantAfter.Flow);
                Assert.Equal("", tenantAfter.LastStep);
                Assert.Equal(3, tenantAfter.AccountCounter);
                Assert.Equal(tenantTrial, tenantAfter.LastFreeNormalAcc);
                Assert.Equal(702, await stateStore.GetPendingReceiptTargetAsync(userId));
                Assert.False(sessions.TryGet(userId, out _));
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    /// <summary>
    /// Regression test (ADR-007): verifies emergency admin commands stay reachable even when customer inbox capacity
    /// is full, unauthorized actors/groups/tenant bots receive no evidence, and restart recovery converts running rows
    /// to payload-free review receipts while keeping subsequent FIFO updates runnable.
    /// </summary>
    /// <returns>Completes after restart preserves the queued sequence without blocking emergency admission.</returns>
    [Fact]
    public async Task Emergency_admin_path_survives_full_inbox_and_restart_recovery_preserves_fifo()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "adminbot-phase6-inbox-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var dbPath = Path.Combine(tempDir, "users.db");
            var options = new DbContextOptionsBuilder<UserDbContext>()
                .UseSqlite(SqliteOperation.ConnectionString(dbPath))
                .Options;
            var factory = new UserDbContextFactory(options);
            await using (var db = factory.CreateDbContext())
                await db.Database.MigrateAsync();

            var inbox = new TelegramUpdateInboxStore(factory);

            // Fill inbox to capacity=2 with two updates in the same (bot, user) lane; 3rd update is backpressured.
            var u1 = new Update { Id = 101, Message = new Message { From = new TelegramUser { Id = 444L }, Chat = new Chat { Id = 444L, Type = ChatType.Private }, Text = "first" } };
            var u2 = new Update { Id = 102, Message = new Message { From = new TelegramUser { Id = 444L }, Chat = new Chat { Id = 444L, Type = ChatType.Private }, Text = "second" } };
            var u3 = new Update { Id = 103, Message = new Message { From = new TelegramUser { Id = 444L }, Chat = new Chat { Id = 444L, Type = ChatType.Private }, Text = "third" } };
            Assert.True(await inbox.TryAcceptAsync("main-bot", u1, capacity: 2, CancellationToken.None));
            Assert.True(await inbox.TryAcceptAsync("main-bot", u2, capacity: 2, CancellationToken.None));
            Assert.False(await inbox.TryAcceptAsync("main-bot", u3, capacity: 2, CancellationToken.None));

            // Only the lane head (u1) is ready; u2 is strictly ordered behind u1.
            var readyBefore = await inbox.ReadReadyAsync(10, CancellationToken.None);
            var head = Assert.Single(readyBefore);
            Assert.Equal(101, head.UpdateId);

            // Claim u1 and simulate an unexpected crash before FinishAsync.
            var claimed = await inbox.ClaimAsync(head.Sequence, CancellationToken.None);
            Assert.NotNull(claimed);
            Assert.Empty(await inbox.ReadReadyAsync(10, CancellationToken.None));

            // Emergency admin path must remain reachable while inbox capacity is saturated.
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AdminsUserIds:0"] = "9001",
                    ["Bots:0:Id"] = "main-bot",
                    ["Bots:0:Username"] = "MainBot",
                    ["Bots:0:Token"] = "123456:TESTTOKEN",
                    ["Bots:0:Type"] = BotInstanceTypes.Owned,
                    ["Bots:0:IsDefault"] = "true"
                })
                .Build();
            var appConfig = config.Get<AppConfig>()!;
            var registry = new BotRegistry(config);
            var emergencyAdmin = new TelegramInboxAdminService(inbox, factory, appConfig, config, registry);

            // Unauthorized sender, group chat, and tenant bot are refused cleanly.
            Assert.False(emergencyAdmin.IsAuthorized("main-bot", 5555L, privateChat: true));
            Assert.False(emergencyAdmin.IsAuthorized("main-bot", 9001L, privateChat: false));
            Assert.False(emergencyAdmin.IsAuthorized("tenant-1", 9001L, privateChat: true));
            Assert.Equal("Denied.", await emergencyAdmin.ExecuteAuthorizedAsync("tenant-1", 9001L, true, ["/inbox_uncertain"], CancellationToken.None));

            // Authorized global super-admin inspects cleanly through the default owned bot in private chat.
            Assert.True(emergencyAdmin.IsAuthorized("main-bot", 9001L, privateChat: true));
            var sentClient = new CapturingTelegramClient();
            var adminUpdate = new Update
            {
                Id = 900,
                Message = new Message
                {
                    From = new TelegramUser { Id = 9001L },
                    Chat = new Chat { Id = 9001L, Type = ChatType.Private },
                    Text = "/inbox_uncertain"
                }
            };
            Assert.True(await emergencyAdmin.TryHandleAsync("main-bot", sentClient, adminUpdate, CancellationToken.None));
            Assert.Equal(1, sentClient.RequestCount);

            // Simulate process restart recovery: interrupted u1 becomes completed_with_review without payload; u2 becomes ready.
            var recovered = await inbox.RecoverAsync(CancellationToken.None);
            Assert.Equal(1, recovered);

            await using (var verifyDb = factory.CreateDbContext())
            {
                var row1 = await verifyDb.TelegramUpdateInbox.SingleAsync(x => x.UpdateId == 101);
                Assert.Equal(TelegramInboxStatuses.CompletedWithReview, row1.Status);
                Assert.Equal(TelegramInboxTerminalPolicy.ProcessInterrupted, row1.FailureCode);
                Assert.Null(row1.Payload);
            }

            var readyAfterRecovery = await inbox.ReadReadyAsync(10, CancellationToken.None);
            var nextHead = Assert.Single(readyAfterRecovery);
            Assert.Equal(102, nextHead.UpdateId);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    /// <summary>Builds one renewal selector tap with independently controlled sender and queue ownership.</summary>
    /// <param name="sequence">Small synthetic inbox sequence also used as the Telegram update ID.</param>
    /// <param name="key">Trusted bot and sender key on the admitted work item.</param>
    /// <param name="fromUserId">Telegram sender reported in the callback, deliberately different in rejection cases.</param>
    /// <param name="chatId">Private Telegram chat ID for matching the original selector.</param>
    /// <param name="messageId">Telegram message number within that chat.</param>
    /// <param name="callbackData">Synthetic raw selector payload, including malformed cases.</param>
    /// <param name="acceptedAtUtc">UTC inbox admission time, compared against the first tap's completion.</param>
    /// <returns>An in-memory queue item; no callback or bot state is written.</returns>
    /// <remarks>Use distinct messages or owners to verify that coalescing never masks a separate request.</remarks>
    /// <example><code>var tap = BuildSelectorUpdate(2, key, sender, chat, 8, "x3:aren:42:0", accepted);</code></example>
    private static QueuedRenewalUpdate BuildSelectorUpdate(
        long sequence,
        ConversationKey key,
        long fromUserId,
        long chatId,
        int messageId,
        string callbackData,
        DateTime acceptedAtUtc) =>
        new(
            sequence,
            key,
            new Update
            {
                Id = (int)sequence,
                CallbackQuery = new CallbackQuery
                {
                    Id = $"cb-{sequence}",
                    From = new TelegramUser { Id = fromUserId },
                    Data = callbackData,
                    Message = new Message { Id = messageId, Chat = new Chat { Id = chatId, Type = ChatType.Private } }
                }
            },
            acceptedAtUtc);

    /// <summary>Supplies a manually advanced clock for overlap and retention checks.</summary>
    /// <param name="utcNow">Initial UTC instant for this isolated scheduler test.</param>
    private sealed class TestTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        /// <summary>Current test instant; advance explicitly instead of sleeping.</summary>
        public DateTimeOffset UtcNow { get; set; } = utcNow;

        /// <summary>Reads the controlled clock without consulting wall time.</summary>
        /// <returns>The last value assigned by the test.</returns>
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    /// <summary>Counts Telegram calls during routing tests without using a real receiver or token.</summary>
    private sealed class CapturingTelegramClient : ITelegramBotClient
    {
        /// <summary>Total requests observed on this fake client.</summary>
        public int RequestCount { get; private set; }

        /// <summary>False to emulate the normal cloud client path.</summary>
        public bool LocalBotServer => false;

        /// <summary>Stable synthetic Telegram bot ID, distinct from the queue's sender.</summary>
        public long BotId => 123456L;

        /// <summary>SDK-compatible request timeout; the fake does not wait.</summary>
        public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>SDK exception parser exposed only for interface compatibility.</summary>
        public IExceptionParser ExceptionsParser { get; set; } = new DefaultExceptionParser();

        /// <summary>Interface event; the stub never sends a request over the network.</summary>
        public event AsyncEventHandler<Telegram.Bot.Args.ApiRequestEventArgs>? OnMakingApiRequest;

        /// <summary>Interface event; this test transport does not emit response telemetry.</summary>
        public event AsyncEventHandler<Telegram.Bot.Args.ApiResponseEventArgs>? OnApiResponseReceived;

        /// <summary>Counts one attempted send and supplies a deterministic in-memory response.</summary>
        /// <typeparam name="TResponse">Response type declared by the SDK request.</typeparam>
        /// <param name="request">Telegram request built by the routing path. Its content is not persisted.</param>
        /// <param name="cancellationToken">Unused token for a synchronous response.</param>
        /// <returns>A numbered synthetic message for message requests, otherwise the default response.</returns>
        /// <remarks>No HTTP or file access. The count measures attempts, not successful network deliveries.</remarks>
        public Task<TResponse> SendRequest<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            _ = OnMakingApiRequest;
            _ = OnApiResponseReceived;
            RequestCount++;
            if (typeof(TResponse) == typeof(Message))
                return Task.FromResult((TResponse)(object)new Message { Id = RequestCount });
            return Task.FromResult(default(TResponse)!);
        }

        /// <summary>Models an available Telegram endpoint for the isolated routing fixture.</summary>
        /// <param name="cancellationToken">Optional token; the fake does not initiate I/O.</param>
        /// <returns>Always true, without a network request.</returns>
        public Task<bool> TestApi(CancellationToken cancellationToken = default) => Task.FromResult(true);

        /// <summary>Satisfies the Telegram download contract without reading a file or contacting the network.</summary>
        /// <param name="filePath">Unused remote path supplied by the test client.</param>
        /// <param name="destination">Caller-owned output stream, left unchanged.</param>
        /// <param name="cancellationToken">Unused SDK token; the stub completes synchronously.</param>
        /// <returns>An already completed task with no downloaded bytes.</returns>
        public Task DownloadFile(string filePath, Stream destination, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        /// <summary>Satisfies the Telegram download contract without reading a file or contacting the network.</summary>
        /// <param name="file">Unused Telegram file metadata from the synthetic update.</param>
        /// <param name="destination">Caller-owned output stream, left unchanged.</param>
        /// <param name="cancellationToken">Unused SDK token; the stub completes synchronously.</param>
        /// <returns>An already completed task with no downloaded bytes.</returns>
        public Task DownloadFile(TGFile file, Stream destination, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
