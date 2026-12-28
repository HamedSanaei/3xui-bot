using Adminbot.Application.Wallets;
using Adminbot.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

/// <summary>Exercises the crash boundary between the global wallet commit and its per-payment projection.</summary>
public sealed partial class ConcurrencyTests
{
    /// <summary>Reopens the same two SQLite stores, without any call to a provider, after the only principal receipt committed.</summary>
    /// <param name="provider">The exact durable provider segment used by production credit keys.</param>
    /// <returns>Completes with one wallet credit, one audit row and one notification across two independent recovery instances.</returns>
    /// <remarks>A 100,000 toman principal never includes a provider fee. A mismatched amount, bot, direct order or suffix must stay pending for review.</remarks>
    [Theory]
    [InlineData("hooshpay")]
    [InlineData("tetraminator")]
    [InlineData("nowpayments")]
    [InlineData("uniquepay")]
    [InlineData("atlaspay")]
    public async Task Wallet_recovery_projects_only_the_exact_committed_principal(string provider)
    {
        using var stores = new Databases();
        var wallet = new CredentialsStore(stores.Credentials);
        const long actor = 743, principal = 100_000;
        const string origin = "owned-a", callback = "https://merchant.invalid/webhook";
        await wallet.AddEmptyUser(actor);
        using var scope = new BotContextAccessor().Push(new BotRuntimeContext
        {
            Config = new BotInstanceConfig { Id = origin, Type = BotInstanceTypes.Owned }
        });

        var keys = new List<string>();
        foreach (var scenario in new[] { "ok", "amount", "origin", "order", "suffix" })
        {
            await using var db = stores.Users.CreateDbContext();
            object payment = provider switch
            {
                "hooshpay" => HooshPayPaymentInfo.CreateWalletCharge(actor, principal, callback, callback, actor),
                "tetraminator" => TetraminatorPaymentInfo.CreateWalletCharge(actor, principal, callback, actor),
                "nowpayments" => SwapinoPaymentInfo.CreateCryptoCharge(actor, principal, callback, actor),
                "uniquepay" => UniquePayPaymentInfo.CreateWalletCharge(actor, actor, principal, 12),
                "atlaspay" => AtlasPayPaymentInfo.CreateWalletCharge(actor, actor, principal),
                _ => throw new ArgumentException("Unexpected fixture provider.", nameof(provider))
            };
            var entry = db.Add(payment);
            entry.Property("BotId").CurrentValue = origin;
            if (scenario == "order")
                entry.Property("PaymentPurpose").CurrentValue = TenantBotPaymentPurposes.TenantOrder;
            await db.SaveChangesAsync();
            var suffix = scenario == "suffix" ? "other" : "credit";
            var key = $"payment:{provider}:{entry.Property("Id").CurrentValue}:{suffix}";
            keys.Add(key);
            // These synthetic receipts are already committed; recovery may repair missing projections, never the balance.
            await wallet.MutateWalletAsync(actor, scenario == "amount" ? principal + 1 : principal,
                key, botId: scenario == "origin" ? "other-store" : origin);
        }

        await using (var db = stores.Credentials.CreateDbContext())
            await db.WalletOperations.ExecuteUpdateAsync(set => set.SetProperty(x => x.CreatedAtUtc, DateTime.UtcNow.AddHours(-1)));

        for (var scan = 0; scan < 2; scan++)
        {
            var worker = new WalletOperationReconciliationService(stores.Credentials, stores.Users,
                new WalletLedgerService(stores.Users, new CredentialsStore(stores.Credentials)),
                NullLogger<WalletOperationReconciliationService>.Instance);
            Assert.Equal(scan == 0 ? 1 : 0, await worker.ReconcileAsync());
        }

        await using var users = stores.Users.CreateDbContext();
        await using var credentials = stores.Credentials.CreateDbContext();
        Assert.Equal(principal * 5 + 1, await wallet.GetAccountBalance(actor));
        Assert.Equal(5, await credentials.WalletOperations.CountAsync());
        Assert.Equal(keys[0], (await credentials.WalletOperations.SingleAsync(x => x.ReconciledAtUtc != null)).OperationKey);
        var ledger = await users.WalletLedgerEntries.SingleAsync();
        Assert.Equal(keys[0], ledger.IdempotencyKey);
        Assert.Equal((0L, principal), (ledger.BalanceBefore, ledger.BalanceAfter));
        var notice = await users.PaymentSettlementNotifications.SingleAsync();
        Assert.Equal(provider, notice.Provider);
        Assert.Equal(origin, notice.BotId);
        Assert.Equal(actor, notice.TelegramUserId);
    }

    /// <summary>Checks that invalid payment evidence cannot construct a journal command or inherit a credit.</summary>
    /// <remarks>Direct sales, fee-inflated amounts, malformed keys and unsupported approvals are never a wallet principal.</remarks>
    [Fact]
    public void Wallet_credit_target_rejects_conflicts_and_preserves_exact_approval()
    {
        var target = new WalletCreditTarget("atlaspay", 7, 101, "owned-a", 80_000, "wallet_charge", null);
        var posting = target.CreatePosting(33, administrator: 34);
        posting.Validate();
        var receipt = posting.Decide(null, 1, DateTime.UnixEpoch)!;
        target.RequireMatch(receipt);
        Assert.Equal(80_001, receipt.AfterBalance);
        Assert.Equal(33, receipt.InboxSequence);
        Assert.Equal(34, receipt.ApprovedByTelegramUserId);
        Assert.Equal("provisional", receipt.ApprovalKind);

        // A final provider callback is allowed to observe, but not overwrite, the original approval proof.
        var official = target.CreatePosting(null);
        Assert.Same(receipt, official.Decide(receipt, 0, DateTime.UtcNow));
        foreach (var key in new[] { "payment:atlaspay:07:credit", "payment:x:7:credit", "payment:atlaspay:-1:credit",
                     "payment:atlaspay:0:credit", "payment:atlaspay:7:gift", "payment:atlaspay: 7:credit", "payment:atlaspay:7:credit:" })
            Assert.Throws<InvalidOperationException>(() => WalletCreditTarget.Parse(key));

        foreach (var invalid in new[] { target with { BotId = "" }, target with { PaymentId = 0 },
                     target with { TenantOrderId = 1 }, target with { Purpose = null }, target with { TelegramUserId = 0 },
                     target with { Purpose = "tenant_order" }, target with { PrincipalToman = -1 } })
            Assert.Throws<InvalidOperationException>(() => invalid.CreatePosting(null));
        Assert.Throws<InvalidOperationException>(() => target.CreatePosting(null, administrator: 0));
        Assert.Throws<InvalidOperationException>(() => target.CreatePosting(null, partialToman: 2));
        Assert.Throws<InvalidOperationException>(() => (target with { PaymentId = 8 }).RequireMatch(receipt));
        receipt.AfterBalance++;
        Assert.Throws<InvalidOperationException>(() => target.RequireMatch(receipt));

        var crypto = target with { Provider = "nowpayments" };
        var partial = crypto.CreatePosting(null, partialToman: 40_000);
        crypto.RequireMatch(partial.Decide(null, 100, DateTime.UnixEpoch)!);
        Assert.Throws<InvalidOperationException>(() => crypto.CreatePosting(null, partialToman: 80_001));
        Assert.Throws<InvalidOperationException>(() => crypto.CreatePosting(null, administrator: 44));
    }

    /// <summary>Exercises a page of unresolved payments and a valid later adjustment with the same commit timestamp.</summary>
    /// <returns>Completes when the later receipt is audited once despite a full unresolved page, without any wallet mutation.</returns>
    /// <remarks>Invalid payment keys remain pending, including after a page wrap. An offset-based query could starve the final receipt.</remarks>
    [Fact]
    public async Task Wallet_recovery_advances_past_a_page_of_unresolved_receipts()
    {
        using var stores = new Databases();
        await using (var db = stores.Credentials.CreateDbContext())
        {
            var stamp = DateTime.UtcNow.AddHours(-2);
            for (var i = 0; i <= 100; i++)
                db.WalletOperations.Add(new WalletOperation
                {
                    OperationKey = i == 100 ? "purchase:batch:1" : $"payment:broken:{i}:credit",
                    TelegramUserId = 67, AmountToman = -1, BeforeBalance = 101 - i, AfterBalance = 100 - i,
                    BotId = "owned", CreatedAtUtc = stamp
                });
            await db.SaveChangesAsync();
        }

        using var worker = new WalletOperationReconciliationService(stores.Credentials, stores.Users,
            new WalletLedgerService(stores.Users, new CredentialsStore(stores.Credentials)),
            NullLogger<WalletOperationReconciliationService>.Instance);
        Assert.Equal(0, await worker.ReconcileAsync());
        Assert.Equal(1, await worker.ReconcileAsync());
        Assert.Equal(0, await worker.ReconcileAsync());
        await using var users = stores.Users.CreateDbContext();
        Assert.Equal("purchase:batch:1", (await users.WalletLedgerEntries.SingleAsync()).IdempotencyKey);
        await using var credentials = stores.Credentials.CreateDbContext();
        Assert.Equal(100, await credentials.WalletOperations.CountAsync(x => x.ReconciledAtUtc == null));
    }

    /// <summary>Conditional orders cannot overdraw, bypass origin evidence or wrap balance arithmetic during retry.</summary>
    /// <remarks>The first successful journal snapshot is authoritative even when a later order reduced the current balance.</remarks>
    [Fact]
    public void Wallet_posting_replay_validates_origin_signed_amount_and_funds()
    {
        var debit = new Adminbot.Domain.Wallets.WalletPosting(21, -50, "purchase:job:1", "store-a",
            RequireFunds: true, BindOrigin: true, "official", null, 56);
        foreach (var invalid in new[]
        {
            debit with { TelegramUserId = 0 }, debit with { AmountToman = long.MinValue }, debit with { AmountToman = 0 },
            debit with { OperationKey = " " }, debit with { OperationKey = new string('x', 241) },
            debit with { BindOrigin = false }, debit with { BotId = null }, debit with { AmountToman = 1 },
            debit with { Approval = "unverified" }, debit with { Approval = "partial" }, debit with { Approval = "provisional" }
        })
            Assert.Throws<ArgumentException>(invalid.Validate);
        debit.Validate();
        Assert.Null(debit.Decide(null, null, DateTime.UnixEpoch));
        Assert.Null(debit.Decide(null, 49, DateTime.UnixEpoch));
        var proof = debit.Decide(null, 50, DateTime.UnixEpoch)!;
        Assert.Equal(0, proof.AfterBalance);
        Assert.Same(proof, debit.Decide(proof, 0, DateTime.UtcNow));
        Assert.Throws<InvalidOperationException>(() => (debit with { BotId = "store-b" }).Decide(proof, 50, DateTime.UtcNow));
        Assert.Throws<InvalidOperationException>(() => (debit with { TelegramUserId = 22 }).Decide(proof, 50, DateTime.UtcNow));
        Assert.Throws<InvalidOperationException>(() => (debit with { AmountToman = -1 }).Decide(proof, 50, DateTime.UtcNow));
        Assert.Throws<OverflowException>(() => (debit with { RequireFunds = false, AmountToman = 1 })
            .Decide(null, long.MaxValue, DateTime.UtcNow));
    }

    /// <summary>Referral and charge-bonus eligibility remain independent of wallet role and campaign availability.</summary>
    /// <remarks>Neither an unconfirmed exception nor a direct tenant sale can fund a referral. An overflowing bonus fails closed.</remarks>
    [Fact]
    public void Wallet_rewards_require_positive_eligible_owned_principal_without_repricing_it()
    {
        var options = new ReferralOptions { Enabled = true, MinimumEligiblePaymentAmountToman = 500 };
        var paid = new ReferralPaymentSource("hooshpay", "wallet_charge", "Event-1", "root", "owned", 23,
            500, DateTime.UnixEpoch, true, true, false);
        Assert.True(ReferralPolicy.IsEligibleSource(options, paid));
        foreach (var excluded in new[]
        {
            paid with { IsProvisional = true }, paid with { IsProviderFinal = false }, paid with { AmountToman = 499 },
            paid with { OriginalWalletCreditApplied = false }, paid with { BotId = "tenant-a" }, paid with { BotType = "tenant" },
            paid with { PaymentType = "tenant_order" }, paid with { Provider = "admin" }, paid with { ProviderPaymentId = "" }
        })
            Assert.False(ReferralPolicy.IsEligibleSource(options, excluded));
        Assert.Throws<ArgumentException>(() => ReferralPolicy.BuildSourcePaymentKey("atlaspay", "wallet_charge", "x:y"));
        Assert.Equal("atlaspay:wallet_charge:Case", ReferralPolicy.BuildSourcePaymentKey("AtlasPay", "wallet_charge", "Case"));
        Assert.Equal(0, ReferralPolicy.CalculatePercentageReward(0, 100));
        Assert.Equal(0, ReferralPolicy.CalculatePercentageReward(100, 0));
        Assert.Equal(99, ReferralPolicy.CalculatePercentageReward(999, 10));
        var campaign = new WalletChargeCampaign { Enabled = true, Percent = 20, Name = "fixture" };
        Assert.Equal(0, ChargeBonusPolicy.Quote(campaign, long.MaxValue).BonusToman);
        Assert.Equal(0, ChargeBonusPolicy.Quote(campaign, 1).BonusToman);
        Assert.Equal(100, ChargeBonusPolicy.Quote(campaign, 501).BonusToman);
    }

    /// <summary>A conditional debit cannot overwrite global user or block information while saving the new balance.</summary>
    /// <returns>Completes after reopening the profile, checking its RTL representation, and verifying a single committed debit.</returns>
    /// <remarks>The profile is synthetic. Access control occurs before journal admission; the storage layer never changes a role or a block.</remarks>
    [Fact]
    public async Task Wallet_posting_preserves_the_global_profile_and_original_role()
    {
        using var stores = new Databases();
        await using (var db = stores.Credentials.CreateDbContext())
        {
            db.Users.Add(new CredUser
            {
                TelegramUserId = 43, FirstName = "نمونه", LastName = "یک", Username = "Example", LanguageCode = "fa",
                ChatID = 43, PhoneNumber = "test", Email = "example@fixture.invalid", IsColleague = true,
                IsBlocked = true, BlockedAtUtc = DateTime.UnixEpoch, BlockedByTelegramUserId = 51, AccountBalance = 300
            });
            await db.SaveChangesAsync();
        }
        var wallet = new CredentialsStore(stores.Credentials);
        Assert.Null(await wallet.TryDebitWalletIfSufficientAsync(43, 301, "order:declined", "store"));
        Assert.NotNull(await wallet.TryDebitWalletIfSufficientAsync(43, 300, "order:paid", "store"));
        await using var reopened = stores.Credentials.CreateDbContext();
        var profile = await reopened.Users.AsNoTracking().SingleAsync();
        Assert.Equal(0, profile.AccountBalance);
        Assert.Equal(("test", "example@fixture.invalid"), (profile.PhoneNumber, profile.Email));
        Assert.True(profile.IsBlocked);
        Assert.Equal(DateTime.UnixEpoch, profile.BlockedAtUtc);
        Assert.Equal(51, profile.BlockedByTelegramUserId);
        Assert.Equal("\u200Fنمونه یک - @Example - همکار ", profile.ToString());
        profile.IsColleague = false;
        Assert.Equal("\u200Fنمونه یک - @Example - عادی ", profile.ToString());
        Assert.Equal("order:paid", (await reopened.WalletOperations.SingleAsync()).OperationKey);
    }
}
