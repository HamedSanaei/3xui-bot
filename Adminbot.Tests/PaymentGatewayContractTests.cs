using System.Net;
using System.Security.Cryptography;
using System.Text;
using Adminbot.Application.Payments;
using Adminbot.Domain;
using Adminbot.Domain.Payments;
using Adminbot.Infrastructure.Payments;
using Adminbot.Utils;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Telegram.Bot;
using Xunit;

/// <summary>
/// Contract, verification, concurrency, non-replay, and purpose-isolation tests across all five live payment gateways.
/// </summary>
/// <remarks>
/// Exercises Tetraminator, HooshPay, UniquePay, AtlasPay, and NOWPayments against isolated SQLite databases and
/// in-process HTTP handlers. Never contacts live payment endpoints or production storage.
/// </remarks>
public sealed class PaymentGatewayContractTests
{
    /// <summary>Validates currency units, inclusive/exclusive bounds, and explicit fallback normalization across all five gateways.</summary>
    [Fact]
    public void All_five_gateways_enforce_exact_currency_units_and_amount_bounds()
    {
        // Tetraminator: Iranian toman, effective minimum max(50,000, configured).
        Assert.False(TetraminatorAmountRules.IsValid(49_999, 10_000));
        Assert.True(TetraminatorAmountRules.IsValid(50_000, 10_000));
        Assert.False(TetraminatorAmountRules.IsValid(75_000, 100_000));
        Assert.True(TetraminatorAmountRules.IsValid(100_000, 100_000));
        Assert.Throws<ArgumentOutOfRangeException>(() => TetraminatorAmountRules.EnsureValid(49_999));

        // HooshPay: Iranian toman, inclusive [50,000 .. 1,000,000].
        Assert.False(HooshPayAmountRules.IsValid(49_999));
        Assert.True(HooshPayAmountRules.IsValid(50_000));
        Assert.True(HooshPayAmountRules.IsValid(1_000_000));
        Assert.False(HooshPayAmountRules.IsValid(1_000_001));
        Assert.Throws<ArgumentOutOfRangeException>(() => HooshPayAmountRules.EnsureValid(1_000_001));

        // UniquePay: Iranian toman (IRT/toman), exclusive minimum > 50,000.
        Assert.False(UniquePayAmountRules.IsValid(50_000));
        Assert.True(UniquePayAmountRules.IsValid(50_001));
        Assert.Throws<ArgumentOutOfRangeException>(() => UniquePayAmountRules.EnsureValid(50_000));

        // AtlasPay: Iranian toman, inclusive [50,000 .. 2,000,000].
        Assert.False(AtlasPayAmountRules.IsValid(49_999));
        Assert.True(AtlasPayAmountRules.IsValid(50_000));
        Assert.True(AtlasPayAmountRules.IsValid(2_000_000));
        Assert.False(AtlasPayAmountRules.IsValid(2_000_001));

        // NOWPayments: canonical IRT conversion without magnitude guessing.
        Assert.Equal(5.320734m, NowPaymentsRateRules.ConvertTomanUsingCanonicalIrtPrice(1_000_000, 187_944));
        Assert.Equal(180_000, NowPaymentsRateRules.NormalizeConfiguredFallbackPriceIrt(1_800_000, "rial"));
        Assert.Equal(1_800_000, NowPaymentsRateRules.NormalizeConfiguredFallbackPriceIrt(1_800_000, "irt"));
        Assert.Equal(0, NowPaymentsRateRules.NormalizeConfiguredFallbackPriceIrt(1_800_000, "usd"));
        Assert.Equal(33_333, NowPaymentsRateRules.PartialCreditToman(100_000, 3, 1, 2, 1));
        Assert.Equal(25_000, NowPaymentsRateRules.PartialCreditToman(100_000, 0, 1, 4, 1));
        Assert.Equal(100_000, NowPaymentsRateRules.PartialCreditToman(100_000, 1, decimal.MaxValue, 0, 0));
        Assert.Equal(0, NowPaymentsRateRules.PartialCreditToman(100_000, 1, 0, 0, 4));
        Assert.Equal(0, NowPaymentsRateRules.PartialCreditToman(0, 3, 1, 2, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => NowPaymentsRateRules.ConvertTomanUsingCanonicalIrtPrice(0, 100_000));
    }

    /// <summary>Verifies Tetraminator callback URL generation and canonical/legacy query-hint resolution without payment trust.</summary>
    [Fact]
    public void Tetraminator_callback_lookup_supports_canonical_and_legacy_hints_and_rejects_conflicts()
    {
        var url = TetraminatorCallbackLookup.BuildCallbackUrl("https://merchant.example/tetraminator-callback?src=bot", "ord-1");
        Assert.Equal("https://merchant.example/tetraminator-callback?src=bot&order_id=ord-1", url);

        Assert.True(TetraminatorCallbackLookup.TryResolveOrderId("ord-1", null, out var canonical, out var err1));
        Assert.Equal("ord-1", canonical);
        Assert.Null(err1);

        Assert.True(TetraminatorCallbackLookup.TryResolveOrderId(null, "ord-legacy", out var legacy, out var err2));
        Assert.Equal("ord-legacy", legacy);
        Assert.Null(err2);

        Assert.True(TetraminatorCallbackLookup.TryResolveOrderId("ord-same", "ord-same", out var same, out var err3));
        Assert.Equal("ord-same", same);
        Assert.Null(err3);

        Assert.False(TetraminatorCallbackLookup.TryResolveOrderId("ord-a", "ord-b", out var conflict, out var err4));
        Assert.Null(conflict);
        Assert.Equal("conflicting_order_id", err4);

        Assert.False(TetraminatorCallbackLookup.TryResolveOrderId("  ", "", out var missing, out var err5));
        Assert.Null(missing);
        Assert.Equal("missing_order_id", err5);
    }

    /// <summary>Ensures ambiguous HTTP/transport/malformed failures during invoice creation never trigger a second POST across all five gateways.</summary>
    /// <param name="provider">One of the five live payment providers.</param>
    /// <param name="failureMode">Simulated ambiguous response: 503, transport drop, timeout, malformed JSON, or 307 redirect.</param>
    /// <returns>Completes after the scripted ambiguous creation makes only one outgoing request.</returns>
    [Theory]
    [InlineData("tetraminator", "503")]
    [InlineData("tetraminator", "transport")]
    [InlineData("tetraminator", "malformed")]
    [InlineData("tetraminator", "redirect")]
    [InlineData("hooshpay", "503")]
    [InlineData("hooshpay", "transport")]
    [InlineData("hooshpay", "malformed")]
    [InlineData("uniquepay", "503")]
    [InlineData("uniquepay", "transport")]
    [InlineData("uniquepay", "malformed")]
    [InlineData("atlaspay", "503")]
    [InlineData("atlaspay", "transport")]
    [InlineData("atlaspay", "malformed")]
    [InlineData("nowpayments", "503")]
    [InlineData("nowpayments", "transport")]
    [InlineData("nowpayments", "malformed")]
    public async Task Ambiguous_invoice_create_never_issues_a_second_post(string provider, string failureMode)
    {
        var requests = 0;
        using var handler = new DelegateHandler((request, _) =>
        {
            Interlocked.Increment(ref requests);
            Assert.Equal(HttpMethod.Post, request.Method);
            return failureMode switch
            {
                "transport" => throw new HttpRequestException("simulated-disconnect"),
                "503" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                {
                    Content = new StringContent("{\"error\":\"temporary\"}", Encoding.UTF8, "application/json")
                }),
                "redirect" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TemporaryRedirect)
                {
                    Headers = { Location = new Uri("https://other.example/replay") },
                    Content = new StringContent("{}", Encoding.UTF8, "application/json")
                }),
                _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{truncated-json", Encoding.UTF8, "application/json")
                })
            };
        });
        using var http = new HttpClient(handler);

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["tetraminatorApiKey"] = "key",
            ["tetraminatorApiBaseUrl"] = "https://tetra.example/v1/",
            ["tetraminatorInquiryRetryCount"] = "3",
            ["hooshPayApiKey"] = "key",
            ["hooshPayBaseUrl"] = "https://hoosh.example",
            ["uniquePayBusinessToken"] = "token",
            ["uniquePayBaseUrl"] = "https://unique.example",
            ["uniquePayInquiryRetryCount"] = "3",
            ["atlasPayApiKey"] = "key",
            ["atlasPayBaseUrl"] = "https://atlas.example/api/v1",
            ["atlasPayInquiryRetryCount"] = "3",
            ["nowPaymentApiKey"] = "key",
            ["nowpaymentPriceCurrency"] = "usdtbsc",
            ["nowpaymentUsdIrtFallbackPrice"] = "1000000",
            ["nowpaymentUsdIrtFallbackPriceUnit"] = "rial"
        }).Build();

        var ex = await Record.ExceptionAsync(() => provider switch
        {
            "tetraminator" => new Tetraminator(config, http).CreateInvoiceAsync(100_000, "https://merchant.example/cb?order_id=1"),
            "hooshpay" => new HooshPay(config, http).CreateInvoiceAsync(100_000, "ord-1", "test"),
            "uniquepay" => new UniquePay(config, http).CreateInvoiceAsync("hash-1", 100_000, "https://merchant.example/ret", "https://merchant.example/cb"),
            "atlaspay" => new AtlasPay(config, http).CreateOrderAsync("AtlasPay-1", 100_000, 123),
            _ => new NowPayments(config, http, new FixedQuoteProvider(DollarPriceQuote.Empty)).CreateInvoiceAsync(100_000, "ord-1", "test")
        });

        Assert.NotNull(ex);
        Assert.Equal(1, requests);
        Assert.DoesNotContain("token", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Verifies read-only inquiries retry transient failures while non-retried create/verify endpoints still send once.</summary>
    /// <returns>Completes after the simulated outage exercises read retries without retrying a verification POST.</returns>
    [Fact]
    public async Task Read_only_inquiries_retry_transient_errors_while_verify_posts_execute_once()
    {
        var tetraAttempts = 0;
        using var tetraHttp = new HttpClient(new DelegateHandler((_, _) =>
        {
            tetraAttempts++;
            return Task.FromResult(tetraAttempts == 1
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("busy") }
                : JsonOk(new { status = true, payment_status = "paid", pay_id = "pay-1", amount = 100_000 }));
        }));
        var tetraClient = new TetraminatorGatewayClient(
            new TetraminatorGatewayOptions("key", "https://tetra.example/v1/", 10, 2),
            tetraHttp);
        var tetraResp = await tetraClient.InquiryAsync("pay-1");
        Assert.Equal(2, tetraAttempts);
        Assert.Equal("paid", tetraResp.PaymentStatus);

        var uniqueAttempts = 0;
        using var uniqueHttp = new HttpClient(new DelegateHandler((_, _) =>
        {
            uniqueAttempts++;
            return Task.FromResult(uniqueAttempts == 1
                ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("rate") }
                : JsonOk(new
                {
                    status = true, code = 200, hashId = "h1", refId = "r1",
                    invoice = new { id = "r1", amount = 100_000, fee = 12_000, payableAmount = 112_500, uniqueAmount = 500, currency = "IRT", feePayer = "user", isPaid = true }
                }));
        }));
        var uniqueClient = new UniquePayGatewayClient(
            new UniquePayGatewayOptions("token", "https://unique.example", 10, 2),
            uniqueHttp);
        var uniqueResp = await uniqueClient.CheckInvoiceAsync("h1");
        Assert.Equal(2, uniqueAttempts);
        Assert.True(uniqueResp.Invoice!.IsPaid);

        var atlasGetAttempts = 0;
        var atlasVerifyAttempts = 0;
        using var atlasHttp = new HttpClient(new DelegateHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Get)
            {
                atlasGetAttempts++;
                return Task.FromResult(atlasGetAttempts == 1
                    ? new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("gw") }
                    : JsonOk(new { success = true, id = 7, merchantOrderRef = "m1", trackingCode = "t1", status = "confirmed", totalAmountToman = 100_123 }));
            }
            atlasVerifyAttempts++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("busy") });
        }));
        var atlasClient = new AtlasPayGatewayClient(
            new AtlasPayGatewayOptions("key", "https://atlas.example/api/v1", null, null, 10, 2),
            atlasHttp);
        var atlasGet = await atlasClient.GetOrderAsync(7);
        Assert.Equal(2, atlasGetAttempts);
        Assert.Equal("confirmed", atlasGet.Status);
        await Assert.ThrowsAsync<AtlasPayApiException>(() => atlasClient.VerifyOrderAsync(7));
        Assert.Equal(1, atlasVerifyAttempts);
    }

    /// <summary>Rejects mismatched HooshPay and NOWPayments signed IPNs before mutating amounts or settling wallets.</summary>
    /// <returns>Completes after rejected payment evidence leaves the recorded amounts and balances intact.</returns>
    [Fact]
    public async Task Signed_ipns_with_mismatched_identity_amount_or_fee_return_conflict_without_mutation()
    {
        await using var env = await TestEnvironment.CreateAsync();
        await env.Credentials.AddEmptyUser(501);

        var hoosh = HooshPayPaymentInfo.CreateWalletCharge(501, 200_000, "https://merchant.example/hp", "https://t.me/bot", 501);
        hoosh.OrderId = "hp-mismatch-1";
        hoosh.InvoiceUid = "uid-expected";
        hoosh.FeeMode = HooshPayFeeModes.Buyer;
        hoosh.PayableAmountToman = 204_000;
        hoosh.FeeAmountToman = 4_000;
        hoosh.MerchantCreditToman = 200_000;

        var now = SwapinoPaymentInfo.CreateCryptoCharge(501, 200_000, "https://merchant.example/np", 501, "usdtbsc");
        now.OrderId = "np-mismatch-1";
        now.InvoiceId = "inv-expected";
        now.BaseAmount = 2.000000m;

        await using (var db = env.Users.CreateDbContext())
        {
            db.HooshPayPaymentInfos.Add(hoosh);
            db.SwapinoPaymentInfos.Add(now);
            await db.SaveChangesAsync();
        }

        // Tampered HooshPay signed IPN changing amount from 200,000 to 900,000.
        var badHooshBody = JsonConvert.SerializeObject(new
        {
            @event = "invoice.paid", invoice = "uid-expected", order_id = "hp-mismatch-1",
            status = "paid", amount = 900_000, payable_amount = 904_000, merchant_credit = 900_000,
            fee_amount = 4_000, fee_mode = "buyer"
        });
        var hpController = env.CreateController();
        AttachBody(hpController, badHooshBody, "X-HooshPay-Signature", SignSortedSha256(badHooshBody, env.HooshIpnSecret));
        Assert.IsType<ConflictObjectResult>(await hpController.ReceiveHooshPay(default));

        // Tampered NOWPayments signed IPN changing quote amount from 2.0 to 1.0 USDT.
        var badNowBody = JsonConvert.SerializeObject(new
        {
            payment_id = "pay-np-1", invoice_id = "inv-expected", order_id = "np-mismatch-1",
            payment_status = "finished", price_amount = 1.0m, price_currency = "usdtbsc",
            pay_amount = 1.0m, actually_paid = 1.0m
        });
        var npController = env.CreateController();
        AttachBody(npController, badNowBody, "x-nowpayments-sig", SignSortedSha512(badNowBody, env.NowIpnSecret));
        Assert.IsType<ConflictObjectResult>(await npController.Receive(default));

        // Neither local stored amount nor global wallet balance may change.
        Assert.Equal(0, await env.Credentials.GetAccountBalance(501));
        await using var verify = env.Users.CreateDbContext();
        var savedHoosh = await verify.HooshPayPaymentInfos.SingleAsync(x => x.Id == hoosh.Id);
        Assert.Equal(200_000, savedHoosh.AmountToman);
        Assert.False(savedHoosh.IsAddedToBalance);
        Assert.Equal("provider_amount_mismatch", savedHoosh.ErrorCode);

        var savedNow = await verify.SwapinoPaymentInfos.SingleAsync(x => x.Id == now.Id);
        Assert.Equal(2.000000m, savedNow.BaseAmount);
        Assert.False(savedNow.IsAddedToBalance);
        Assert.Equal("provider_amount_mismatch", savedNow.ErrorCode);
        Assert.Empty(await verify.WalletLedgerEntries.ToListAsync());
    }

    /// <summary>A valid signature does not establish the principal, or make a late pending event authoritative.</summary>
    /// <param name="scenario">Missing or negative toman, conflicting fee or an unpaid event following a paid one.</param>
    /// <returns>Completes after checking durable status and zero buyer credits on isolated databases.</returns>
    /// <remarks>Only the posted fields vary. The original order, invoice and buyer stay fixed.</remarks>
    [Theory]
    [InlineData("missing-amount")]
    [InlineData("negative-amount")]
    [InlineData("negative-fee")]
    [InlineData("late-pending")]
    public async Task Signed_hoosh_event_preserves_principal_and_confirmed_state(string scenario)
    {
        await using var env = await TestEnvironment.CreateAsync();
        await env.Credentials.AddEmptyUser(701);
        var hp = HooshPayPaymentInfo.CreateWalletCharge(701, 100_000, "https://merchant.example/hp", "https://t.me/bot", 701);
        hp.InvoiceUid = "uid-hp";
        var late = scenario == "late-pending";
        if (late)
        {
            hp.PaymentStatus = "paid";
            hp.PaidAtUtc = DateTime.UtcNow;
        }
        await using (var db = env.Users.CreateDbContext())
        {
            db.Add(hp);
            await db.SaveChangesAsync();
        }
        var body = JsonConvert.SerializeObject(new
        {
            invoice = hp.InvoiceUid, order_id = hp.OrderId, status = late ? "pending" : "paid",
            amount = scenario switch { "missing-amount" => 0, "negative-amount" => -1, _ => 100_000 },
            fee_mode = "buyer", fee_amount = scenario == "negative-fee" ? -1 : 0
        });
        var controller = env.CreateController();
        AttachBody(controller, body, "X-HooshPay-Signature", SignSortedSha256(body, env.HooshIpnSecret));
        var result = await controller.ReceiveHooshPay(default);
        if (late) Assert.IsType<OkObjectResult>(result);
        else Assert.IsType<ConflictObjectResult>(result);
        Assert.Equal(0, await env.Credentials.GetAccountBalance(701));
        await using var verify = env.Users.CreateDbContext();
        var saved = await verify.HooshPayPaymentInfos.SingleAsync();
        Assert.Equal(hp.PaymentStatus, saved.PaymentStatus);
        Assert.Equal(hp.AmountToman, saved.AmountToman);
        Assert.Equal(hp.PaidAtUtc, saved.PaidAtUtc);
        Assert.Equal(0, saved.FeeAmountToman);
        Assert.False(saved.IsAddedToBalance);
    }

    /// <summary>Unmatched signed callbacks are 404, not instructions to settle the newest invoice or create a new payment.</summary>
    /// <returns>Completion after both signed routes, conflicting order aliases and an unpaid inquiry leave no financial effect.</returns>
    /// <remarks>Uses synthetic signed requests and the historical alias. No real merchant or Telegram traffic.</remarks>
    [Fact]
    public async Task Unmatched_and_unpaid_signals_preserve_contract_without_financial_work()
    {
        await using var env = await TestEnvironment.CreateAsync();
        var controller = env.CreateController();
        const string query = "unmatched";
        const string body = """{"order_id":"unmatched","invoice":"no-invoice","invoice_id":"no-invoice","payment_id":"absent"}""";
        AttachBody(controller, body, "X-HooshPay-Signature", SignSortedSha256(body, env.HooshIpnSecret));
        Assert.IsType<NotFoundObjectResult>(await controller.ReceiveHooshPay(default));
        AttachBody(controller, body, "x-nowpayments-sig", SignSortedSha512(body, env.NowIpnSecret));
        Assert.IsType<NotFoundObjectResult>(await controller.Receive(default));
        Assert.IsType<NotFoundObjectResult>(await controller.ReceiveTetraminator(query));
        Assert.IsType<BadRequestObjectResult>(await controller.ReceiveTetraminator(query, default, "another"));

        var payment = TetraminatorPaymentInfo.CreateWalletCharge(610, 100_000, "https://merchant.example/callback", 610);
        payment.OrderId = "not-paid";
        payment.PayId = "payment-at-provider";
        await using (var seed = env.Users.CreateDbContext())
        {
            seed.TetraminatorPaymentInfos.Add(payment);
            await seed.SaveChangesAsync();
        }
        Assert.IsType<AcceptedResult>(await controller.ReceiveTetraminator(null, default, payment.OrderId));
        await using var db = env.Users.CreateDbContext();
        Assert.Empty(await db.WalletLedgerEntries.ToListAsync());
        Assert.Empty(await db.PaymentSettlementNotifications.ToListAsync());
        Assert.False((await db.TetraminatorPaymentInfos.SingleAsync()).IsAddedToBalance);
        await using var auth = env.CredentialsFactory.CreateDbContext();
        Assert.Empty(await auth.WalletOperations.ToListAsync());
    }

    /// <summary>An ambiguous create is reconciled by the original payment hash, even when both public triggers arrive together.</summary>
    /// <returns>Completes after one inquiry, one wallet receipt, one ledger projection and one delivery intent.</returns>
    /// <remarks>Neither trigger provides an amount or authorizes creation. The fake HTTP client permits only the check-invoice route.</remarks>
    [Fact]
    public async Task UniquePay_return_and_provider_callback_share_one_authoritative_inquiry_after_create_timeout()
    {
        await using var env = await TestEnvironment.CreateAsync();
        await env.Credentials.AddEmptyUser(602);
        var payment = UniquePayPaymentInfo.CreateWalletCharge(602, 602, 100_000, 12m);
        payment.HashId = "synthetic-hash";
        payment.BotId = "main";
        payment.CreationState = UniquePayCreationStates.Ambiguous;
        await using (var db = env.Users.CreateDbContext())
        {
            db.UniquePayPaymentInfos.Add(payment);
            await db.SaveChangesAsync();
        }

        var config = new ConfigurationBuilder().AddConfiguration(env.Config).AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["UniquePayBusinessToken"] = "synthetic-only", ["UniquePayBaseUrl"] = "https://unique.example",
            ["UniquePayInquiryRetryCount"] = "0"
        }).Build();
        int count = 0;
        using var http = new HttpClient(new DelegateHandler(async (request, token) =>
        {
            Assert.EndsWith("/api/check-invoice", request.RequestUri!.AbsolutePath);
            Assert.Contains(payment.HashId, await request.Content!.ReadAsStringAsync(token));
            Interlocked.Increment(ref count);
            return JsonOk(new
            {
                status = true, code = 200, hashId = payment.HashId, refId = "receipt",
                invoice = new { id = "receipt", amount = 100_000, fee = 12_000, payableAmount = 112_500,
                    uniqueAmount = 500, currency = "IRT", feePayer = "user", isPaid = true }
            });
        }));
        await using var provider = new ServiceCollection().AddSingleton(env.UniqueSettlement).BuildServiceProvider();
        using var inquiry = new UniquePayReconciliationHostedService(config, env.Users, new UniquePay(config, http),
            provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<UniquePayReconciliationHostedService>.Instance);
        var browser = env.CreateController(inquiry);
        var webhook = env.CreateController(inquiry);
        Assert.IsType<NotFoundObjectResult>(await browser.ReceiveUniquePayReturn("unknown", default));
        Assert.Equal(0, count);
        var results = await Task.WhenAll(
            Task.Run(() => browser.ReceiveUniquePayReturn(payment.HashId, default)),
            Task.Run(() => webhook.ReceiveUniquePayCallback(payment.HashId, default)));
        Assert.All(results, result => Assert.IsType<OkObjectResult>(result));
        Assert.Equal(1, count);
        Assert.Equal(100_000, await env.Credentials.GetAccountBalance(602));
        await using var users = env.Users.CreateDbContext();
        var stored = await users.UniquePayPaymentInfos.SingleAsync();
        Assert.True(stored.IsAddedToBalance);
        Assert.Equal("receipt", stored.RefId);
        Assert.Equal(UniquePayCreationStates.Created, stored.CreationState);
        Assert.Single(await users.WalletLedgerEntries.ToListAsync());
        Assert.Single(await users.PaymentSettlementNotifications.ToListAsync());
        await using var auth = env.CredentialsFactory.CreateDbContext();
        Assert.Single(await auth.WalletOperations.ToListAsync());
    }

    /// <summary>Out-of-order and unrelated Tetraminator responses cannot revoke or invent successful funding.</summary>
    /// <remarks>One persisted PayId and one amount in toman must survive all four observations unchanged.</remarks>
    [Fact]
    public void Tetraminator_inquiry_matches_before_applying_and_does_not_downgrade_paid_evidence()
    {
        var row = new TetraminatorPaymentInfo { PayId = "original", AmountToman = 70_000, PaymentStatus = "pending" };
        var other = new TetraminatorInquiryResponse { Status = true, PaymentStatus = "paid", Amount = 70_000, PayId = "other" };
        Assert.False(row.Apply(other).IsVerified);
        Assert.Equal("pending", row.PaymentStatus);
        Assert.Null(row.PaidAtUtc);
        var genuine = new TetraminatorInquiryResponse { Status = true, PaymentStatus = "paid", Amount = 70_000, PayId = "original" };
        Assert.True(row.Apply(genuine).IsVerified);
        var paidAt = row.PaidAtUtc;
        Assert.NotNull(paidAt);
        genuine.PaymentStatus = "pending";
        Assert.False(row.Apply(genuine).IsVerified);
        Assert.False(row.Apply(other).IsVerified);
        Assert.Equal("paid", row.PaymentStatus);
        Assert.Equal(paidAt, row.PaidAtUtc);
        Assert.Equal(4, row.InquiryAttemptCount);
        Assert.Null(row.ErrorCode);
    }

    /// <summary>Neither lookup nor Verify may replace the HooshPay invoice that a user or operator asked to check.</summary>
    /// <param name="fault">One inconsistent response field, or null for a genuine invoice transitioning from pending to paid.</param>
    /// <returns>A task after verifying HTTP targets, immutable stored terms and the authorization decision.</returns>
    /// <remarks>A different GET uid must never be used to issue a second request. A stale paid marker is not provider proof.</remarks>
    [Theory]
    [InlineData(null)]
    [InlineData("get")]
    [InlineData("uid")]
    [InlineData("price")]
    [InlineData("fee")]
    [InlineData("order")]
    [InlineData("status")]
    [InlineData("paid")]
    [InlineData("success")]
    public async Task Hoosh_manual_check_preserves_original_invoice_and_fee_terms(string? fault)
    {
        var calls = 0;
        using var http = new HttpClient(new DelegateHandler((request, _) =>
        {
            var verify = request.Method == HttpMethod.Post;
            calls++;
            Assert.EndsWith(verify ? "/invoices/original/verify" : "/invoices/original", request.RequestUri!.AbsolutePath);
            return Task.FromResult(JsonOk(new { success = !verify || fault != "success", paid = verify && fault != "paid",
                status = verify && fault != "status" ? "paid" : "pending", data = new
                {
                    uid = fault == (verify ? "uid" : "get") ? "other" : "original",
                    order_id = verify && fault == "order" ? "different" : "local-order",
                    amount = verify && fault == "price" ? 90_000 : 60_000,
                    fee_mode = "buyer", fee_percent = 12, fee_amount = verify && fault == "fee" ? 8_000 : 7_200,
                    payable_amount = 67_200, merchant_credit = 60_000, status = verify ? "paid" : "pending"
                }
            }));
        }));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["HooshPayApiKey"] = "fixture", ["HooshPayBaseUrl"] = "https://example.invalid"
        }).Build();
        var row = new HooshPayPaymentInfo
        {
            InvoiceUid = "original", OrderId = "local-order", AmountToman = 60_000, FeeMode = "buyer",
            FeePercent = 12, FeeAmountToman = 7_200, PayableAmountToman = 67_200, MerchantCreditToman = 60_000,
            PaymentStatus = "pending"
        };
        var proof = await new HooshPay(config, http).CheckIssuedInvoiceAsync(row, default);
        Assert.Equal(fault == "get" ? 1 : 2, calls);
        Assert.Equal(fault == null, proof.IsVerified);
        Assert.Equal("original", row.InvoiceUid);
        Assert.Equal(60_000, row.AmountToman);
        Assert.Equal(7_200, row.FeeAmountToman);
        Assert.Equal(fault == null ? "paid" : "pending", row.PaymentStatus);
        Assert.Equal(fault == null, row.PaidAtUtc.HasValue);
    }

    /// <summary>Conflicting provider identity must not replace an ambiguous create or settle a different invoice.</summary>
    /// <param name="saved">Provider reference known before inquiry, or null after a lost create response.</param>
    /// <param name="echo">Optional merchant hash returned by the synthetic provider.</param>
    /// <param name="rootRef">Provider reference in the response envelope, not a local payment id.</param>
    /// <param name="nested">Provider id associated with the actual invoice amount.</param>
    /// <param name="expired">True for a contradictory expired response, false for a paid response.</param>
    /// <param name="reason">Expected safe correlation failure; no personal or financial identifiers.</param>
    /// <returns>Completes after both databases prove zero credit, ledger and notification writes.</returns>
    /// <remarks>The invoice terms match exactly: checking only amount or trusting a root reference would settle it.</remarks>
    [Theory]
    [InlineData("p1", "h1", "p1", "p2", false, "provider_ref_id_mismatch")]
    [InlineData(null, "h1", "p1", "p2", false, "provider_ref_id_mismatch")]
    [InlineData(null, "other", "p1", "p1", true, "provider_hash_id_mismatch")]
    [InlineData(null, "other", "p1", "p1", false, "provider_hash_id_mismatch")]
    public async Task UniquePay_invalid_identity_cannot_bind_or_settle_an_invoice(
        string? saved, string echo, string rootRef, string nested, bool expired, string reason)
    {
        await using var env = await TestEnvironment.CreateAsync();
        await env.Credentials.AddEmptyUser(603);
        var payment = UniquePayPaymentInfo.CreateWalletCharge(603, 603, 100_000, 12m);
        payment.HashId = "h1";
        payment.BotId = "main";
        payment.RefId = saved;
        payment.CreationState = saved is null ? UniquePayCreationStates.Ambiguous : UniquePayCreationStates.Created;
        await using (var db = env.Users.CreateDbContext())
        {
            db.UniquePayPaymentInfos.Add(payment);
            await db.SaveChangesAsync();
        }
        var config = new ConfigurationBuilder().AddConfiguration(env.Config).AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["UniquePayBusinessToken"] = "synthetic-only", ["UniquePayBaseUrl"] = "https://unique.example",
            ["UniquePayInquiryRetryCount"] = "0"
        }).Build();
        using var http = new HttpClient(new DelegateHandler((request, _) =>
        {
            Assert.EndsWith("/api/check-invoice", request.RequestUri!.AbsolutePath);
            return Task.FromResult(JsonOk(new
            {
                status = true, code = 200, hashId = echo, refId = rootRef,
                invoice = new { id = nested, amount = 100_000, fee = 12_000, payableAmount = 112_500,
                    uniqueAmount = 500, currency = "IRT", feePayer = "user", isPaid = !expired, isExpired = expired }
            }));
        }));
        await using var provider = new ServiceCollection().AddSingleton(env.UniqueSettlement).BuildServiceProvider();
        using var inquiry = new UniquePayReconciliationHostedService(config, env.Users, new UniquePay(config, http),
            provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<UniquePayReconciliationHostedService>.Instance);
        await inquiry.ReconcileProviderTriggerAsync(payment.Id, "callback");
        Assert.Equal(0, await env.Credentials.GetAccountBalance(603));
        await using var users = env.Users.CreateDbContext();
        var result = await users.UniquePayPaymentInfos.SingleAsync();
        Assert.Equal(reason, result.ErrorCode);
        Assert.Equal(saved, result.RefId);
        Assert.Equal(payment.CreationState, result.CreationState);
        Assert.Null(result.ProviderAmountToman);
        Assert.Null(result.PaidAtUtc);
        Assert.False(result.IsAddedToBalance);
        Assert.Equal(1, result.InquiryAttemptCount);
        Assert.Empty(await users.WalletLedgerEntries.ToListAsync());
        Assert.Empty(await users.PaymentSettlementNotifications.ToListAsync());
        await using var auth = env.CredentialsFactory.CreateDbContext();
        Assert.Empty(await auth.WalletOperations.ToListAsync());
    }

    /// <summary>UniquePay may omit an id, but a container, decimal or boolean cannot become a provider key.</summary>
    /// <param name="value">Malformed JSON value in either provider reference field.</param>
    /// <param name="nested">True to corrupt invoice.id instead of the top-level refId.</param>
    /// <returns>A task after a single isolated provider request is rejected as malformed.</returns>
    /// <remarks>Do not silently prefer the other, apparently matching reference.</remarks>
    [Theory]
    [InlineData("{}", false)]
    [InlineData("[]", true)]
    [InlineData("2.5", false)]
    [InlineData("true", true)]
    public async Task UniquePay_non_scalar_or_non_integral_invoice_ids_are_malformed(string value, bool nested)
    {
        var id = JToken.Parse(value);
        var body = new JObject
        {
            ["status"] = true, ["code"] = 200, ["hashId"] = "h1",
            ["refId"] = nested ? new JValue("p1") : id,
            ["invoice"] = new JObject { ["id"] = nested ? id : new JValue("p1") }
        };
        using var http = new HttpClient(new DelegateHandler((_, _) => Task.FromResult(JsonOk(body))));
        var gateway = new UniquePayGatewayClient(new("fixture", "https://example.invalid", 10, 0), http);
        await Assert.ThrowsAsync<UniquePayApiException>(() => gateway.CheckInvoiceAsync("h1"));
    }

    /// <summary>Only a matching merchant hash or an already-bound provider id can correlate a paid detail.</summary>
    /// <param name="saved">Original local provider reference, absent after an ambiguous create.</param>
    /// <param name="echo">Optional merchant hash supplied in the inquiry response.</param>
    /// <param name="expected">Whether at least one independent correlation key exists.</param>
    /// <remarks>Invoice identity is numeric here to cover both provider reference encodings.</remarks>
    [Theory]
    [InlineData("701", null, true)]
    [InlineData(null, "h1", true)]
    [InlineData(null, null, false)]
    public void UniquePay_requires_an_independent_reference(string? saved, string? echo, bool expected)
    {
        var payment = UniquePayPaymentInfo.CreateWalletCharge(10, 10, 100_000, 12m);
        payment.HashId = "h1";
        payment.RefId = saved;
        var response = new UniquePayCheckInvoiceResponse
        {
            Status = true, Code = 200, HashId = echo,
            Invoice = new UniquePayInvoiceData
            {
                IdValue = new JValue(701), FeePayer = "buyer", Currency = "IRT", Amount = 112_000, Fee = 12_000, IsPaid = true
            }
        };
        var observation = payment.Apply(response, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(expected, observation.Verified);
        Assert.Equal(expected ? "701" : null, payment.RefId);
        Assert.Equal(expected, payment.PaidAtUtc.HasValue);
        Assert.Equal(!expected, payment.NextInquiryAtUtc.HasValue);
    }

    /// <summary>Races webhook, inquiry, and admin settlement concurrently across all five gateways and asserts exactly one credit per invoice.</summary>
    /// <returns>Completes after the isolated stores show five distinct receipts, ledger entries and intents.</returns>
    /// <remarks>Different triggers for one payment must converge on the same receipt before delivery is scheduled.</remarks>
    [Fact]
    public async Task Concurrent_webhook_inquiry_and_admin_verification_produce_one_financial_outcome_per_gateway()
    {
        await using var env = await TestEnvironment.CreateAsync(tetraPaidResponse: true);
        await env.Credentials.AddEmptyUser(601);

        // Seed one wallet charge per gateway for user 601 (100,000 toman each = 500,000 expected total).
        var tm = TetraminatorPaymentInfo.CreateWalletCharge(601, 100_000, "https://merchant.example/tm?order_id=tm-race", 601);
        tm.OrderId = "tm-race"; tm.PayId = "pay-tm-race"; tm.BotId = "main"; tm.LastInquiryAtUtc = DateTime.UtcNow; tm.ErrorCode = "provider_not_paid";

        var hp = HooshPayPaymentInfo.CreateWalletCharge(601, 100_000, "https://merchant.example/hp", "https://t.me/bot", 601);
        hp.OrderId = "hp-race"; hp.InvoiceUid = "uid-hp-race"; hp.BotId = "main"; hp.PaymentStatus = HooshPayStatuses.Pending;
        hp.PayableAmountToman = 102_000; hp.FeeAmountToman = 2_000; hp.MerchantCreditToman = 100_000;

        var up = UniquePayPaymentInfo.CreateWalletCharge(601, 601, 100_000, 12m);
        up.HashId = "up-race"; up.RefId = "ref-up-race"; up.BotId = "main";
        up.PaymentStatus = UniquePayStatuses.Paid; up.PaidAtUtc = DateTime.UtcNow;

        var ap = AtlasPayPaymentInfo.CreateWalletCharge(601, 601, 100_000);
        ap.MerchantOrderRef = "AtlasPay-race"; ap.ProviderOrderId = 777; ap.TrackingCode = "trk-777";
        ap.TotalAmountToman = 100_111; ap.BotId = "main"; ap.CreationState = AtlasPayCreationStates.Created;
        ap.ProviderStatus = "confirmed"; ap.PaidAtUtc = DateTime.UtcNow;

        var np = SwapinoPaymentInfo.CreateCryptoCharge(601, 100_000, "https://merchant.example/np", 601, "usdtbsc");
        np.OrderId = "np-race"; np.InvoiceId = "inv-np-race"; np.BaseAmount = 1.0m; np.BotId = "main";
        // The user previously confirmed a real half payment. A full notification can supersede it
        // before the partial handler obtains the gate; the losing path may not issue a second credit.
        np.SetNowPaymentsData(new NowPaymentsPaymentRecordData
        {
            OrderId = np.OrderId, PaymentId = "pay-np-race", InvoiceId = np.InvoiceId, PaymentStatus = "partially_paid",
            PriceAmount = 1m, PriceCurrency = "usdtbsc", PayAmount = 1m, ActuallyPaid = 0.5m
        });

        await using (var db = env.Users.CreateDbContext())
        {
            db.AddRange(tm, hp, up, ap, np);
            await db.SaveChangesAsync();
        }

        // 1) Tetraminator: race legacy-query callback + canonical callback + admin provisional concurrently.
        var tmCb1 = env.CreateController();
        var tmCb2 = env.CreateController();
        await Task.WhenAll(
            Task.Run(() => tmCb1.ReceiveTetraminator(null!, default, legacyOrderId: "tm-race")),
            Task.Run(() => tmCb2.ReceiveTetraminator("tm-race", default)),
            Task.Run(() => env.TetraSettlement.ApplyProvisionalPaymentAsync(tm, 999)));

        // 2) HooshPay: race 2 signed IPNs + admin provisional concurrently.
        var hpBody = JsonConvert.SerializeObject(new
        {
            @event = "invoice.paid", invoice = "uid-hp-race", order_id = "hp-race",
            status = "paid", amount = 100_000, payable_amount = 102_000, merchant_credit = 100_000,
            fee_amount = 2_000, fee_mode = "buyer"
        });
        var hpSig = SignSortedSha256(hpBody, env.HooshIpnSecret);
        var hpCb1 = env.CreateController(); AttachBody(hpCb1, hpBody, "X-HooshPay-Signature", hpSig);
        var hpCb2 = env.CreateController(); AttachBody(hpCb2, hpBody, "X-HooshPay-Signature", hpSig);
        await Task.WhenAll(
            Task.Run(() => hpCb1.ReceiveHooshPay(default)),
            Task.Run(() => hpCb2.ReceiveHooshPay(default)),
            Task.Run(() => env.HooshSettlement.ApplyProvisionalWalletPaymentAsync(hp, 999)));

        // 3) UniquePay: race official inquiry settlement + duplicate official + admin provisional.
        await Task.WhenAll(
            Task.Run(() => env.UniqueSettlement.ApplyOfficialPaymentAsync(up, "callback")),
            Task.Run(() => env.UniqueSettlement.ApplyOfficialPaymentAsync(up, "inquiry")),
            Task.Run(() => env.UniqueSettlement.ApplyProvisionalPaymentAsync(up, 999)));

        // 4) AtlasPay: race official inquiry settlement + duplicate official + admin provisional.
        await Task.WhenAll(
            Task.Run(() => env.AtlasSettlement.ApplyOfficialPaymentAsync(ap, "webhook-inquiry")),
            Task.Run(() => env.AtlasSettlement.ApplyOfficialPaymentAsync(ap, "poll")),
            Task.Run(() => env.AtlasSettlement.ApplyProvisionalPaymentAsync(ap, 999)));

        // 5) NOWPayments: race 2 signed IPNs + partial settlement concurrently.
        var npBody = JsonConvert.SerializeObject(new
        {
            payment_id = "pay-np-race", invoice_id = "inv-np-race", order_id = "np-race",
            payment_status = "finished", price_amount = 1.0m, price_currency = "usdtbsc",
            pay_amount = 1.0m, actually_paid = 1.0m
        });
        var npSig = SignSortedSha512(npBody, env.NowIpnSecret);
        var npCb1 = env.CreateController(); AttachBody(npCb1, npBody, "x-nowpayments-sig", npSig);
        var npCb2 = env.CreateController(); AttachBody(npCb2, npBody, "x-nowpayments-sig", npSig);
        await Task.WhenAll(
            Task.Run(() => npCb1.Receive(default)),
            Task.Run(() => npCb2.Receive(default)),
            Task.Run(() => env.NowSettlement.ApplyPartialPaymentAsync(np, 50_000, "customer-partial")));

        // Exactly ONE credit per gateway across all concurrent triggers!
        // For NOWPayments, whichever path wins the atomic lock (finished=100,000 or partial=50,000)
        // must lock out the competing paths so only one credit occurs.
        await using var credDb = env.CredentialsFactory.CreateDbContext();
        var ops = await credDb.WalletOperations.Where(x => x.TelegramUserId == 601).ToListAsync();
        Assert.Equal(5, ops.Count);
        Assert.Single(ops, x => x.OperationKey.StartsWith("payment:tetraminator:", StringComparison.Ordinal));
        Assert.Single(ops, x => x.OperationKey.StartsWith("payment:hooshpay:", StringComparison.Ordinal));
        Assert.Single(ops, x => x.OperationKey.StartsWith("payment:uniquepay:", StringComparison.Ordinal));
        Assert.Single(ops, x => x.OperationKey.StartsWith("payment:atlaspay:", StringComparison.Ordinal));
        var nowOp = Assert.Single(ops, x => x.OperationKey.StartsWith("payment:nowpayments:", StringComparison.Ordinal));
        Assert.Contains(nowOp.AmountToman, new long[] { 50_000, 100_000 });
        Assert.Equal(400_000 + nowOp.AmountToman, await env.Credentials.GetAccountBalance(601));
        await using var userDb = env.Users.CreateDbContext();
        Assert.Equal(5, await userDb.WalletLedgerEntries.CountAsync(x => x.TelegramUserId == 601));
        Assert.Equal(5, await userDb.PaymentSettlementNotifications.CountAsync(x => x.TelegramUserId == 601));
    }

    /// <summary>Verifies fail-closed evidence, fee-contract, webhook-binding, and failure-classification policies across all five gateways.</summary>
    [Fact]
    public void Verification_webhook_and_classification_policies_enforce_fail_closed_evidence_across_all_five_gateways()
    {
        // Tetraminator verification evidence.
        Assert.True(TetraminatorVerificationPolicy.VerifyInquiry("pay-1", 100_000, true, "pay-1", 100_000, "paid").IsVerified);
        Assert.Equal("provider_not_paid", TetraminatorVerificationPolicy.VerifyInquiry("pay-1", 100_000, true, "pay-1", 100_000, "pending").ErrorCode);
        Assert.Equal("provider_inquiry_unsuccessful", TetraminatorVerificationPolicy.VerifyInquiry("pay-1", 100_000, false, "pay-1", 100_000, "paid").ErrorCode);
        Assert.Equal("provider_pay_id_mismatch", TetraminatorVerificationPolicy.VerifyInquiry("pay-1", 100_000, true, "pay-other", 100_000, "paid").ErrorCode);
        Assert.Equal("provider_amount_mismatch", TetraminatorVerificationPolicy.VerifyInquiry("pay-1", 100_000, true, "pay-1", 99_999, "paid").ErrorCode);

        // HooshPay verification evidence (buyer vs merchant fee modes + strict vs relaxed stored fee contract).
        Assert.True(HooshPayVerificationPolicy.IsFinalFailureStatus("expired"));
        Assert.True(HooshPayVerificationPolicy.IsFinalFailureStatus("cancelled"));
        Assert.True(HooshPayVerificationPolicy.IsFinalFailureStatus("failed"));
        Assert.False(HooshPayVerificationPolicy.IsFinalFailureStatus("paid"));
        Assert.True(HooshPayVerificationPolicy.VerifyEvidence("ord-1", "uid-1", 100_000, "buyer", 102_000, 100_000, 2_000, 2m,
            true, "ord-1", "uid-1", 100_000, "buyer", 102_000, 100_000, 2_000, 2m, "paid", true, requireStrictStoredFeeContract: true).IsVerified);
        Assert.Equal("provider_response_invalid", HooshPayVerificationPolicy.VerifyEvidence("ord-1", "uid-1", 100_000, "buyer", 102_000, 100_000, 2_000, 2m,
            false, "ord-1", "uid-1", 100_000, "buyer", 102_000, 100_000, 2_000, 2m, "paid", true, requireStrictStoredFeeContract: true).ErrorCode);
        Assert.Equal("provider_not_paid", HooshPayVerificationPolicy.VerifyEvidence("ord-1", "uid-1", 100_000, "buyer", 102_000, 100_000, 2_000, 2m,
            true, "ord-1", "uid-1", 100_000, "buyer", 102_000, 100_000, 2_000, 2m, "pending", false, requireStrictStoredFeeContract: true).ErrorCode);
        Assert.Equal("provider_invoice_uid_mismatch", HooshPayVerificationPolicy.VerifyEvidence("ord-1", "uid-1", 100_000, "buyer", 102_000, 100_000, 2_000, 2m,
            true, "ord-1", "uid-2", 100_000, "buyer", 102_000, 100_000, 2_000, 2m, "paid", true, requireStrictStoredFeeContract: true).ErrorCode);
        Assert.Equal("provider_order_id_mismatch", HooshPayVerificationPolicy.VerifyEvidence("ord-1", "uid-1", 100_000, "buyer", 102_000, 100_000, 2_000, 2m,
            true, "ord-2", "uid-1", 100_000, "buyer", 102_000, 100_000, 2_000, 2m, "paid", true, requireStrictStoredFeeContract: true).ErrorCode);
        Assert.Equal("provider_amount_mismatch", HooshPayVerificationPolicy.VerifyEvidence("ord-1", "uid-1", 100_000, "buyer", 102_000, 100_000, 2_000, 2m,
            true, "ord-1", "uid-1", 101_000, "buyer", 102_000, 100_000, 2_000, 2m, "paid", true, requireStrictStoredFeeContract: true).ErrorCode);
        Assert.Equal("provider_fee_mismatch", HooshPayVerificationPolicy.VerifyEvidence("ord-1", "uid-1", 100_000, "buyer", 102_000, 100_000, 2_000, 2m,
            true, "ord-1", "uid-1", 100_000, "merchant", 102_000, 100_000, 2_000, 2m, "paid", true, requireStrictStoredFeeContract: true).ErrorCode);
        Assert.Equal("provider_fee_mismatch", HooshPayVerificationPolicy.VerifyEvidence("ord-1", "uid-1", 100_000, "buyer", 102_000, 100_000, 2_000, 2m,
            true, "ord-1", "uid-1", 100_000, "buyer", 103_000, 100_000, 2_000, 2m, "paid", true, requireStrictStoredFeeContract: true).ErrorCode);
        Assert.Equal("provider_fee_mismatch", HooshPayVerificationPolicy.VerifyEvidence("ord-1", "uid-1", 100_000, "buyer", 102_000, 100_000, 2_000, 0m,
            true, "ord-1", "uid-1", 100_000, "buyer", 103_000, 100_000, 2_000, 0m, "paid", null, requireStrictStoredFeeContract: false).ErrorCode);

        // UniquePay verification evidence (IRT/toman, user/buyer/owner fee payer, exact credit amount, terminal mapping).
        Assert.Equal("expired", UniquePayVerificationPolicy.MapProviderTerminalStatus(false, true, null, null, null, null));
        Assert.Equal("cancelled", UniquePayVerificationPolicy.MapProviderTerminalStatus(false, false, null, true, null, null));
        Assert.Equal("failed", UniquePayVerificationPolicy.MapProviderTerminalStatus(false, false, false, false, "rejected", null));
        Assert.Null(UniquePayVerificationPolicy.MapProviderTerminalStatus(true, true, true, true, "failed", "failed"));
        Assert.True(UniquePayVerificationPolicy.IsTerminalStatus("expired"));
        Assert.False(UniquePayVerificationPolicy.IsTerminalStatus("paid"));

        Assert.True(UniquePayVerificationPolicy.VerifyInquiry("h1", "r1", 100_000, 12m, true, 200, true, "h1", "r1", "r1", "IRT", "user", 100_000, 12_000, 112_500, 500, true).IsVerified);
        Assert.True(UniquePayVerificationPolicy.VerifyInquiry("h1", "r1", 100_000, 12m, true, 200, true, "h1", "r1", "r1", "toman", "buyer", 112_000, 12_000, null, null, true).IsVerified);
        Assert.Equal("provider_inquiry_unsuccessful", UniquePayVerificationPolicy.VerifyInquiry("h1", "r1", 100_000, 12m, false, 200, true, "h1", "r1", "r1", "IRT", "user", 100_000, 12_000, 112_500, 500, true).ErrorCode);
        Assert.Equal("provider_not_paid", UniquePayVerificationPolicy.VerifyInquiry("h1", "r1", 100_000, 12m, true, 200, true, "h1", "r1", "r1", "IRT", "user", 100_000, 12_000, 112_500, 500, false).ErrorCode);
        Assert.Equal("provider_hash_id_mismatch", UniquePayVerificationPolicy.VerifyInquiry("h1", "r1", 100_000, 12m, true, 200, true, "h2", "r1", "r1", "IRT", "user", 100_000, 12_000, 112_500, 500, true).ErrorCode);
        Assert.Equal("provider_ref_id_mismatch", UniquePayVerificationPolicy.VerifyInquiry("h1", "r1", 100_000, 12m, true, 200, true, "h1", "r2", "r1", "IRT", "user", 100_000, 12_000, 112_500, 500, true).ErrorCode);
        Assert.Equal("provider_invoice_identity_missing", UniquePayVerificationPolicy.VerifyInquiry("h1", null, 100_000, 12m, true, 200, true, "h1", null, null, "IRT", "user", 100_000, 12_000, 112_500, 500, true).ErrorCode);
        Assert.Equal("provider_currency_mismatch", UniquePayVerificationPolicy.VerifyInquiry("h1", "r1", 100_000, 12m, true, 200, true, "h1", "r1", "r1", "USD", "user", 100_000, 12_000, 112_500, 500, true).ErrorCode);
        Assert.Equal("provider_fee_payer_mismatch", UniquePayVerificationPolicy.VerifyInquiry("h1", "r1", 100_000, 12m, true, 200, true, "h1", "r1", "r1", "IRT", "other", 100_000, 12_000, 112_500, 500, true).ErrorCode);
        Assert.Equal("provider_fee_mismatch", UniquePayVerificationPolicy.VerifyInquiry("h1", "r1", 100_000, 12m, true, 200, true, "h1", "r1", "r1", "IRT", "user", 100_000, 5_000, 105_500, 500, true).ErrorCode);
        Assert.Equal("provider_base_amount_mismatch", UniquePayVerificationPolicy.VerifyInquiry("h1", "r1", 100_000, 12m, true, 200, true, "h1", "r1", "r1", "IRT", "user", 101_000, 12_000, 113_500, 500, true).ErrorCode);
        Assert.Equal("provider_payable_amount_mismatch", UniquePayVerificationPolicy.VerifyInquiry("h1", "r1", 100_000, 12m, true, 200, true, "h1", "r1", "r1", "IRT", "user", 100_000, 12_000, 113_000, 500, true).ErrorCode);

        // AtlasPay verification evidence + webhook binding + cooldown + failure classification.
        Assert.True(AtlasPayVerificationPolicy.VerifyAutomaticSettlement(77, "AtlasPay-1", "trk-1", 100_111, true, 77, "AtlasPay-1", "trk-1", 100_111, "confirmed", true, false).IsVerified);
        Assert.Equal("provider_response_invalid", AtlasPayVerificationPolicy.VerifyAutomaticSettlement(77, "AtlasPay-1", "trk-1", 100_111, false, 77, "AtlasPay-1", "trk-1", 100_111, "confirmed", true, false).ErrorCode);
        Assert.Equal("provider_order_id_mismatch", AtlasPayVerificationPolicy.VerifyAutomaticSettlement(77, "AtlasPay-1", "trk-1", 100_111, true, 78, "AtlasPay-1", "trk-1", 100_111, "confirmed", true, false).ErrorCode);
        Assert.Equal("merchant_order_ref_mismatch", AtlasPayVerificationPolicy.VerifyAutomaticSettlement(77, "AtlasPay-1", "trk-1", 100_111, true, 77, "AtlasPay-2", "trk-1", 100_111, "confirmed", true, false).ErrorCode);
        Assert.Equal("tracking_code_mismatch", AtlasPayVerificationPolicy.VerifyAutomaticSettlement(77, "AtlasPay-1", "trk-1", 100_111, true, 77, "AtlasPay-1", "trk-2", 100_111, "confirmed", true, false).ErrorCode);
        Assert.Equal("total_amount_mismatch", AtlasPayVerificationPolicy.VerifyAutomaticSettlement(77, "AtlasPay-1", "trk-1", 100_111, true, 77, "AtlasPay-1", "trk-1", 100_222, "confirmed", true, false).ErrorCode);
        Assert.Equal("unknown_provider_status", AtlasPayVerificationPolicy.VerifyAutomaticSettlement(77, "AtlasPay-1", "trk-1", 100_111, true, 77, "AtlasPay-1", "trk-1", 100_111, "mystery", true, false).ErrorCode);
        Assert.Equal("provider_not_paid", AtlasPayVerificationPolicy.VerifyAutomaticSettlement(77, "AtlasPay-1", "trk-1", 100_111, true, 77, "AtlasPay-1", "trk-1", 100_111, "awaiting_payment", false, false).ErrorCode);
        var manualHold = AtlasPayVerificationPolicy.VerifyAutomaticSettlement(77, "AtlasPay-1", "trk-1", 100_111, true, 77, "AtlasPay-1", "trk-1", 100_111, "confirmed", true, true);
        Assert.False(manualHold.IsVerified);
        Assert.True(manualHold.RequiresManualReview);
        Assert.Equal("requires_manual_delivery", manualHold.ErrorCode);

        var nowUtc = new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(AtlasPayWebhookPolicy.IsStructurallyValid("order.confirmed", 77, "AtlasPay-1", 100_111, "confirmed", nowUtc));
        Assert.False(AtlasPayWebhookPolicy.IsStructurallyValid("order.other", 77, "AtlasPay-1", 100_111, "confirmed", nowUtc));
        Assert.True(AtlasPayWebhookPolicy.MatchesSavedOrder(77, "AtlasPay-1", 100_111, 77, "AtlasPay-1", 100_111));
        Assert.False(AtlasPayWebhookPolicy.MatchesSavedOrder(77, "AtlasPay-1", 100_111, 78, "AtlasPay-1", 100_111));
        Assert.False(AtlasPayWebhookPolicy.MatchesSavedOrder(77, "AtlasPay-1", 100_111, 77, "AtlasPay-2", 100_111));
        Assert.False(AtlasPayWebhookPolicy.MatchesSavedOrder(77, "AtlasPay-1", 100_111, 77, "AtlasPay-1", 100_222));
        Assert.Equal(nowUtc.AddSeconds(10), AtlasPayWebhookPolicy.GetInitialNextInquiryUtc(1, nowUtc));
        Assert.Equal(0, AtlasPayWebhookPolicy.GetManualCheckRemainingSeconds(null, 30, nowUtc));
        Assert.Equal(15, AtlasPayWebhookPolicy.GetManualCheckRemainingSeconds(nowUtc.AddSeconds(-15), 30, nowUtc));
        Assert.Equal(30, AtlasPayWebhookPolicy.GetManualCheckRemainingSeconds(nowUtc.AddSeconds(5), 30, nowUtc));

        Assert.True(AtlasPayFailureClassification.IsTransientHttpStatus(503));
        Assert.True(AtlasPayFailureClassification.IsTransientHttpStatus(429));
        Assert.False(AtlasPayFailureClassification.IsTransientHttpStatus(400));
        Assert.True(AtlasPayFailureClassification.IsDefinitiveCreateHttpStatus(400));
        Assert.True(AtlasPayFailureClassification.IsDefinitiveCreateHttpStatus(401));
        Assert.False(AtlasPayFailureClassification.IsDefinitiveCreateHttpStatus(503));
        Assert.Equal("provider_auth_failed", AtlasPayFailureClassification.ToReasonCode(401, false));
        Assert.Equal("provider_order_not_found", AtlasPayFailureClassification.ToReasonCode(404, false));
        Assert.Equal("provider_input_rejected", AtlasPayFailureClassification.ToReasonCode(400, false));
        Assert.Equal("provider_unavailable", AtlasPayFailureClassification.ToReasonCode(503, true));
        Assert.Equal("provider_check_failed", AtlasPayFailureClassification.ToReasonCode(418, false));

        // NOWPayments verification evidence (including full crypto transfer enforcement for owner recovery).
        Assert.True(NowPaymentsVerificationPolicy.IsPartiallyPaidStatus("partially_paid"));
        Assert.True(NowPaymentsVerificationPolicy.IsFinalFailureStatus("expired"));
        Assert.True(NowPaymentsVerificationPolicy.VerifyEvidence("ord-1", "inv-1", "pay-1", 2.5m, "usdtbsc",
            "ord-1", "inv-1", "pay-1", 2.5m, "usdtbsc", "finished", 2.5m, 2.5m, requireFullCryptoTransfer: true).IsVerified);
        Assert.Equal("provider_not_paid", NowPaymentsVerificationPolicy.VerifyEvidence("ord-1", "inv-1", "pay-1", 2.5m, "usdtbsc",
            "ord-1", "inv-1", "pay-1", 2.5m, "usdtbsc", "waiting", 2.5m, 2.5m, requireFullCryptoTransfer: true).ErrorCode);
        Assert.Equal("provider_order_id_mismatch", NowPaymentsVerificationPolicy.VerifyEvidence("ord-1", "inv-1", "pay-1", 2.5m, "usdtbsc",
            "ord-2", "inv-1", "pay-1", 2.5m, "usdtbsc", "finished", 2.5m, 2.5m, requireFullCryptoTransfer: true).ErrorCode);
        Assert.Equal("provider_invoice_id_mismatch", NowPaymentsVerificationPolicy.VerifyEvidence("ord-1", "inv-1", "pay-1", 2.5m, "usdtbsc",
            "ord-1", "inv-2", "pay-1", 2.5m, "usdtbsc", "finished", 2.5m, 2.5m, requireFullCryptoTransfer: true).ErrorCode);
        Assert.Equal("provider_payment_id_mismatch", NowPaymentsVerificationPolicy.VerifyEvidence("ord-1", "inv-1", "pay-1", 2.5m, "usdtbsc",
            "ord-1", "inv-1", "pay-2", 2.5m, "usdtbsc", "finished", 2.5m, 2.5m, requireFullCryptoTransfer: true).ErrorCode);
        Assert.Equal("provider_currency_mismatch", NowPaymentsVerificationPolicy.VerifyEvidence("ord-1", "inv-1", "pay-1", 2.5m, "usdtbsc",
            "ord-1", "inv-1", "pay-1", 2.5m, "trx", "finished", 2.5m, 2.5m, requireFullCryptoTransfer: true).ErrorCode);
        Assert.Equal("provider_amount_mismatch", NowPaymentsVerificationPolicy.VerifyEvidence("ord-1", "inv-1", "pay-1", 2.5m, "usdtbsc",
            "ord-1", "inv-1", "pay-1", 2.0m, "usdtbsc", "finished", 2.5m, 2.5m, requireFullCryptoTransfer: true).ErrorCode);
        Assert.Equal("provider_not_paid", NowPaymentsVerificationPolicy.VerifyEvidence("ord-1", "inv-1", "pay-1", 2.5m, "usdtbsc",
            "ord-1", "inv-1", "pay-1", 2.5m, "usdtbsc", "finished", 2.5m, 2.0m, requireFullCryptoTransfer: true).ErrorCode);
    }

    /// <summary>Checks that a buyer's partial offer still equals the latest verified transfer under the invoice lease.</summary>
    /// <param name="status">Current provider status after a possible concurrent webhook.</param>
    /// <param name="offered">Toman quoted to the buyer before the concurrent check.</param>
    /// <param name="accepted">Only the matching half of the original 100,000 toman wallet invoice can settle.</param>
    /// <returns>Completes after checking the isolated wallet, durable journal and notification count.</returns>
    /// <remarks>A stale partial request must not beat a full or cancelled observation to the ledger.
    /// Conversely, full confirmation after accepted partial credit must not erase its referral exclusion.</remarks>
    [Theory]
    [InlineData("waiting", 50_000, false)]
    [InlineData("finished", 50_000, false)]
    [InlineData("partially_paid", 70_000, false)]
    [InlineData("partially_paid", 50_000, true)]
    public async Task Crypto_partial_offer_is_checked_against_the_persisted_verification(
        string status, long offered, bool accepted)
    {
        await using var env = await TestEnvironment.CreateAsync();
        await env.Credentials.AddEmptyUser(701);
        var np = SwapinoPaymentInfo.CreateCryptoCharge(701, 100_000, "https://merchant.example/np", 701);
        np.SetNowPaymentsData(new NowPaymentsPaymentRecordData
        {
            OrderId = np.OrderId, PaymentId = "p1", InvoiceId = "i1", PaymentStatus = status,
            PriceAmount = 1m, PriceCurrency = "usdtbsc", PayAmount = 1.12m, ActuallyPaid = 0.56m
        });
        await using (var db = env.Users.CreateDbContext())
        {
            db.Add(np);
            await db.SaveChangesAsync();
        }

        var result = await env.NowSettlement.ApplyPartialPaymentAsync(np, offered, "customer-partial");
        Assert.Equal(accepted, result.Status == NowPaymentsSettlementStatus.Applied);
        if (accepted)
        {
            Assert.Equal(NowPaymentsSettlementStatus.AlreadyAdded,
                (await env.NowSettlement.ApplyPartialPaymentAsync(np, offered, "customer-partial")).Status);
            var body = JsonConvert.SerializeObject(new
            {
                payment_id = "p1", invoice_id = "i1", order_id = np.OrderId,
                payment_status = "finished", price_amount = 1m, price_currency = "usdtbsc",
                pay_amount = 1.12m, actually_paid = 1.12m
            });
            var controller = env.CreateController();
            AttachBody(controller, body, "x-nowpayments-sig", SignSortedSha512(body, env.NowIpnSecret));
            Assert.IsType<OkObjectResult>(await controller.Receive(default));
        }
        Assert.Equal(accepted ? 50_000 : 0, await env.Credentials.GetAccountBalance(701));
        await using var verify = env.Users.CreateDbContext();
        Assert.Equal(accepted ? 1 : 0, await verify.WalletLedgerEntries.CountAsync());
        Assert.Equal(accepted ? 1 : 0, await verify.PaymentSettlementNotifications.CountAsync());
        if (accepted)
        {
            var receipt = await verify.SwapinoPaymentInfos.SingleAsync();
            Assert.Equal("partial_settlement", receipt.ErrorCode);
            Assert.Equal(50_000, receipt.AmountToman);
            Assert.Equal("finished", receipt.PaymentStatus);
        }
    }

    /// <summary>Only the original buyer and originating bot may check a wallet invoice, never a sale.</summary>
    /// <remarks>Both stores receive the same synthetic Telegram user. Neither can act on the other's callback.</remarks>
    [Fact]
    public void Wallet_status_buttons_are_bound_to_the_actor_and_store_not_just_the_payment_id()
    {
        var context = new BotContextAccessor();
        const string wallet = TenantBotPaymentPurposes.WalletCharge;
        using var owner = context.Push(new BotRuntimeContext { Config = new() { Id = "first", Type = BotInstanceTypes.Owned } });
        Assert.True(TelegramBotService.OwnsWalletInvoice(701, 701, "first", wallet, null));
        Assert.False(TelegramBotService.OwnsWalletInvoice(701, 702, "first", wallet, null));
        Assert.False(TelegramBotService.OwnsWalletInvoice(701, 701, "first", wallet, 20));
        Assert.False(TelegramBotService.OwnsWalletInvoice(701, 701, "first", TenantBotPaymentPurposes.TenantOrder, null));
        using var tenant = context.Push(new BotRuntimeContext { Config = new() { Id = "second", Type = BotInstanceTypes.Tenant } });
        Assert.False(TelegramBotService.OwnsWalletInvoice(701, 701, "first", wallet, null));
        Assert.False(TelegramBotService.OwnsWalletInvoice(701, 701, null, wallet, null));
        Assert.True(TelegramBotService.OwnsWalletInvoice(701, 701, "second", wallet, null));
    }

    /// <summary>Both wallet and direct checks compare the original quote and identifiers before importing status.</summary>
    /// <param name="direct">True for a tenant sale, which also requires the entire quoted crypto transfer.</param>
    /// <remarks>A known payment id does not permit replacement of an invoice, currency, price or order.</remarks>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Now_inquiry_does_not_import_another_invoice_or_unproven_quote(bool direct)
    {
        var payment = SwapinoPaymentInfo.CreateCryptoCharge(701, 100_000, "https://merchant.example/callback");
        if (direct) payment.PaymentPurpose = TenantBotPaymentPurposes.TenantOrder;
        payment.InvoiceId = "i1";
        payment.PaymentId = "p1";
        payment.BaseAmount = 2.50m;
        var data = payment.GetNowPaymentsData();
        var response = new NowPaymentsPaymentStatusResult
        {
            payment_id = "p1", order_id = payment.OrderId, invoice_id = "i1", price_currency = "usdtbsc",
            price_amount = 2.50m, pay_amount = 2.25m, actually_paid = 2.25m, payment_status = "finished"
        };
        Assert.True(payment.VerifyInquiry(data, response).IsVerified);
        response.payment_id = "p2";
        Assert.Equal("provider_payment_id_mismatch", payment.VerifyInquiry(data, response).ErrorCode);
        response.payment_id = "p1";
        response.order_id = "other";
        Assert.Equal("provider_order_id_mismatch", payment.VerifyInquiry(data, response).ErrorCode);
        response.order_id = payment.OrderId;
        response.price_currency = "trx";
        Assert.Equal("provider_currency_mismatch", payment.VerifyInquiry(data, response).ErrorCode);
        response.price_currency = "usdtbsc";
        response.price_amount = 2.51m;
        Assert.Equal("provider_amount_mismatch", payment.VerifyInquiry(data, response).ErrorCode);
        response.price_amount = 2.50m;
        response.payment_status = "waiting";
        Assert.Equal("provider_not_paid", payment.VerifyInquiry(data, response).ErrorCode);
        response.payment_status = "finished";
        if (direct)
        {
            response.actually_paid = 2.24m;
            Assert.Equal("provider_transfer_incomplete", payment.VerifyInquiry(data, response).ErrorCode);
        }
        data.InvoiceId = "i2";
        Assert.Equal("stored_invoice_mismatch", payment.VerifyInquiry(data, response).ErrorCode);
        Assert.Equal("i1", payment.InvoiceId);
        Assert.Null(payment.PaidAtUtc);
    }

    /// <summary>Signed tenant notifications must prove the same complete sale as an interactive status read.</summary>
    /// <param name="scenario">Missing evidence, a short transfer, or a delayed pending update for a verified invoice.</param>
    /// <returns>Completes after checking the persisted payment and proving there was no delivery or buyer credit.</returns>
    /// <remarks>Authentication alone does not establish payment or permit a late callback to undo a receipt.</remarks>
    [Theory]
    [InlineData("short")]
    [InlineData("missing-price")]
    [InlineData("missing-invoice")]
    [InlineData("missing-payment")]
    [InlineData("late-pending")]
    public async Task Now_signed_tenant_events_cannot_bypass_verification_or_downgrade_a_paid_invoice(string scenario)
    {
        await using var env = await TestEnvironment.CreateAsync();
        await env.Credentials.AddEmptyUser(701);
        var np = SwapinoPaymentInfo.CreateCryptoCharge(701, 100_000, "https://merchant.example/np");
        np.InvoiceId = "i1";
        np.BaseAmount = 1m;
        np.PaymentPurpose = TenantBotPaymentPurposes.TenantOrder;
        np.TenantBotOrderId = 42;
        var late = scenario == "late-pending";
        np.PaymentStatus = late ? "finished" : "waiting";
        if (late)
        {
            np.PaymentId = "p1";
            np.PaidAtUtc = DateTime.UtcNow;
        }
        await using (var db = env.Users.CreateDbContext())
        {
            db.Add(np);
            await db.SaveChangesAsync();
        }
        var body = JsonConvert.SerializeObject(new
        {
            payment_id = scenario == "missing-payment" ? null : "p1",
            invoice_id = scenario == "missing-invoice" ? null : "i1", order_id = np.OrderId,
            payment_status = late ? "waiting" : "finished", price_amount = scenario == "missing-price" ? 0m : 1m,
            price_currency = "usdtbsc", pay_amount = 1m, actually_paid = scenario == "short" ? 0.99m : 1m
        });
        var controller = env.CreateController();
        AttachBody(controller, body, "x-nowpayments-sig", SignSortedSha512(body, env.NowIpnSecret));
        await controller.Receive(default);
        Assert.Empty(env.Fulfiller.Calls);
        Assert.Equal(0, await env.Credentials.GetAccountBalance(701));
        await using var verify = env.Users.CreateDbContext();
        var saved = await verify.SwapinoPaymentInfos.SingleAsync();
        Assert.Equal(np.PaymentStatus, saved.PaymentStatus);
        Assert.Equal(np.PaymentId, saved.PaymentId);
        Assert.Equal(np.PaidAtUtc, saved.PaidAtUtc);
    }

    /// <summary>Proves direct tenant orders can never settle into wallet charges (official, provisional, or partial) and route only to the tenant fulfiller.</summary>
    /// <returns>Completes after checking official callbacks, rejected credit paths and empty customer ledgers.</returns>
    /// <remarks>Uses only synthetic signed events and a recording tenant fulfiller.</remarks>
    [Fact]
    public async Task Direct_tenant_order_payments_never_convert_to_wallet_charges_across_all_five_gateways()
    {
        await using var env = await TestEnvironment.CreateAsync(tetraPaidResponse: true);
        await env.Credentials.AddEmptyUser(701);

        // Policy matrix checks.
        Assert.Equal(PaymentSettlementTarget.TenantDirectOrder,
            PaymentRoutingPolicy.ResolveSettlementTarget(TenantBotPaymentPurposes.TenantOrder, hasTenantOrderLink: true));
        Assert.Equal(PaymentSettlementTarget.TenantDirectOrder,
            PaymentRoutingPolicy.ResolveSettlementTarget(TenantBotPaymentPurposes.TenantOrder, hasTenantOrderLink: false));
        Assert.Equal(PaymentSettlementTarget.Rejected,
            PaymentRoutingPolicy.ResolveSettlementTarget(TenantBotPaymentPurposes.WalletCharge, hasTenantOrderLink: true));
        Assert.Equal(PaymentSettlementTarget.WalletCharge,
            PaymentRoutingPolicy.ResolveSettlementTarget(TenantBotPaymentPurposes.WalletCharge, hasTenantOrderLink: false));
        Assert.False(PaymentPurposePolicy.CanSettleAsWalletCharge(TenantBotPaymentPurposes.TenantOrder));
        Assert.False(PaymentPurposePolicy.CanFulfillAsTenantDirectOrder(TenantBotPaymentPurposes.WalletCharge));

        var tm = TetraminatorPaymentInfo.CreateWalletCharge(701, 100_000, "https://merchant.example/tm", 701);
        tm.OrderId = "tm-tenant-1"; tm.PayId = "pay-tm-tenant"; tm.PaymentPurpose = TenantBotPaymentPurposes.TenantOrder;
        tm.TenantBotOrderId = 11; tm.PaymentStatus = TetraminatorStatuses.Paid; tm.PaidAtUtc = DateTime.UtcNow;

        var hp = HooshPayPaymentInfo.CreateWalletCharge(701, 100_000, "https://merchant.example/hp", "https://t.me/bot", 701);
        hp.OrderId = "hp-tenant-1"; hp.InvoiceUid = "uid-hp-tenant"; hp.PaymentPurpose = TenantBotPaymentPurposes.TenantOrder;
        hp.TenantBotOrderId = 12; hp.PaymentStatus = HooshPayStatuses.Paid;

        var up = UniquePayPaymentInfo.CreateWalletCharge(701, 701, 100_000, 12m);
        up.HashId = "up-tenant-1"; up.PaymentPurpose = TenantBotPaymentPurposes.TenantOrder;
        up.TenantBotOrderId = 13; up.PaymentStatus = UniquePayStatuses.Paid; up.PaidAtUtc = DateTime.UtcNow;

        var ap = AtlasPayPaymentInfo.CreateWalletCharge(701, 701, 100_000);
        ap.MerchantOrderRef = "AtlasPay-tenant-1"; ap.ProviderOrderId = 888; ap.TotalAmountToman = 100_111;
        ap.PaymentPurpose = TenantBotPaymentPurposes.TenantOrder; ap.TenantBotOrderId = 14;
        ap.ProviderStatus = "confirmed"; ap.PaidAtUtc = DateTime.UtcNow;

        var np = SwapinoPaymentInfo.CreateCryptoCharge(701, 100_000, "https://merchant.example/np", 701, "usdtbsc");
        np.OrderId = "np-tenant-1"; np.InvoiceId = "inv-np-tenant"; np.BaseAmount = 1.0m;
        np.PaymentPurpose = TenantBotPaymentPurposes.TenantOrder; np.TenantBotOrderId = 15; np.PaymentStatus = NowPaymentsStatuses.Finished;

        await using (var db = env.Users.CreateDbContext())
        {
            db.AddRange(tm, hp, up, ap, np);
            await db.SaveChangesAsync();
        }

        // Direct wallet settlement (official, provisional, AND partial) must refuse every single tenant_order row.
        Assert.Equal(NowPaymentsSettlementStatus.ProviderNotPaid, (await env.TetraSettlement.ApplyOfficialPaymentAsync(tm, "test")).Status);
        Assert.Equal(NowPaymentsSettlementStatus.InvalidAmount, (await env.TetraSettlement.ApplyProvisionalPaymentAsync(tm, 999)).Status);
        Assert.Equal(NowPaymentsSettlementStatus.ProviderNotPaid, (await env.HooshSettlement.ApplyFinishedPaymentAsync(hp, "test")).Status);
        Assert.Equal(NowPaymentsSettlementStatus.InvalidAmount, (await env.HooshSettlement.ApplyProvisionalWalletPaymentAsync(hp, 999)).Status);
        Assert.Equal(NowPaymentsSettlementStatus.ProviderNotPaid, (await env.UniqueSettlement.ApplyOfficialPaymentAsync(up, "test")).Status);
        Assert.Equal(NowPaymentsSettlementStatus.InvalidAmount, (await env.UniqueSettlement.ApplyProvisionalPaymentAsync(up, 999)).Status);
        Assert.Equal(NowPaymentsSettlementStatus.ProviderNotPaid, (await env.AtlasSettlement.ApplyOfficialPaymentAsync(ap, "test")).Status);
        Assert.Equal(NowPaymentsSettlementStatus.InvalidAmount, (await env.AtlasSettlement.ApplyProvisionalPaymentAsync(ap, 999)).Status);
        Assert.Equal(NowPaymentsSettlementStatus.ProviderNotPaid, (await env.NowSettlement.ApplyFinishedPaymentAsync(np, "test")).Status);
        Assert.Equal(NowPaymentsSettlementStatus.ProviderNotPaid, (await env.NowSettlement.ApplyPartialPaymentAsync(np, 50_000, "test")).Status);

        // Controller callbacks for tenant_order rows must invoke ITenantGatewayOrderFulfiller and NEVER credit the wallet.
        var tmCtrl = env.CreateController();
        Assert.IsType<OkObjectResult>(await tmCtrl.ReceiveTetraminator("tm-tenant-1", default));

        var hpBody = JsonConvert.SerializeObject(new
        {
            @event = "invoice.paid", invoice = "uid-hp-tenant", order_id = "hp-tenant-1",
            status = "paid", amount = 100_000, fee_mode = "buyer"
        });
        var hpCtrl = env.CreateController();
        AttachBody(hpCtrl, hpBody, "X-HooshPay-Signature", SignSortedSha256(hpBody, env.HooshIpnSecret));
        Assert.IsType<OkObjectResult>(await hpCtrl.ReceiveHooshPay(default));

        var npBody = JsonConvert.SerializeObject(new
        {
            payment_id = "pay-np-tenant", invoice_id = "inv-np-tenant", order_id = "np-tenant-1",
            payment_status = "finished", price_amount = 1.0m, price_currency = "usdtbsc",
            pay_amount = 1.0m, actually_paid = 1.0m
        });
        var npCtrl = env.CreateController();
        AttachBody(npCtrl, npBody, "x-nowpayments-sig", SignSortedSha512(npBody, env.NowIpnSecret));
        Assert.IsType<OkObjectResult>(await npCtrl.Receive(default));

        Assert.Equal(3, env.Fulfiller.Calls.Count);
        Assert.Contains("tetraminator:tm-tenant-1", env.Fulfiller.Calls);
        Assert.Contains("hooshpay:hp-tenant-1", env.Fulfiller.Calls);
        Assert.Contains("nowpayments:np-tenant-1", env.Fulfiller.Calls);

        Assert.Equal(0, await env.Credentials.GetAccountBalance(701));
        await using var credDb = env.CredentialsFactory.CreateDbContext();
        Assert.Empty(await credDb.WalletOperations.ToListAsync());
        await using var userDb = env.Users.CreateDbContext();
        Assert.Empty(await userDb.WalletLedgerEntries.ToListAsync());
    }

    /// <summary>Exercises merchant discovery followed by a detail read without issuing another payment.</summary>
    /// <param name="configured">True supplies a preconfigured synthetic bearer value; false authenticates once.</param>
    /// <returns>Completes when two lookups use the same credential and only the compatible invoice.</returns>
    /// <remarks>A shared invoice hint must not override an explicit, case-sensitive merchant order conflict.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Merchant_lookup_skips_conflicting_ids_and_only_reads_the_compatible_payment(bool configured)
    {
        int auth = 0, lists = 0, details = 0;
        using var http = new HttpClient(new DelegateHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/auth")
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                auth++;
                return Task.FromResult(JsonOk(new { data = new[] { new { access_token = "Bearer synthetic" } } }));
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("test-key", request.Headers.GetValues("x-api-key").Single());
            if (path == "/v1/payment/")
            {
                Assert.Equal("Bearer synthetic", request.Headers.Authorization?.ToString());
                lists++;
                return Task.FromResult(JsonOk(new
                {
                    results = new[]
                    {
                        new { payment_id = "unrelated", invoice_id = "i2", order_id = "o2" },
                        new { payment_id = "wrong-order", invoice_id = "i1", order_id = "O1" },
                        new { payment_id = "wrong-invoice", invoice_id = "i2", order_id = "o1" },
                        new { payment_id = "p1", invoice_id = "i1", order_id = "o1" }
                    }
                }));
            }
            Assert.Null(request.Headers.Authorization);
            Assert.Equal("/v1/payment/p1", path);
            details++;
            return Task.FromResult(JsonOk(new { payment_id = "p1", invoice_id = "i1", order_id = "o1", payment_status = "finished", actually_paid = 1.25m }));
        }));
        var client = MerchantClient(http, configured ? " Bearer synthetic " : null);
        Assert.Null(await client.FindPaymentStatusByInvoiceOrOrderAsync(null, " "));
        for (var i = 0; i < 2; i++)
        {
            var found = await client.FindPaymentStatusByInvoiceOrOrderAsync("i1", "o1");
            Assert.Equal("p1", found!.payment_id);
            Assert.Equal(1.25m, found.actually_paid);
        }
        Assert.Equal((configured ? 0 : 1, 2, 2), (auth, lists, details));
    }

    /// <summary>Verifies that a stale search result cannot bind a different payment returned by the detail endpoint.</summary>
    /// <param name="field">Provider field intentionally changed between the list and the detail read.</param>
    /// <returns>Completes when no mismatched payment is returned for settlement.</returns>
    [Theory]
    [InlineData("payment_id")]
    [InlineData("order_id")]
    [InlineData("invoice_id")]
    public async Task Merchant_lookup_rechecks_the_detail_identity(string field)
    {
        int calls = 0;
        using var http = new HttpClient(new DelegateHandler((_, _) =>
        {
            var item = JObject.FromObject(new { payment_id = "p", invoice_id = "i", order_id = "o" });
            if (++calls == 1)
                return Task.FromResult(JsonOk(new[] { item }));
            item[field] = "other";
            return Task.FromResult(JsonOk(item));
        }));
        Assert.Null(await MerchantClient(http, "synthetic").FindPaymentStatusByInvoiceOrOrderAsync("i", "o"));
        Assert.Equal(2, calls);
    }

    /// <summary>Proves a missing invoice, invalid authentication or unrelated list does not trigger a write or a status guess.</summary>
    /// <param name="authResponse">Synthetic authorization response, including the legacy bare token format.</param>
    /// <param name="canRead">True only for a recognized credential representation.</param>
    /// <returns>Completes after the client fails closed or stops on an empty result.</returns>
    [Theory]
    [InlineData("opaque-value", true)]
    [InlineData("{\"data\":[{}, {\"token\":\"synthetic\"}]}", true)]
    [InlineData("{}", false)]
    [InlineData("", false)]
    public async Task Merchant_lookup_requires_authentication_and_an_exact_match(string authResponse, bool canRead)
    {
        int calls = 0;
        using var http = new HttpClient(new DelegateHandler((_, _) => Task.FromResult(++calls == 1
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(authResponse) }
            : JsonOk(new { data = new[] { new { payment_id = "p2", order_id = "other" } } }))));
        var client = MerchantClient(http);
        if (canRead)
            Assert.Null(await client.FindPaymentStatusByInvoiceOrOrderAsync(null, "missing"));
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => client.FindPaymentStatusByInvoiceOrOrderAsync(null, "missing"));
        Assert.Equal(canRead ? 2 : 1, calls);
    }

    /// <summary>Checks gateway error diagnostics without exposing callback URLs, provider bodies or payment identifiers.</summary>
    /// <param name="auth">True exercises the credential exchange instead of the status read.</param>
    /// <returns>Completes when the exception preserves status but rendering it cannot reveal request data.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Merchant_failure_diagnostics_exclude_provider_content_and_identifiers(bool auth)
    {
        using var http = new HttpClient(new DelegateHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("private-response") })));
        var client = MerchantClient(http);
        var failure = auth
            ? await Assert.ThrowsAsync<NowPaymentsApiException>(() => client.FindPaymentStatusByInvoiceOrOrderAsync("i", null))
            : await Assert.ThrowsAsync<NowPaymentsApiException>(() => client.GetPaymentStatusAsync("private-id"));
        Assert.Equal(503, failure.StatusCode);
        Assert.DoesNotContain("private-", failure.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("password", failure.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Checks read-only currency, minimum, and estimate endpoints independently of invoice creation.</summary>
    /// <returns>Completes after each quote has been read once with invariant decimal formatting and escaped currency codes.</returns>
    [Fact]
    public async Task Merchant_quote_preflight_uses_only_get_and_preserves_decimal_units()
    {
        int calls = 0;
        using var http = new HttpClient(new DelegateHandler((request, _) =>
        {
            calls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            return Task.FromResult(request.RequestUri!.PathAndQuery switch
            {
                "/v1/status" => JsonOk(new { message = "OK" }),
                "/v1/currencies" => JsonOk(new { currencies = new[] { "usd", "usdtbsc" } }),
                "/v1/min-amount?currency_from=usd&currency_to=usdtbsc&fiat_equivalent=usd&is_fixed_rate=false"
                    => JsonOk(new { min_amount = 0.23m, fiat_equivalent = 0.24m }),
                "/v1/estimate?amount=1.25&currency_from=usd&currency_to=coin%2Ftest"
                    => JsonOk(new { estimated_amount = 1.24m, currency_from = "usd", currency_to = "coin/test" }),
                _ => throw new InvalidOperationException("Unexpected quote operation.")
            });
        }));
        var client = MerchantClient(http);
        Assert.Equal("OK", (await client.GetApiStatusAsync()).message);
        Assert.Equal(new[] { "usd", "usdtbsc" }, (await client.GetAvailableCurrenciesAsync()).Currencies);
        Assert.Equal(0.23m, await client.GetMinimumPriceAmountAsync("usd", "usdtbsc"));
        var estimate = await client.GetEstimateAsync(1.25m, "usd", "coin/test");
        Assert.Equal(("usd", "coin/test", 1.24m), (estimate.currency_from, estimate.currency_to, estimate.estimated_amount));
        Assert.Equal(4, calls);
    }

    /// <summary>Validates that direct cryptocurrency payment creation uses the same IRT conversion as a hosted invoice.</summary>
    /// <returns>Completes after exactly one fixed-rate request for 125,000 toman at 100,000 toman per unit.</returns>
    /// <remarks>No database, payment, or user is involved. A nonpositive amount must never reach HTTP.</remarks>
    [Fact]
    public async Task Merchant_direct_creation_propagates_the_canonical_quote_and_does_not_repeat()
    {
        int calls = 0;
        using var http = new HttpClient(new DelegateHandler(async (request, ct) =>
        {
            calls++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/v1/payment", request.RequestUri!.AbsolutePath);
            var requestData = JObject.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.Equal(1.25m, requestData.Value<decimal>("price_amount"));
            Assert.Equal("usd", requestData.Value<string>("price_currency"));
            Assert.Equal("usdtbsc", requestData.Value<string>("pay_currency"));
            Assert.Equal("direct-order", requestData.Value<string>("order_id"));
            Assert.True(requestData.Value<bool>("is_fixed_rate"));
            Assert.False(requestData.Value<bool>("is_fee_paid_by_user"));
            return JsonOk(new { payment_id = "p1", payment_status = "waiting", price_amount = 1.25m, pay_currency = "usdtbsc" });
        }));
        var client = MerchantClient(http);
        await Assert.ThrowsAsync<ArgumentException>(() => client.CreatePaymentAsync(0, "invalid", "test"));
        var result = await client.CreatePaymentAsync(125_000, "direct-order", "test");
        Assert.Equal("p1", result.payment_id);
        Assert.Equal("waiting", result.payment_status);
        Assert.Equal(125_000, result.LocalTomanAmount);
        Assert.Equal(100_000, result.LocalUsdtIrtPrice);
        Assert.Equal("fixture", result.LocalPriceSource);
        Assert.False(result.LocalPriceIsRial);
        Assert.False(result.LocalUsedFallbackPrice);
        Assert.Equal(1, calls);
    }

    /// <summary>Checks that a nonstandard success or redirect cannot be classified as proof of absent creation.</summary>
    /// <param name="code">Synthetic HTTP status of the single create response.</param>
    /// <param name="definitive">True only for a definitive client rejection in this fixture.</param>
    /// <returns>Completes when the response is rejected without allowing blind replay or discarding an ambiguous attempt.</returns>
    [Theory]
    [InlineData(201, false)]
    [InlineData(307, false)]
    [InlineData(400, true)]
    [InlineData(408, false)]
    [InlineData(429, false)]
    [InlineData(500, false)]
    public async Task Unique_create_classification_keeps_uncertain_attempts_recoverable(int code, bool definitive)
    {
        int calls = 0;
        using var http = new HttpClient(new DelegateHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent("null") });
        }));
        var client = new UniquePayGatewayClient(new("fixture", "https://example.invalid", 10, 2), http);
        var error = await Assert.ThrowsAsync<UniquePayApiException>(() =>
            client.CreateInvoiceAsync("hash", 100_000, null, null));
        Assert.Equal(definitive, UniquePayGatewayClient.IsDefinitiveCreateFailure(error));
        Assert.Equal(1, calls);
    }

    /// <summary>Separates preflight configuration errors from an invalid operation after possible provider dispatch.</summary>
    /// <returns>Completes without sending any create request; only the adapter's own rejection is definitive.</returns>
    [Fact]
    public async Task Unique_create_only_recognizes_known_configuration_rejections()
    {
        using var http = new HttpClient(new DelegateHandler((_, _) => throw new InvalidOperationException("unexpected dispatch")));
        var client = new UniquePayGatewayClient(new(null, "https://example.invalid", 10, 2), http);
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() =>
            client.CreateInvoiceAsync("hash", 100_000, null, null));
        Assert.True(UniquePayGatewayClient.IsDefinitiveCreateFailure(error));
        Assert.False(UniquePayGatewayClient.IsDefinitiveCreateFailure(new InvalidOperationException()));
        Assert.False(UniquePayGatewayClient.IsDefinitiveCreateFailure(new HttpRequestException()));
    }

    /// <summary>Exercises form encoding, response correlation, and numeric provider references without an external invoice.</summary>
    /// <param name="returnedHash">Synthetic response key, which must exactly match the persisted local key.</param>
    /// <returns>Completes when only the matching response exposes a payment link.</returns>
    [Theory]
    [InlineData("invoice-1")]
    [InlineData("unrelated")]
    public async Task Unique_create_binds_hash_before_returning_a_payment_link(string returnedHash)
    {
        using var http = new HttpClient(new DelegateHandler(async (request, ct) =>
        {
            var fields = await request.Content!.ReadAsStringAsync(ct);
            Assert.Contains("hashId=invoice-1", fields);
            Assert.Contains("orderId=invoice-1", fields);
            Assert.Contains("amount=50001", fields);
            return JsonOk(new { status = true, code = 200, hashId = returnedHash, refId = 42, paymentLink = "https://example.invalid/42" });
        }));
        var client = new UniquePayGatewayClient(new("fixture", "https://example.invalid", 10, 2), http);
        var creation = client.CreateInvoiceAsync("invoice-1", 50_001, null, null);
        if (returnedHash == "invoice-1")
        {
            var result = await creation;
            Assert.Equal("42", result.RefId);
            Assert.Equal("https://example.invalid/42", result.PaymentLink);
        }
        else
        {
            var error = await Assert.ThrowsAsync<UniquePayApiException>(() => creation);
            Assert.False(UniquePayGatewayClient.IsDefinitiveCreateFailure(error));
        }
    }

    /// <summary>Protects HooshPay invoice lookups from sending verification requests or logging private provider payloads.</summary>
    /// <returns>Completes when reads are GET-only and a provider failure renders status without invoice data.</returns>
    [Fact]
    public async Task Hoosh_lookup_is_read_only_and_failure_diagnostics_are_bounded()
    {
        int calls = 0;
        using var http = new HttpClient(new DelegateHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            return Task.FromResult(++calls == 1
                ? JsonOk(new { success = true, data = new { uid = "private-id", amount = 50_000 } })
                : new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("private-body") });
        }));
        var client = new HooshPayGatewayClient(new("fixture", "https://example.invalid", null, null), http);
        var response = await client.GetInvoiceAsync("private-id");
        Assert.True(response.success);
        Assert.Equal(50_000, response.data!.amount);
        var failure = await Assert.ThrowsAsync<HooshPayApiException>(() => client.GetInvoiceAsync("private-id"));
        Assert.Equal(403, failure.StatusCode);
        Assert.DoesNotContain("private-", failure.ToString());
        Assert.Equal(2, calls);
    }

    /// <summary>Builds an isolated merchant adapter without reading a runtime secret or a live rate.</summary>
    /// <param name="http">Required caller-owned synthetic HTTP transport.</param>
    /// <param name="bearer">Optional test credential; null exercises the authentication route.</param>
    /// <returns>A new gateway client bound to the test transport and a fixed IRT quote.</returns>
    /// <remarks>Tests never invoke a real provider. The caller disposes the supplied client.</remarks>
    /// <example><code>var client = MerchantClient(http, "synthetic");</code></example>
    private static NowPaymentsGatewayClient MerchantClient(HttpClient http, string? bearer = null) =>
        new(new NowPaymentsGatewayOptions("test-key", bearer, "test@example.invalid", "synthetic",
                "https://example.invalid/callback", null, null, "usd", "usdtbsc", 0, null),
            _ => Task.FromResult<NowPaymentsRateQuote?>(new(100_000, "fixture", "IRT", "IRT")), http);

    /// <summary>Creates an HTTP 200 JSON response message for in-process gateway test handlers.</summary>
    /// <param name="payload">Anonymous or DTO object serialized as UTF-8 JSON.</param>
    /// <returns>An <see cref="HttpResponseMessage"/> with status 200 and JSON content.</returns>
    private static HttpResponseMessage JsonOk(object payload) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json")
        };

    /// <summary>Attaches a signed UTF-8 JSON request body and signature header to a test <see cref="ControllerBase"/> instance.</summary>
    /// <param name="controller">Target ASP.NET Core controller instance under test.</param>
    /// <param name="body">Raw JSON payload bytes written to the request stream.</param>
    /// <param name="headerName">Provider-specific HMAC signature HTTP header name.</param>
    /// <param name="signature">Computed lowercase hexadecimal HMAC signature.</param>
    private static void AttachBody(ControllerBase controller, string body, string headerName, string signature)
    {
        var context = new DefaultHttpContext();
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        context.Request.Headers[headerName] = signature;
        controller.ControllerContext = new ControllerContext { HttpContext = context };
    }

    /// <summary>Computes a HooshPay-compatible sorted-JSON HMAC-SHA256 signature for test fixtures.</summary>
    /// <param name="body">Raw JSON object string to canonicalize and sign.</param>
    /// <param name="secret">Test IPN secret key; never use a production secret.</param>
    /// <returns>Lowercase hexadecimal HMAC-SHA256 digest.</returns>
    private static string SignSortedSha256(string body, string secret)
    {
        var sorted = JsonConvert.SerializeObject(Sort(JToken.Parse(body)), Formatting.None);
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(sorted))).ToLowerInvariant();
    }

    /// <summary>Computes a NOWPayments-compatible sorted-JSON HMAC-SHA512 signature for test fixtures.</summary>
    /// <param name="body">Raw JSON object string to canonicalize and sign.</param>
    /// <param name="secret">Test IPN secret key; never use a production secret.</param>
    /// <returns>Lowercase hexadecimal HMAC-SHA512 digest.</returns>
    private static string SignSortedSha512(string body, string secret)
    {
        var sorted = JsonConvert.SerializeObject(Sort(JToken.Parse(body)), Formatting.None);
        return Convert.ToHexString(HMACSHA512.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(sorted))).ToLowerInvariant();
    }

    /// <summary>Recursively sorts JSON object keys in ordinal order to match provider IPN signing contracts.</summary>
    /// <param name="token">Parsed JSON token to sort.</param>
    /// <returns>A cloned token with all nested object properties ordered ordinally.</returns>
    private static JToken Sort(JToken token) => token switch
    {
        JObject obj => new JObject(obj.Properties().OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => new JProperty(p.Name, Sort(p.Value)))),
        JArray arr => new JArray(arr.Select(Sort)),
        _ => token.DeepClone()
    };

    /// <summary>Deterministic USD/IRT quote stub used so NOWPayments create tests make zero external market calls.</summary>
    private sealed class FixedQuoteProvider(DollarPriceQuote quote) : IDollarPriceQuoteProvider
    {
        /// <summary>Returns the preconfigured test quote without performing network I/O.</summary>
        /// <param name="cancellationToken">Optional query cancellation; the fixed result is synchronous.</param>
        /// <returns>The market quote injected for this test, without a price request.</returns>
        public Task<DollarPriceQuote> NobitexUSDTIRTQuote(CancellationToken cancellationToken = default) => Task.FromResult(quote);
    }

    /// <summary>In-process <see cref="HttpMessageHandler"/> delegating each HTTP request to a test callback.</summary>
    private sealed class DelegateHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        /// <summary>Invokes the configured delegate for the outgoing HTTP request.</summary>
        /// <param name="request">Outgoing synthetic gateway request inspected by the fixture.</param>
        /// <param name="cancellationToken">Caller token forwarded unmodified to the scripted handler.</param>
        /// <returns>The simulated HTTP response; the requesting code owns disposal.</returns>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }

    /// <summary>No-op referral notification sender for isolated payment contract tests.</summary>
    private sealed class NullReferralNotificationSender : IReferralNotificationSender
    {
        /// <summary>Returns <c>false</c> immediately without contacting Telegram.</summary>
        /// <param name="telegramUserId">Ignored synthetic Telegram recipient.</param>
        /// <param name="preferredBotId">Ignored logical bot ID for routing.</param>
        /// <param name="text">Unused referral notice, never logged.</param>
        /// <param name="cancellationToken">Unused cancellation token for this immediate no-op.</param>
        /// <returns>False to indicate that no notice was delivered.</returns>
        public Task<bool> SendAsync(long telegramUserId, string preferredBotId, string text, CancellationToken cancellationToken) =>
            Task.FromResult(false);
    }

    /// <summary>Recording host fulfiller used to prove direct tenant orders route through the narrow seam without touching wallets.</summary>
    private sealed class RecordingTenantOrderFulfiller : ITenantGatewayOrderFulfiller
    {
        /// <summary>Ordered list of recorded <c>provider:orderId</c> fulfillment calls.</summary>
        public List<string> Calls { get; } = [];

        /// <summary>Records a Tetraminator direct tenant order fulfillment call without mutating any wallet.</summary>
        /// <param name="payment">Synthetic Tetraminator sale whose order ID is recorded.</param>
        /// <param name="source">Confirmation source provided by the callback path, not used to authorize a payment.</param>
        /// <param name="cancellationToken">Unused token for the synchronous recording stub.</param>
        /// <param name="retryAuthorization">Optional retry proof, ignored because this test records dispatch only.</param>
        /// <returns>A synthetic applied result with zero balance movement.</returns>
        /// <remarks>The locked call list detects duplicate dispatch. No real provisioning or ledger update is allowed.</remarks>
        public Task<NowPaymentsSettlementResult> ApplyPaidTenantOrderAsync(TetraminatorPaymentInfo payment, string source,
            CancellationToken cancellationToken = default, TenantProvisioningRetryAuthorization? retryAuthorization = null)
        {
            lock (Calls) Calls.Add($"tetraminator:{payment.OrderId}");
            return Task.FromResult(NowPaymentsSettlementResult.Applied(0, 0));
        }

        /// <summary>Records a HooshPay direct tenant order fulfillment call without mutating any wallet.</summary>
        /// <param name="payment">Synthetic HooshPay sale whose order ID is recorded.</param>
        /// <param name="source">Confirmation source provided by the callback path, not used to authorize a payment.</param>
        /// <param name="cancellationToken">Unused token for the synchronous recording stub.</param>
        /// <param name="retryAuthorization">Optional retry proof, ignored because this test records dispatch only.</param>
        /// <returns>A synthetic applied result with zero balance movement.</returns>
        /// <remarks>The locked call list detects duplicate dispatch. No real provisioning or ledger update is allowed.</remarks>
        public Task<NowPaymentsSettlementResult> ApplyPaidTenantOrderAsync(HooshPayPaymentInfo payment, string source,
            CancellationToken cancellationToken = default, TenantProvisioningRetryAuthorization? retryAuthorization = null)
        {
            lock (Calls) Calls.Add($"hooshpay:{payment.OrderId}");
            return Task.FromResult(NowPaymentsSettlementResult.Applied(0, 0));
        }

        /// <summary>Records a NOWPayments direct tenant order fulfillment call without mutating any wallet.</summary>
        /// <param name="payment">Synthetic NOWPayments sale whose order ID is recorded.</param>
        /// <param name="source">Confirmation source provided by the callback path, not used to authorize a payment.</param>
        /// <param name="cancellationToken">Unused token for the synchronous recording stub.</param>
        /// <param name="retryAuthorization">Optional retry proof, ignored because this test records dispatch only.</param>
        /// <returns>A synthetic applied result with zero balance movement.</returns>
        /// <remarks>The locked call list detects duplicate dispatch. No real provisioning or ledger update is allowed.</remarks>
        public Task<NowPaymentsSettlementResult> ApplyPaidTenantOrderAsync(SwapinoPaymentInfo payment, string source,
            CancellationToken cancellationToken = default, TenantProvisioningRetryAuthorization? retryAuthorization = null)
        {
            lock (Calls) Calls.Add($"nowpayments:{payment.OrderId}");
            return Task.FromResult(NowPaymentsSettlementResult.Applied(0, 0));
        }
    }

    /// <summary>Isolated real SQLite users/credentials databases and gateway settlement services; zero live I/O.</summary>
    private sealed class TestEnvironment : IAsyncDisposable
    {
        /// <summary>Test HooshPay IPN signing secret.</summary>
        public string HooshIpnSecret => "fixture-hoosh-ipn-secret";
        /// <summary>Test NOWPayments IPN signing secret.</summary>
        public string NowIpnSecret => "fixture-now-ipn-secret";
        private readonly string _dir;
        private readonly HttpClient _tetraHttp;
        private readonly HttpClient _telegramHttp;
        /// <summary>Isolated users.db context factory.</summary>
        public UserDbContextFactory Users { get; }
        /// <summary>Isolated credentials.db context factory for direct wallet-operation verification.</summary>
        public CredentialsDbContextFactory CredentialsFactory { get; }
        /// <summary>Wallet balance and operation store backed by <see cref="CredentialsFactory"/>.</summary>
        public CredentialsStore Credentials { get; }
        /// <summary>In-memory test configuration containing fixture secrets and explicit disabled referral rules.</summary>
        public IConfiguration Config { get; }
        /// <summary>Tetraminator facade wired to the in-process test HTTP handler.</summary>
        public Tetraminator TetraClient { get; }
        /// <summary>Tetraminator wallet settlement service under test.</summary>
        public TetraminatorSettlementService TetraSettlement { get; }
        /// <summary>HooshPay wallet settlement service under test.</summary>
        public HooshPaySettlementService HooshSettlement { get; }
        /// <summary>UniquePay wallet settlement service under test.</summary>
        public UniquePaySettlementService UniqueSettlement { get; }
        /// <summary>AtlasPay wallet settlement service under test.</summary>
        public AtlasPaySettlementService AtlasSettlement { get; }
        /// <summary>NOWPayments wallet settlement service under test.</summary>
        public NowPaymentsSettlementService NowSettlement { get; }
        /// <summary>Recording tenant direct-order fulfiller injected into <see cref="PaymentController"/>.</summary>
        public RecordingTenantOrderFulfiller Fulfiller { get; } = new();

        /// <summary>Composes the payment contract fixture with local stores and simulated transports.</summary>
        /// <param name="dir">Unique disposable fixture directory, never a deployed data path.</param>
        /// <param name="users">Factory scoped to the test order and invoice database.</param>
        /// <param name="credentialsFactory">Factory scoped to the separate synthetic wallet database.</param>
        /// <param name="config">In-memory settings for these test bot origins and providers.</param>
        /// <param name="tetraHttp">Scripted Tetraminator HTTP client owned by the fixture.</param>
        /// <param name="telegramHttp">Fake Telegram transport shared only within this fixture.</param>
        /// <remarks>The fixture records dispatch and retains separate users and credentials transactions. Dispose after assertions.</remarks>
        private TestEnvironment(
            string dir,
            UserDbContextFactory users,
            CredentialsDbContextFactory credentialsFactory,
            IConfiguration config,
            HttpClient tetraHttp,
            HttpClient telegramHttp)
        {
            _dir = dir;
            _tetraHttp = tetraHttp;
            _telegramHttp = telegramHttp;
            Users = users;
            CredentialsFactory = credentialsFactory;
            Credentials = new CredentialsStore(credentialsFactory);
            Config = config;
            var registry = new BotRegistry(config);
            var accessor = new BotContextAccessor();
            var clients = new BotClientProvider(registry, bot => new TelegramBotClient(bot.Token, telegramHttp));
            var ledger = new WalletLedgerService(users, Credentials);
            var referrals = new ReferralService(
                config,
                users,
                Credentials,
                ledger,
                new NullReferralNotificationSender(),
                NullLogger<ReferralService>.Instance);
            TetraClient = new Tetraminator(config, tetraHttp);
            TetraSettlement = new TetraminatorSettlementService(users, Credentials, ledger, referrals, clients, registry, accessor, NullLogger<TetraminatorSettlementService>.Instance);
            HooshSettlement = new HooshPaySettlementService(users, Credentials, clients, registry, accessor, ledger, referrals, NullLogger<HooshPaySettlementService>.Instance);
            UniqueSettlement = new UniquePaySettlementService(config, users, Credentials, ledger, referrals, NullLogger<UniquePaySettlementService>.Instance);
            AtlasSettlement = new AtlasPaySettlementService(users, Credentials, ledger, referrals, config, NullLogger<AtlasPaySettlementService>.Instance);
            NowSettlement = new NowPaymentsSettlementService(users, Credentials, clients, registry, accessor, ledger, referrals, new NowPayments(config, tetraHttp), NullLogger<NowPaymentsSettlementService>.Instance);
        }

        /// <summary>Creates a fresh temp directory, migrates both SQLite databases, and wires all five settlement services.</summary>
        /// <param name="tetraPaidResponse">When <c>true</c>, the stub Tetraminator inquiry returns <c>paid</c>; otherwise <c>pending</c>.</param>
        /// <returns>An initialized <see cref="TestEnvironment"/> that deletes its temp files on disposal.</returns>
        public static async Task<TestEnvironment> CreateAsync(bool tetraPaidResponse = false)
        {
            var dir = Path.Combine(Path.GetTempPath(), "adminbot-p10-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            var usersOpt = new DbContextOptionsBuilder<UserDbContext>()
                .UseSqlite(SqliteOperation.ConnectionString(Path.Combine(dir, "users.db"))).Options;
            var credOpt = new DbContextOptionsBuilder<CredentialsDbContext>()
                .UseSqlite(SqliteOperation.ConnectionString(Path.Combine(dir, "credentials.db"))).Options;
            var users = new UserDbContextFactory(usersOpt);
            var credFactory = new CredentialsDbContextFactory(credOpt);
            await using (var udb = users.CreateDbContext()) await udb.Database.MigrateAsync();
            await using (var cdb = credFactory.CreateDbContext()) await cdb.Database.MigrateAsync();

            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["botToken"] = "111111:fixture-token",
                ["hooshPayIpnSecretKey"] = "fixture-hoosh-ipn-secret",
                ["ipnSecretKey"] = "fixture-now-ipn-secret",
                ["tetraminatorApiKey"] = "fixture-tetra-key",
                ["tetraminatorApiBaseUrl"] = "https://tetra.example/v1/",
                ["tetraminatorMinimumAmountToman"] = "50000",
                ["atlasPayBaseUrl"] = "https://atlas.example/api/v1",
                ["atlasPayApiKey"] = "fixture-atlas-key",
                ["referral:enabled"] = "false",
                ["referral:minimumEligiblePaymentAmountToman"] = "0",
                ["referral:firstPayment:referrerRewardPercent"] = "0",
                ["referral:firstPayment:referredRewardPercent"] = "0",
                ["referral:firstPayment:referredMinimumRewardToman"] = "0",
                ["referral:firstPayment:referredMaximumRewardToman"] = "0",
                ["referral:subsequentPayments:referrerRewardPercent"] = "0"
            }).Build();

            var tetraHttp = new HttpClient(new DelegateHandler((req, _) =>
            {
                var payId = req.RequestUri!.AbsolutePath.Split('/').Last();
                return Task.FromResult(JsonOk(new
                {
                    status = true,
                    payment_status = tetraPaidResponse ? "paid" : "pending",
                    pay_id = payId,
                    amount = 100_000
                }));
            }));

            var telegramHttp = new HttpClient(new DelegateHandler((_, _) =>
                Task.FromResult(JsonOk(new
                {
                    ok = true,
                    result = new { message_id = 1, date = 0, chat = new { id = 601, type = "private" } }
                }))));

            return new TestEnvironment(dir, users, credFactory, config, tetraHttp, telegramHttp);
        }

        /// <summary>Creates a fresh <see cref="PaymentController"/> wired to this environment's isolated services and recording tenant fulfiller.</summary>
        /// <param name="unique">Optional authoritative UniquePay coordinator for synthetic browser or server callbacks.</param>
        /// <returns>A controller ready for HTTP action invocation.</returns>
        /// <remarks>Uses one isolated SQLite pair, with no host or polling receivers.</remarks>
        public PaymentController CreateController(UniquePayReconciliationHostedService? unique = null) => PaymentControllerFixture.Create(
            Users, Config, NowSettlement, HooshSettlement, TetraClient, TetraSettlement,
            unique!, null!, Fulfiller, NullLogger<PaymentController>.Instance);

        /// <summary>Releases only this fixture's handles and removes its isolated database directory.</summary>
        /// <returns>Completed after this fixture's pool keys have been cleared.</returns>
        /// <remarks>Other tests may still be processing receipts; never clear unrelated pool keys.</remarks>
        public ValueTask DisposeAsync()
        {
            _tetraHttp.Dispose();
            _telegramHttp.Dispose();
            SqliteTestPools.ClearForDirectory(_dir);
            Directory.Delete(_dir, recursive: true);
            return ValueTask.CompletedTask;
        }
    }
}
