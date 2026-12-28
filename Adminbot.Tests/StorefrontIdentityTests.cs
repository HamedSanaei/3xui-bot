using Adminbot.Application.Storefronts;
using Adminbot.Domain;
using Adminbot.Domain.Conversations;
using Adminbot.Domain.Identity;
using Adminbot.Domain.Storefronts;
using Xunit;

/// <summary>Checks the separation of authenticated roles, account owners, merchant scopes and customer payment admission.</summary>
public sealed class StorefrontIdentityTests
{
    /// <summary>Only the verified colleague may select a store; selection is not permission to edit a sibling.</summary>
    [Fact]
    public void Owner_actions_require_current_profile_selection_number_and_revision()
    {
        var profile = new CredUser { TelegramUserId = 71, IsColleague = true };
        var actor = StorefrontIdentityAdapter.Actor(71, profile);
        var access = new StorefrontAccess(new("store-a", 71, null), 1, 20, false, null, false);
        Assert.True(access.CanUsePanel(actor, null, true, 1, 20));
        Assert.True(access.CanUsePanel(actor, "store-a", false, 1, 20));
        Assert.False(access.CanUsePanel(actor, "store-b", false, 1, 20));
        Assert.False(access.CanUsePanel(actor, "store-a", false, 2, 20));
        Assert.False(access.CanUsePanel(actor, "store-a", false, 1, 19));
        Assert.False(access.CanUsePanel(new(72, true), "store-a", false, 1, 20));
        Assert.False(StorefrontIdentityAdapter.Actor(72, profile).CanOpenStoreList);
        Assert.False(StorefrontIdentityAdapter.Actor(71, null!).CanOpenStoreList);
        Assert.False(new TelegramActor(0, true).CanOpenStoreList);
        profile.IsColleague = false;
        Assert.False(access.CanUsePanel(StorefrontIdentityAdapter.Actor(71, profile), "store-a", false, 1, 20));
        Assert.False(default(StorefrontAccess).CanUsePanel(actor, null, true, 1, 20));
    }

    /// <summary>A shared customer and merchant still need the exact store grant, active bot, and correct order parties.</summary>
    [Fact]
    public void Sibling_stores_cannot_borrow_grants_orders_or_settings()
    {
        var first = new StorefrontIdentity("store-a", 71, 901);
        var sibling = new StorefrontIdentity("store-b", 71, 902);
        var open = new StorefrontAccess(first, 1, 20, true, first, true);
        var order = new StorefrontOrderParties(new("store-a", 42), 71, -100);
        Assert.True(open.CanReadFundingFor(first));
        Assert.False(open.CanReadFundingFor(sibling));
        Assert.True(open.CanAdmitWalletOrder(order));
        Assert.False(open.CanAdmitWalletOrder(order with { Payer = new("store-b", 42) }));
        Assert.False(open.CanAdmitWalletOrder(order with { Payer = new("store-a", 0) }));
        Assert.False(open.CanAdmitWalletOrder(order with { StoreOwnerTelegramUserId = 72 }));
        Assert.True(order.SameParticipants(order with { DeliveryChatId = 42 }));
        Assert.False(order.SameParticipants(order with { Payer = new ConversationKey("store-a", 43) }));
        Assert.False(order.SameParticipants(order with { StoreOwnerTelegramUserId = 72 }));
        Assert.False((open with { Store = sibling }).WalletAvailable);
        Assert.False((open with { WalletGrant = first with { BotId = "STORE-A" } }).WalletAvailable);
        Assert.False((open with { WalletGrant = first with { TelegramBotId = 902 } }).WalletAvailable);
        Assert.False((open with { OwnerOptedIn = false }).WalletAvailable);
        Assert.False((open with { WalletGrant = null }).WalletAvailable);
        Assert.False((open with { Enabled = false }).CanAdmitWalletOrder(order));
        var legacy = first with { TelegramBotId = null };
        Assert.True((open with { Store = legacy }).CanReadFundingFor(legacy));
        Assert.False(legacy.MatchesBinding(legacy));
        Assert.False(StorefrontIdentityAdapter.Access(new BotInstance { Id = "owned" }).HasValidGrant);
    }

    /// <summary>Account origin restricts the shared management path even on a direct XUI user-id hit.</summary>
    [Fact]
    public void Shared_account_actions_use_origin_not_the_payer_or_merchant()
    {
        var contexts = new BotContextAccessor();
        var client = new XuiV3Client { TgId = 42, Comment =
            """{"TelegramUserId":42,"CreatedByBotId":"store-a","LastUpdatedByTelegramUserId":43,"OwnerTelegramUserId":71}""" };
        var store = new BotInstanceConfig { Id = "store-a", Type = BotInstanceTypes.Tenant };
        using (contexts.Push(new BotRuntimeContext { Config = store }))
        {
            Assert.True(XuiV3BotFlowService.ClientBelongsToUser(client, 42));
            Assert.False(XuiV3BotFlowService.ClientBelongsToUser(client, 43));
            Assert.False(XuiV3BotFlowService.ClientBelongsToUser(client, 71));
            using (contexts.Push(new BotRuntimeContext { Config = new() { Id = "store-b", Type = BotInstanceTypes.Tenant } }))
                Assert.False(XuiV3BotFlowService.ClientBelongsToUser(client, 42));
            client.TgId = 0;
            Assert.True(XuiV3BotFlowService.ClientBelongsToUser(client, 42));
            Assert.False(XuiV3BotFlowService.ClientBelongsToUser(client, 0));
        }
        using (contexts.Push(new BotRuntimeContext { Config = new() { Id = "owned", Type = BotInstanceTypes.Owned } }))
            Assert.True(XuiV3BotFlowService.ClientBelongsToUser(client, 42));

        var legacy = new AccountOwnership(42, null, null);
        Assert.True(legacy.MatchesStoreCustomer(42, "store-b"));
        Assert.False(legacy.MatchesStoreCustomer(42, ""));
        Assert.False(default(AccountOwnership).MatchesUser(42));
    }

    /// <summary>One funded wallet serves different preferences; only insufficient funding overrides a gateway opt-out.</summary>
    [Fact]
    public void Funding_changes_admission_not_persisted_preferences()
    {
        var sufficient = StorefrontFundingPolicy.Classify(1, null, 100);
        Assert.Equal(TenantAccessDecision.Allowed, sufficient);
        Assert.Equal(sufficient, StorefrontFundingPolicy.Classify(-1, 100, 100));
        var limited = StorefrontFundingPolicy.Classify(0, 99, 100);
        Assert.Equal(TenantAccessDecision.InsufficientFunding, limited);
        Assert.Equal(limited, StorefrontFundingPolicy.Classify(-1, null, 0));
        Assert.True(StorefrontFundingPolicy.AllowsGateway(sufficient, true, true));
        Assert.False(StorefrontFundingPolicy.AllowsGateway(sufficient, true, false));
        Assert.True(StorefrontFundingPolicy.AllowsGateway(limited, true, false));
        Assert.False(StorefrontFundingPolicy.AllowsGateway(limited, false, true));
        Assert.True(StorefrontFundingPolicy.AllowsPersonalCard(sufficient, true, true));
        Assert.False(StorefrontFundingPolicy.AllowsPersonalCard(sufficient, false, true));
        Assert.False(StorefrontFundingPolicy.AllowsPersonalCard(sufficient, true, false));
        Assert.False(StorefrontFundingPolicy.AllowsPersonalCard(limited, true, true));
        foreach (var restricted in new[] { TenantAccessDecision.OwnerBlocked, TenantAccessDecision.OwnerMissing, (TenantAccessDecision)99 })
        {
            Assert.False(StorefrontFundingPolicy.AllowsGateway(restricted, true, true));
            Assert.False(StorefrontFundingPolicy.AllowsPersonalCard(restricted, true, true));
        }
    }
}
