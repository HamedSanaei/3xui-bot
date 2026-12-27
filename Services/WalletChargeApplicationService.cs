using Adminbot.Application.Payments;
using Adminbot.Domain;
using Adminbot.Domain.Payments;
using Microsoft.EntityFrameworkCore;

/// <summary>Validates central wallet-charge admission and creates persisted tenant-origin invoices through existing provider clients.</summary>
/// <param name="workflow">Operation-local users.db persistence; no context survives provider I/O.</param>
/// <param name="config">Platform-controlled gateway configuration, never tenant credentials.</param>
/// <param name="availability">Live global gateway switches.</param>
/// <param name="policy">Fresh exact-store approval policy; null is allowed only for the owned-only legacy caller.</param>
/// <param name="fundingAccess">Read-only exact-owner funding evaluator; null is allowed only for owned-origin creation, never tenant admission.</param>
/// <param name="hoosh">Existing HooshPay transport.</param>
/// <param name="tetra">Existing Tetraminator transport.</param>
/// <param name="unique">Existing UniquePay transport.</param>
/// <param name="atlas">Existing AtlasPay transport.</param>
/// <param name="now">Existing NOWPayments transport.</param>
/// <param name="credentials">Global wallet profile reader used only to verify the private owned charge target.</param>
/// <param name="registry">Registry used to verify the exact owned origin; absent in isolated legacy callers.</param>
/// <remarks>Provider settlement, wallet receipts, referrals and delivery stay in existing services. Personal storefront cards are never funding providers.
/// Tenant creation rechecks stored approval and owner funding before POST; insufficient funding ignores saved provider opt-outs.
/// Owned creation freezes any campaign promise before POST, independently of fees, without increasing the provider amount.</remarks>
public sealed class WalletChargeApplicationService(UserWorkflowStore workflow, AppConfig config,
    IPaymentGatewayAvailability availability, TenantCustomerWalletPolicy policy, TenantAccessService fundingAccess, HooshPay hoosh,
    Tetraminator tetra, UniquePay unique, AtlasPay atlas, NowPayments now, CredentialsStore credentials = null, BotRegistry registry = null)
{
    /// <summary>Customer-safe invoice delivery data; raw provider responses and API credentials are never exposed.</summary>
    /// <param name="Url">Provider-issued payment link, intended only for its paying customer.</param>
    /// <param name="CheckCallback">Compact callback identifying the persisted payment; the handler must revalidate ownership.</param>
    /// <param name="Notice">Persian customer-facing payment guidance without secrets.</param>
    /// <param name="DirectPayment">Optional AtlasPay card details kept only in this in-memory result for immediate customer display.</param>
    /// <param name="TetraminatorLinks">Optional bot/online choices for ONE Tetraminator invoice; never raw provider credentials.</param>
    public sealed record Invoice(string Url, string CheckCallback, string Notice,
        AtlasPayCustomerPaymentUi.DirectPayment DirectPayment = null, TetraminatorCustomerPaymentUi.Links TetraminatorLinks = null);

    /// <summary>Issues the shared owned/tenant HooshPay wallet invoice after its row has committed.</summary>
    /// <param name="payment">Persisted wallet-charge row, including immutable origin and amount.</param>
    /// <param name="token">Cancellation of admission revalidation and the non-retried provider call.</param>
    /// <returns>Provider creation result for the caller to apply and persist before Telegram delivery.</returns>
    /// <remarks>No provider request runs inside a database transaction. Tenant origins freshly recheck exact-owner funding;
    /// debt mode ignores saved provider opt-outs. Owned issuance freezes the campaign against the saved base amount.
    /// Failures never authorize another create or gate issued-invoice settlement.</remarks>
    /// <exception cref="InvalidOperationException">Saved intent, live gateway, amount, tenant approval or owner funding admission is invalid.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels admission or provider I/O.</exception>
    /// <example><code>payment.Apply((await charges.CreateHooshPayAsync(payment, token))?.data);</code></example>
    public async Task<HooshPayCreateInvoiceResponse> CreateHooshPayAsync(HooshPayPaymentInfo payment, CancellationToken token)
    {
        await ValidateCreationAsync(payment.Id, payment.PaymentPurpose, payment.BotId, payment.WalletOriginBotType, PaymentGateway.HooshPay, payment.AmountToman, token);
        await FreezeCampaignAsync("hooshpay", payment.Id, payment.PaymentPurpose, payment.BotId, payment.WalletOriginBotType,
            payment.TelegramUserId, payment.ChatId, payment.AmountToman, token);
        return await hoosh.CreateInvoiceAsync(payment.AmountToman, payment.OrderId, $"Wallet charge {payment.OrderId}", payment.IpnCallbackUrl, payment.ReturnUrl, token);
    }

    /// <summary>Issues the shared owned/tenant Tetraminator wallet invoice from an already persisted identity.</summary>
    /// <param name="payment">Persisted wallet charge with central callback URL.</param>
    /// <param name="token">Cancellation of revalidation and provider I/O.</param>
    /// <returns>The provider result to persist; not proof of payment.</returns>
    /// <remarks>Tenant first POST freshly classifies exact-owner funding without wallet mutation; underfunding ignores opt-outs.
    /// Owned issuance freezes the campaign against the saved base amount. Automatic retry is forbidden after any ambiguous result.</remarks>
    /// <exception cref="InvalidOperationException">Saved intent, live gateway, amount, tenant approval or owner funding admission is invalid.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels admission or provider I/O.</exception>
    /// <example><code>payment.Apply(await charges.CreateTetraminatorAsync(payment, token));</code></example>
    public async Task<TetraminatorCreateInvoiceResponse> CreateTetraminatorAsync(TetraminatorPaymentInfo payment, CancellationToken token)
    {
        await ValidateCreationAsync(payment.Id, payment.PaymentPurpose, payment.BotId, payment.WalletOriginBotType, PaymentGateway.Tetraminator, payment.AmountToman, token);
        await FreezeCampaignAsync("tetraminator", payment.Id, payment.PaymentPurpose, payment.BotId, payment.WalletOriginBotType,
            payment.TelegramUserId, payment.ChatId, payment.AmountToman, token);
        return await tetra.CreateInvoiceAsync(payment.AmountToman, payment.CallbackUrl, token);
    }

    /// <summary>Issues the shared owned/tenant UniquePay wallet invoice.</summary>
    /// <param name="payment">Persisted wallet-charge identity and positive toman amount.</param>
    /// <param name="returnUrl">Configured central return endpoint with the saved merchant hash.</param>
    /// <param name="callbackUrl">Configured central inquiry-trigger endpoint; it is not payment proof.</param>
    /// <param name="token">Cancellation of revalidation and provider I/O.</param>
    /// <returns>Provider invoice metadata to persist before displaying its link.</returns>
    /// <remarks>The row must be committed first. Tenant funding is freshly checked immediately before POST; insufficient funding ignores opt-outs.
    /// An owned offer is frozen against the base amount before HTTP. External creation stays outside write transactions and is never automatically retried.</remarks>
    /// <exception cref="InvalidOperationException">Saved intent, live gateway, amount, tenant approval or owner funding admission is invalid.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels admission or provider I/O.</exception>
    /// <example><code>payment.Apply(await charges.CreateUniquePayAsync(payment, returnUrl, callbackUrl, token));</code></example>
    public async Task<UniquePayCreateInvoiceResponse> CreateUniquePayAsync(UniquePayPaymentInfo payment, string returnUrl, string callbackUrl, CancellationToken token)
    {
        await ValidateCreationAsync(payment.Id, payment.PaymentPurpose, payment.BotId, payment.WalletOriginBotType, PaymentGateway.UniquePay, payment.BaseAmountToman, token);
        await FreezeCampaignAsync("uniquepay", payment.Id, payment.PaymentPurpose, payment.BotId, payment.WalletOriginBotType,
            payment.TelegramUserId, payment.ChatId, payment.BaseAmountToman, token);
        return await unique.CreateInvoiceAsync(payment.HashId, payment.BaseAmountToman, returnUrl, callbackUrl, token);
    }

    /// <summary>Issues the shared owned/tenant AtlasPay wallet invoice using its committed creation-attempt identity.</summary>
    /// <param name="payment">Persisted wallet row with BeginCreationAttempt already saved.</param>
    /// <param name="token">Cancellation of revalidation and non-retried creation.</param>
    /// <returns>Provider invoice metadata; settlement still requires official inquiry.</returns>
    /// <remarks>Tenant first POST freshly evaluates the exact owner's funding, overriding saved provider opt-outs only during underfunding.
    /// Owned issuance freezes the campaign against the base amount rather than the provider's gross. The caller records failure
    /// on the existing attempt; no exception or Telegram retry authorizes another create.</remarks>
    /// <exception cref="InvalidOperationException">Saved intent, live gateway, amount, tenant approval or owner funding admission is invalid.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels admission or provider I/O.</exception>
    /// <example><code>var invoice = await charges.CreateAtlasPayAsync(payment, token);</code></example>
    public async Task<AtlasPayCreateOrderResponse> CreateAtlasPayAsync(AtlasPayPaymentInfo payment, CancellationToken token)
    {
        await ValidateCreationAsync(payment.Id, payment.PaymentPurpose, payment.BotId, payment.WalletOriginBotType, PaymentGateway.AtlasPay, payment.BaseAmountToman, token);
        await FreezeCampaignAsync("atlaspay", payment.Id, payment.PaymentPurpose, payment.BotId, payment.WalletOriginBotType,
            payment.TelegramUserId, payment.ChatId, payment.BaseAmountToman, token);
        return await atlas.CreateOrderAsync(payment.MerchantOrderRef, payment.BaseAmountToman, payment.TelegramUserId, token);
    }

    /// <summary>Issues the shared owned/tenant NOWPayments wallet invoice without changing exchange-rate or transport policy.</summary>
    /// <param name="payment">Persisted crypto wallet-charge row.</param>
    /// <param name="currency">Existing configured pricing currency.</param>
    /// <param name="successUrl">Customer return URL for this originating bot.</param>
    /// <param name="cancelUrl">Customer cancellation return URL for this originating bot.</param>
    /// <param name="token">Cancellation of revalidation, canonical rate read and non-retried provider request.</param>
    /// <returns>Invoice data, including the canonical rate evidence for persistence by the caller.</returns>
    /// <remarks>Tenant first POST freshly evaluates exact-owner funding; underfunding ignores saved provider opt-outs.
    /// Owned issuance freezes the campaign against the saved toman principal, before the canonical conversion. Transport is non-retried
    /// and external creation occurs outside SQLite transactions.</remarks>
    /// <exception cref="InvalidOperationException">Saved intent, live gateway, amount, tenant approval or owner funding admission is invalid.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels admission, canonical rate lookup or provider I/O.</exception>
    /// <example><code>var invoice = await charges.CreateNowPaymentsAsync(payment, currency, successUrl, cancelUrl, token);</code></example>
    public async Task<NowPaymentsInvoiceResponse> CreateNowPaymentsAsync(SwapinoPaymentInfo payment, string currency, string successUrl, string cancelUrl, CancellationToken token)
    {
        await ValidateCreationAsync(payment.Id, payment.PaymentPurpose, payment.BotId, payment.WalletOriginBotType, PaymentGateway.NowPayments, payment.AmountToman, token);
        await FreezeCampaignAsync("nowpayments", payment.Id, payment.PaymentPurpose, payment.BotId, payment.WalletOriginBotType,
            payment.TelegramUserId, payment.ChatId, payment.AmountToman, token);
        return await now.CreateInvoiceAsync(payment.AmountToman, payment.OrderId, $"Wallet charge {payment.OrderId}", null, currency, successUrl, cancelUrl, token);
    }

    /// <summary>Freezes the platform wallet offer after admission and before the first provider request.</summary>
    /// <param name="provider">Canonical provider key matching ledger and settlement operation keys.</param>
    /// <param name="id">Positive committed provider payment id; never an upstream remote invoice id.</param>
    /// <param name="purpose">Immutable provider payment purpose, already validated as wallet_charge.</param>
    /// <param name="botId">Immutable originating internal runtime id.</param>
    /// <param name="botType">Saved owned/tenant family; tenant invoices never read or write campaigns.</param>
    /// <param name="userId">Global Telegram id read from the committed provider invoice.</param>
    /// <param name="chatId">Private Telegram destination captured in the invoice; never derived from provider data.</param>
    /// <param name="amount">Original wallet principal in whole Iranian toman, before fees.</param>
    /// <param name="token">Cancellation of the local reads and atomic snapshot write.</param>
    /// <returns>A task completing before calling the provider, even if the frozen offer is zero.</returns>
    /// <remarks>No balance changes occur. Campaign settings and issuance are serialized in users.db; existing promises
    /// never change. All registered owned bots use the same policy regardless of payer role. This does not authorize
    /// retry of a provider mutation or change the amount sent to the provider.</remarks>
    private async Task FreezeCampaignAsync(string provider, int id, string purpose, string botId, string botType,
        long userId, long chatId, long amount, CancellationToken token)
    {
        if (credentials == null || !WalletChargeCampaignService.IsEligible(purpose, botType, botId, registry)) return;
        var user = await credentials.GetUserStatusWithId(userId);
        var eligible = user != null && chatId == userId;
        await workflow.WriteAsync(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            if (await WalletChargeCampaignService.FindAsync(db, provider, id, token) != null) return 0;
            var settings = eligible ? await db.WalletChargeCampaigns.FindAsync([1], token) : null;
            var bonus = WalletChargeCampaignService.Quote(settings, amount);
            bonus.Provider = provider;
            bonus.PaymentId = id;
            bonus.BotId = botId;
            bonus.TelegramUserId = userId;
            bonus.ChatId = chatId;
            db.WalletChargeBonuses.Add(bonus);
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return 1;
        }, token);
    }

    /// <summary>Revalidates live admission immediately before the external invoice mutation for either bot family.</summary>
    /// <param name="id">Positive local provider payment id, proving the caller persisted intent first.</param>
    /// <param name="purpose">Must be wallet_charge; tenant direct orders use their existing orchestrators.</param>
    /// <param name="botId">Persisted originating runtime id.</param>
    /// <param name="botType">Persisted owned or tenant origin, never callback supplied.</param>
    /// <param name="gateway">Central provider to contact.</param>
    /// <param name="amount">Positive wallet credit amount in toman.</param>
    /// <param name="token">Cancellation of fresh permission reads.</param>
    /// <returns>A task completing only when creation remains permitted.</returns>
    /// <remarks>Tenant origin always requires both scoped policies. Owned origin never enters tenant admission and may omit them.
    /// Reads do not transfer website funds or mutate owner wallets; previously issued invoices settle outside this admission guard.</remarks>
    /// <exception cref="InvalidOperationException">Saved intent, gateway, amount, exact-store approval or owner funding admission is invalid.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels approval or funding reads.</exception>
    /// <example><code>await ValidateCreationAsync(payment.Id, payment.PaymentPurpose, payment.BotId, payment.WalletOriginBotType, gateway, amountToman, token);</code></example>
    private async Task ValidateCreationAsync(int id, string purpose, string botId, string botType, PaymentGateway gateway, long amount, CancellationToken token)
    {
        if (id <= 0 || purpose != TenantBotPaymentPurposes.WalletCharge || !availability.Snapshot.IsEnabled(gateway)
            || !IsValidAmount(gateway, amount, config)) throw new InvalidOperationException("Wallet charge admission is invalid.");
        if (botType == BotInstanceTypes.Tenant)
        {
            if (policy == null || fundingAccess == null)
                throw new InvalidOperationException("Tenant wallet admission is unavailable.");
            var store = await policy.RequireAsync(botId, token);
            var funding = store.OwnerTelegramUserId.HasValue
                ? await fundingAccess.EvaluateFundingSnapshotAsync(store.OwnerTelegramUserId.Value, token)
                : null;
            if (!IsAvailable(gateway, store, funding))
                throw new InvalidOperationException("Tenant wallet admission was revoked.");
        }
        else if (botType != BotInstanceTypes.Owned) throw new InvalidOperationException("Unknown wallet charge origin.");
    }

    /// <summary>Checks central wallet-charge availability for an approved store in its current owner financial mode.</summary>
    /// <param name="gateway">One of the supported central automatic payment gateways.</param>
    /// <param name="store">Fresh approved storefront snapshot with persisted exact-owner identity.</param>
    /// <param name="funding">Required read-only snapshot for that exact owner; null or owner restrictions fail closed.</param>
    /// <returns>True only for approved stores and live central providers, also requiring the saved preference when funding is eligible.</returns>
    /// <remarks>Insufficient funding overrides tenant provider opt-outs, never central disablement. Personal cards are excluded.
    /// A menu snapshot cannot authorize POST; creation freshly evaluates funding again.</remarks>
    /// <example><code>charges.IsAvailable(gateway, store, funding);</code></example>
    public bool IsAvailable(PaymentGateway gateway, BotInstance store, TenantAccessEvaluation funding)
        => TenantCustomerWalletPolicy.IsApproved(store) &&
           TenantPaymentGatewayPolicy.IsEnabled(store, gateway, availability.Snapshot, funding);

    /// <summary>Validates the authoritative toman amount using the same provider policies as owned wallet charging.</summary>
    /// <param name="gateway">Supported central payment gateway.</param>
    /// <param name="amount">Positive whole Iranian toman amount supplied by the wallet owner.</param>
    /// <param name="config">Global provider amount limits.</param>
    /// <returns>True when the request satisfies local amount policy; providers may impose further limits.</returns>
    public static bool IsValidAmount(PaymentGateway gateway, long amount, AppConfig config) => amount > 0 && gateway switch
    {
        PaymentGateway.HooshPay => HooshPayAmountPolicy.IsValid(amount),
        PaymentGateway.UniquePay => UniquePayAmountPolicy.IsValid(amount),
        PaymentGateway.Tetraminator => TetraminatorAmountRules.IsValid(amount, config.TetraminatorMinimumAmountToman),
        PaymentGateway.AtlasPay => AtlasPay.IsSupportedBaseAmount(amount),
        PaymentGateway.NowPayments => true,
        _ => false
    };

    /// <summary>Creates one tenant wallet-charge invoice after the conversation has consumed its confirmation.</summary>
    /// <param name="botId">Internal originating storefront id from the active runtime.</param>
    /// <param name="customerId">Telegram sender's global wallet id, never the owner id.</param>
    /// <param name="chatId">Original customer conversation chat id for durable notification.</param>
    /// <param name="amount">Validated positive whole toman credit amount.</param>
    /// <param name="gateway">Explicit central gateway chosen by this customer.</param>
    /// <param name="token">Cancellation of database and external calls; provider calls never run inside a transaction.</param>
    /// <returns>A customer invoice link and ownership-checked inquiry callback; Tetraminator also returns both optional routes in provider order.</returns>
    /// <exception cref="InvalidOperationException">Approval, owner identity, funding evaluator, gateway or amount is invalid.</exception>
    /// <remarks>The row commits before the non-retried provider create. Uncertain creation must never be automatically repeated.
    /// Required read-only owner funding is refreshed at admission and again before POST. Insufficient funding uses only live central providers regardless of tenant opt-outs.
    /// PaymentPurpose always remains wallet_charge; legitimate settlement continues after approval or funding changes.
    /// UniquePay and AtlasPay persist a rejection or inquiry-only outcome against the original reserved invoice.
    /// Tetraminator routes are persisted independently and transported together for customer choice; neither route confirms payment.</remarks>
    /// <example><code>var invoice = await charges.CreateTenantAsync(store.Id, sender.Id, chat.Id, amountToman, gateway, token);</code></example>
    public async Task<Invoice> CreateTenantAsync(string botId, long customerId, long chatId, long amount, PaymentGateway gateway, CancellationToken token)
    {
        if (policy == null || fundingAccess == null)
            throw new InvalidOperationException("Tenant wallet admission is unavailable.");
        var store = await policy.RequireAsync(botId, token);
        var funding = store.OwnerTelegramUserId.HasValue
            ? await fundingAccess.EvaluateFundingSnapshotAsync(store.OwnerTelegramUserId.Value, token)
            : null;
        if (!IsAvailable(gateway, store, funding) || !IsValidAmount(gateway, amount, config))
            throw new InvalidOperationException("Wallet charge gateway or amount is unavailable.");
        var returnUrl = $"https://t.me/{store.Username?.TrimStart('@')}?start=payment_success";
        const string notice = "فاکتور افزایش موجودی کیف پول سراسری ساخته شد. اعتبار فقط پس از تأیید رسمی درگاه افزوده می‌شود.";
        switch (gateway)
        {
            case PaymentGateway.HooshPay:
            {
                var p = HooshPayPaymentInfo.CreateWalletCharge(customerId, amount, config.HooshPayIpnUrl, returnUrl, chatId);
                p.BotId = botId; p.BotUsername = store.Username; p.WalletOriginBotType = BotInstanceTypes.Tenant; p.WalletOriginTelegramBotId = store.TelegramBotId; p.TenantOwnerTelegramUserId = store.OwnerTelegramUserId;
                workflow.Add(p); await workflow.SaveAsync(token);
                p.Apply((await CreateHooshPayAsync(p, token))?.data);
                await workflow.SaveAsync(token);
                return new(p.PaymentUrl, $"hpchk_{p.Id}", notice);
            }
            case PaymentGateway.Tetraminator:
            {
                var p = TetraminatorPaymentInfo.CreateWalletCharge(customerId, amount, config.TetraminatorCallbackUrl, chatId);
                p.BotId = botId; p.BotUsername = store.Username; p.WalletOriginBotType = BotInstanceTypes.Tenant; p.WalletOriginTelegramBotId = store.TelegramBotId; p.TenantOwnerTelegramUserId = store.OwnerTelegramUserId;
                p.CallbackUrl = TetraminatorCallbackLookup.BuildCallbackUrl(config.TetraminatorCallbackUrl, p.OrderId);
                workflow.Add(p); await workflow.SaveAsync(token);
                p.Apply(await CreateTetraminatorAsync(p, token));
                await workflow.SaveAsync(token);
                return new(p.GetPrimaryPaymentLink(), $"tmchk_{p.Id}", notice + "\n\n" + TetraminatorCustomerPaymentUi.Guidance,
                    TetraminatorLinks: new(p.PaymentLink, p.GatewayLink));
            }
            case PaymentGateway.UniquePay:
            {
                var p = UniquePayPaymentInfo.CreateWalletCharge(customerId, chatId, amount, config.UniquePayFeePercent);
                p.BotId = botId; p.BotUsername = store.Username; p.WalletOriginBotType = BotInstanceTypes.Tenant; p.WalletOriginTelegramBotId = store.TelegramBotId; p.TenantOwnerTelegramUserId = store.OwnerTelegramUserId;
                workflow.Add(p); await workflow.SaveAsync(token);
                try
                {
                    p.Apply(await CreateUniquePayAsync(p, AppendQuery(config.UniquePayReturnUrl, "hashId", p.HashId),
                        AppendQuery(config.UniquePayCallbackUrl, "hashId", p.HashId), token));
                }
                catch (Exception ex) when (p.CreationState == UniquePayCreationStates.Attempting)
                {
                    // Caller cancellation does not tell us whether the provider committed the only POST.
                    p.RecordCreateException(ex, config.UniquePayReconciliationIntervalSeconds, DateTime.UtcNow);
                    await workflow.SaveAsync(CancellationToken.None);
                    throw;
                }
                p.NextInquiryAtUtc = DateTime.UtcNow.AddSeconds(Math.Clamp(config.UniquePayReconciliationIntervalSeconds, 10, 3600));
                await workflow.SaveAsync(token);
                return new(p.PaymentLink, $"upchk_{p.Id}", notice);
            }
            case PaymentGateway.AtlasPay:
            {
                var p = AtlasPayPaymentInfo.CreateWalletCharge(customerId, chatId, amount);
                p.BotId = botId; p.BotUsername = store.Username; p.WalletOriginBotType = BotInstanceTypes.Tenant; p.WalletOriginTelegramBotId = store.TelegramBotId; p.TenantOwnerTelegramUserId = store.OwnerTelegramUserId;
                p.BeginCreationAttempt(DateTime.UtcNow);
                workflow.Add(p); await workflow.SaveAsync(token);
                AtlasPayCustomerPaymentUi.DirectPayment directPayment = null;
                try
                {
                    var created = await CreateAtlasPayAsync(p, token);
                    p.ApplyCreate(created, DateTime.UtcNow,
                        AtlasPayPollingPolicy.GetInitialNextInquiryUtc(config, DateTime.UtcNow));
                    await workflow.SaveAsync(token);
                    directPayment = AtlasPayCustomerPaymentUi.TryCreateDirectPayment(created);
                }
                catch (Exception ex) when (p.CreationState == AtlasPayCreationStates.Attempting)
                {
                    var apiError = ex as AtlasPayApiException;
                    var definitive = AtlasPay.IsDefinitiveCreateFailure(ex);
                    var code = apiError is { StatusCode: > 0 }
                        ? apiError.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        : ex is AtlasPayCreateValidationException
                            ? "validation"
                            : "create_unconfirmed";
                    var providerMessage = AtlasPay.SafeCreateErrorMessage(ex);
                    p.RecordCreationFailure(definitive, code, DateTime.UtcNow);
                    p.ErrorCode = code;
                    p.ErrorMessage = definitive
                        ? string.IsNullOrWhiteSpace(providerMessage)
                            ? "AtlasPay rejected wallet charge creation."
                            : $"AtlasPay rejected wallet charge creation: {providerMessage}"
                        : "AtlasPay wallet charge creation outcome is ambiguous; no automatic retry.";
                    await workflow.SaveAsync(CancellationToken.None);
                    throw;
                }
                return new(
                    p.CustomerStartLink,
                    $"apchk_{p.Id}",
                    AtlasPayCustomerPaymentUi.BuildLinkFallbackText(
                        p.TotalAmountToman!.Value,
                        p.PaymentDeadlineAtUtc,
                        p.TrackingCode),
                    directPayment);
            }
            case PaymentGateway.NowPayments:
            {
                var p = SwapinoPaymentInfo.CreateCryptoCharge(customerId, amount, config.NowpaymentIpnUrl,
                    chatId: chatId, baseCurrency: config.NowpaymentPriceCurrency);
                p.BotId = botId; p.BotUsername = store.Username; p.WalletOriginBotType = BotInstanceTypes.Tenant; p.WalletOriginTelegramBotId = store.TelegramBotId; p.TenantOwnerTelegramUserId = store.OwnerTelegramUserId;
                workflow.Add(p); await workflow.SaveAsync(token);
                var invoice = await CreateNowPaymentsAsync(p,
                    string.IsNullOrWhiteSpace(config.NowpaymentPriceCurrency) ? "usdtbsc" : config.NowpaymentPriceCurrency, returnUrl, returnUrl, token);
                var data = NowPaymentsPaymentRecordData.FromInvoiceResponse(invoice); data.OrderId = p.OrderId;
                p.SetNowPaymentsData(data); p.BaseAmount = invoice.price_amount; p.BaseCurrency = invoice.price_currency;
                await workflow.SaveAsync(token);
                return new(invoice.invoice_url, $"check_crypto_payment_{p.OrderId}", notice);
            }
            default: throw new InvalidOperationException("Unsupported central wallet-charge provider.");
        }
    }

    /// <summary>Adds a non-authoritative invoice lookup identity to the configured central callback endpoint.</summary>
    /// <param name="url">Configured absolute platform URL.</param>
    /// <param name="key">Provider lookup parameter name.</param>
    /// <param name="value">Saved payment identity, never payment proof.</param>
    /// <returns>An absolute URL preserving existing parameters.</returns>
    private static string AppendQuery(string url, string key, string value)
    {
        var builder = new UriBuilder(url);
        builder.Query = (string.IsNullOrWhiteSpace(builder.Query) ? "" : builder.Query.TrimStart('?') + "&") + key + "=" + Uri.EscapeDataString(value);
        return builder.Uri.AbsoluteUri;
    }
}
