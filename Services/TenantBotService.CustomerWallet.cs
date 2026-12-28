using Adminbot.Domain;
using Adminbot.Domain.Pricing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;
using Adminbot.Utils;

public partial class TenantBotService
{
    /// <summary>Owned-bot super-admin reply-keyboard action that opens tenant customer-wallet grant management.</summary>
    /// <remarks>This is exactly equivalent to <c>/tenantwallet</c>; both routes converge on the same authorization and nonce flow.</remarks>
    internal const string TenantWalletAdminMenuAction = "💰 مدیریت کیف پول فروشگاه‌ها";
    /// <summary>Routes approved customer wallet actions without entering the owned renewal engine.</summary>
    /// <param name="client">Current tenant Telegram client.</param>
    /// <param name="update">Customer update; its authenticated sender selects the global wallet.</param>
    /// <param name="customer">Global profile loaded from that sender.</param>
    /// <param name="state">Existing conversation state scoped to this bot and sender.</param>
    /// <param name="token">Cancellation of admission and the existing fulfillment saga.</param>
    /// <returns>True for wallet actions, including rejected stale actions.</returns>
    /// <remarks>Fresh persisted approval is mandatory. Callback data never supplies a trusted price or wallet owner.
    /// A discounted purchase stages net minus wholesale in whole toman; transactional admission verifies the bound
    /// quote again before the existing idempotent credentials-wallet debit.
    /// Underfunded owners keep customer access and use the live owned-bot central gateway set, ignoring saved store
    /// provider preferences. Personal-card top-ups require restored owner funding before a new receipt order is created.
    /// New order activation and first debit require the live global sale/renewal switch. Exact committed receipts bypass
    /// admission and continue settlement/recovery even when the category, owner funding, or storefront approval later closes.
    /// Personal-card checkout checks the shared pending slot before displaying deposit details. A local customer block
    /// prevents new funding admission and leaves previously accepted wallet evidence recoverable.
    /// The wallet home displays only the customer's numeric Telegram id and current balance, retaining charge/history/back actions.
    /// Tetraminator invoices display the saved bot and online routes in that order with single-payment guidance;
    /// the existing inquiry callback remains responsible for ownership and payment verification.</remarks>
    /// <exception cref="OperationCanceledException">The caller cancels approval, funding, state, or fulfillment work.</exception>
    /// <example><code>if (await TryHandleCustomerWalletAsync(client, update, customer, state, token)) return;</code></example>
    private async Task<bool> TryHandleCustomerWalletAsync(ITelegramBotClient client, Update update, CredUser customer, User state, CancellationToken token)
    {
        var callback = update.CallbackQuery;
        var action = callback?.Data ?? update.Message?.Text;
        var amountInput = callback == null && state?.Flow == "tenant-wallet-charge" && state.LastStep == "amount";
        if (amountInput && action is "/start" or "بازگشت")
        { await _state.ClearUserStatus(state); return false; }
        var quotedWallet = action?.StartsWith("TN:DQ:", StringComparison.Ordinal) == true
            && action.EndsWith(":W", StringComparison.Ordinal);
        var purchase = action?.StartsWith("TN:PAYWALLET:", StringComparison.Ordinal) == true;
        var renewal = action?.StartsWith("TN:RNWALLET:", StringComparison.Ordinal) == true;
        var history = action == "📒 تراکنش‌های من" || action?.StartsWith("TCW:h:", StringComparison.Ordinal) == true;
        if (!amountInput && !purchase && !renewal && !quotedWallet && !history && action != "💰 کیف پول"
            && action?.StartsWith("TCW:", StringComparison.Ordinal) != true) return false;
        var actor = callback?.From.Id ?? update.Message?.From?.Id ?? 0;
        var chat = callback?.Message?.Chat.Id ?? update.Message?.Chat.Id ?? actor;
        if (actor <= 0 || customer?.TelegramUserId != actor) return true;
        BotInstance store;
        try { store = await _serviceProvider.GetRequiredService<TenantCustomerWalletPolicy>().RequireAsync(BotContextAccessor.CurrentBotId, token); }
        catch (InvalidOperationException)
        {
            if (callback != null)
                await SafeAnswerCallbackQueryAsync(client, callback.Id, "کیف پول مشتری در این فروشگاه فعال نیست.", showAlert: true, cancellationToken: token);
            else
                await client.SendMessage(chat, "کیف پول مشتری در این فروشگاه فعال نیست.", cancellationToken: token);
            return true;
        }
        if (!await EnsureTenantCustomerJoinAsync(client, chat, actor, store, token))
        {
            if (callback != null)
                await SafeAnswerCallbackQueryAsync(client, callback.Id, "ابتدا در کانال عضو شوید.", showAlert: true, cancellationToken: token);
            return true;
        }
        if (callback != null) await SafeAnswerCallbackQueryAsync(client, callback.Id, cancellationToken: token);
        if (action == "TCW:charge")
        {
            await _state.SaveUserStatus(new User { Id = actor, Flow = "tenant-wallet-charge", LastStep = "amount" });
            await client.SendMessage(chat, "مبلغ افزایش موجودی کیف پول سراسری را به تومان وارد کنید.\nروش‌های فعال همین فروشگاه، شامل کارت‌به‌کارت شخصی در صورت فعال بودن، در مرحله بعد نمایش داده می‌شوند.", cancellationToken: token);
            return true;
        }
        var charges = _serviceProvider.GetRequiredService<WalletChargeApplicationService>();
        if (amountInput)
        {
            if (!long.TryParse(action?.PersianNumbersToEnglish(), out var amount) || amount <= 0)
            { await client.SendMessage(chat, "مبلغ مثبت و معتبر به تومان وارد کنید.", cancellationToken: token); return true; }
            var nonce = Guid.NewGuid().ToString("N");
            await _state.SaveUserStatus(new User { Id = actor, Flow = "tenant-wallet-charge", LastStep = "gateway",
                ConfigLink = amount.ToString(System.Globalization.CultureInfo.InvariantCulture), SubLink = nonce });
            var gateways = new[] { PaymentGateway.HooshPay, PaymentGateway.Tetraminator, PaymentGateway.UniquePay, PaymentGateway.AtlasPay, PaymentGateway.NowPayments };
            var funding = await GetTenantPaymentAccessAsync(store, token);
            var rows = gateways.Where(g => charges.IsAvailable(g, store, funding) && WalletChargeApplicationService.IsValidAmount(g, amount, _appConfig))
                .Select(g => new[] { InlineKeyboardButton.WithCallbackData(TenantPaymentProviderLabel(g.ToString()), $"TCW:g:{(int)g}:{nonce}") }).ToList();
            if (TenantPaymentGatewayPolicy.IsPersonalCardEnabled(store, funding))
                rows.Add(new[] { InlineKeyboardButton.WithCallbackData("🧾 کارت‌به‌کارت به فروشگاه | ریالی", $"TCW:card:{nonce}") });
            rows.Add(new[] { InlineKeyboardButton.WithCallbackData("بازگشت به کیف پول", "TCW:home") });
            await client.SendMessage(chat, $"مبلغ افزایش موجودی: {amount:N0} تومان\nیکی از روش‌های پرداخت فعال این فروشگاه را انتخاب کنید. درگاه‌های مرکزی پس از تایید، هم کیف پول شما و هم کیف پول مالک فروشگاه را شارژ می‌کنند؛ کارت‌به‌کارت شخصی فقط کیف پول شما را افزایش می‌دهد.",
                replyMarkup: new InlineKeyboardMarkup(rows), cancellationToken: token);
            return true;
        }
        if (action?.StartsWith("TCW:card:", StringComparison.Ordinal) == true)
        {
            var parts = action.Split(':');
            if (parts.Length != 3 || state.Flow != "tenant-wallet-charge" || state.LastStep != "gateway" ||
                state.SubLink != parts[2] || !long.TryParse(state.ConfigLink, out var amount))
            { await client.SendMessage(chat, "این درخواست منقضی شده است. کیف پول را دوباره باز کنید.", cancellationToken: token); return true; }
            var refusal = await ReadTenantCardAdmissionRefusalAsync(store.Id, actor, token);
            if (refusal != null)
            { await client.SendMessage(chat, refusal, cancellationToken: token); return true; }
            if (!TenantPaymentGatewayPolicy.IsPersonalCardEnabled(store, await GetTenantPaymentAccessAsync(store, token)))
            { await client.SendMessage(chat, "کارت‌به‌کارت شخصی این فروشگاه در حال حاضر فعال نیست.", cancellationToken: token); return true; }
            await _state.ClearUserStatus(state);
            await CreateTenantWalletCardChargeAsync(client, store, customer, chat, amount, token);
            return true;
        }

        if (action?.StartsWith("TCW:g:", StringComparison.Ordinal) == true)
        {
            var parts = action.Split(':');
            if (parts.Length != 4 || state.Flow != "tenant-wallet-charge" || state.LastStep != "gateway" || state.SubLink != parts[3]
                || !int.TryParse(parts[2], out var gateway) || !long.TryParse(state.ConfigLink, out var amount))
            { await client.SendMessage(chat, "این درخواست منقضی شده است. کیف پول را دوباره باز کنید.", cancellationToken: token); return true; }
            if (await _workflow.ReadAsync(db => TenantCustomerAdmission.IsBlockedAsync(db, store.Id, actor, token)))
                throw new TenantCustomerBlockedException();
            // Consume before the non-idempotent provider create. A replay cannot issue another invoice.
            await _state.ClearUserStatus(state);
            try
            {
                var invoice = await charges.CreateTenantAsync(store.Id, actor, chat, amount, (PaymentGateway)gateway, token);
                if (invoice.DirectPayment != null)
                {
                    await client.SendMessage(
                        chat,
                        AtlasPayCustomerPaymentUi.BuildDirectPaymentText(invoice.DirectPayment),
                        parseMode: ParseMode.Html,
                        replyMarkup: AtlasPayCustomerPaymentUi.BuildKeyboard(
                            invoice.Url,
                            invoice.CheckCallback,
                            directCard: true),
                        cancellationToken: token);
                }
                else if ((PaymentGateway)gateway == PaymentGateway.AtlasPay)
                {
                    await client.SendMessage(
                        chat,
                        invoice.Notice,
                        parseMode: ParseMode.Html,
                        replyMarkup: AtlasPayCustomerPaymentUi.BuildKeyboard(
                            invoice.Url,
                            invoice.CheckCallback,
                            directCard: false),
                        cancellationToken: token);
                }
                else if (invoice.TetraminatorLinks != null)
                {
                    await client.SendMessage(chat, invoice.Notice,
                        replyMarkup: TetraminatorCustomerPaymentUi.BuildKeyboard(invoice.TetraminatorLinks.PaymentLink,
                            invoice.TetraminatorLinks.GatewayLink, invoice.CheckCallback), cancellationToken: token);
                }
                else
                {
                    await client.SendMessage(chat, invoice.Notice, replyMarkup: new InlineKeyboardMarkup(new[] {
                        new[] { InlineKeyboardButton.WithUrl("پرداخت در درگاه مرکزی", invoice.Url) },
                        new[] { InlineKeyboardButton.WithCallbackData("بررسی وضعیت پرداخت", invoice.CheckCallback) }
                    }), cancellationToken: token);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var apiError = ex as AtlasPayApiException;
                var providerMessage = AtlasPay.SafeProviderErrorMessage(apiError);
                _logger.LogWarning(
                    "Tenant wallet invoice unavailable. BotId={BotId} ErrorType={ErrorType} StatusCode={StatusCode} ProviderMessage={ProviderMessage}",
                    store.Id,
                    ex.GetType().Name,
                    apiError?.StatusCode ?? 0,
                    providerMessage ?? "-");
                await client.SendMessage(chat, "فاکتور قابل نمایش نیست. نتیجه درخواست برای بررسی محفوظ است؛ پرداخت یا برداشت خودکار تکرار نمی‌شود.", cancellationToken: token);
            }
            return true;
        }
        if (history)
        {
            var page = action.StartsWith("TCW:h:", StringComparison.Ordinal) && int.TryParse(action[6..], out var parsed) ? Math.Clamp(parsed, 0, 10000) : 0;
            var (items, total) = await _walletLedgerService.GetPageAsync(actor, page, 8, token);
            var lines = items.Select(x => $"{x.CreatedAtUtc:yyyy-MM-dd} | {x.Direction} | {x.AmountToman:N0} تومان | {x.Reason} | {x.Provider}");
            await client.SendMessage(chat, "📒 تراکنش‌های کیف پول سراسری شما\n" + string.Join("\n", lines),
                replyMarkup: new InlineKeyboardMarkup(new[] {
                    new[] { InlineKeyboardButton.WithCallbackData("صفحه بعد", $"TCW:h:{page + 1}") },
                    new[] { InlineKeyboardButton.WithCallbackData("کیف پول", "TCW:home") }
                }), cancellationToken: token);
            return true;
        }
        if (purchase || renewal || quotedWallet)
        {
            var funding = _serviceProvider.GetRequiredService<TenantCustomerWalletFunding>();
            TenantBotOrder order;
            if (quotedWallet)
            {
                var parts = action.Split(':');
                if (parts.Length != 4 || !ParseDiscountId(parts[2], out var quoteId) || quoteId <= 0
                    || callback?.Message == null)
                {
                    await client.SendMessage(chat, "پیش‌فاکتور نامعتبر است؛ خرید را دوباره آغاز کنید.", cancellationToken: token);
                    return true;
                }
                var quote = await LoadPurchaseDiscountQuoteAsync(quoteId, store.Id, actor, chat,
                    callback.Message.MessageId, token);
                if (quote == null || (quote.State != TenantDiscountQuoteStates.Open
                    && (quote.State != TenantDiscountQuoteStates.Admitted || quote.SelectedProvider != "W"))
                    || (quote.State == TenantDiscountQuoteStates.Open && quote.ExpiresAtUtc <= DateTime.UtcNow))
                {
                    await client.SendMessage(chat, "این پیش‌فاکتور منقضی یا با روش دیگری ثبت شده است؛ خرید را دوباره آغاز کنید.", cancellationToken: token);
                    return true;
                }
                var selection = PARSESELECTIONFROMPAYACTION(quote.SelectionKey);
                if (quote.State == TenantDiscountQuoteStates.Admitted && quote.OrderId.HasValue)
                {
                    var admittedOrder = await _workflow.ReadAsync(db => db.TenantBotOrders.AsNoTracking()
                        .SingleOrDefaultAsync(x => x.Id == quote.OrderId && x.TenantBotId == store.Id
                            && x.CustomerTelegramUserId == actor && x.CustomerChatId == chat
                            && x.PaymentProvider == "wallet", token));
                    if (admittedOrder != null)
                    {
                        var receipt = await funding.ReadPaidEvidenceAsync(admittedOrder, token);
                        if (receipt != null)
                        {
                            await funding.ReconcileReceiptAsync(admittedOrder, receipt, token);
                            await FULFILLPAIDTENANTORDERASYNC(admittedOrder, "customer-wallet", null, null, false, token);
                            return true;
                        }
                    }
                }
                if (!TryCurrentPurchaseQuotePrice(store, selection, quote, out var price))
                {
                    await client.SendMessage(chat, "تعرفه تغییر کرده است؛ خرید را دوباره آغاز کنید.", cancellationToken: token);
                    return true;
                }
                if (!PurchaseDiscountPaymentMethods(store, quote.NetToman, await GetTenantPaymentAccessAsync(store, token)).Any(x => x.Provider == "W"))
                {
                    await client.SendMessage(chat, "پرداخت با کیف پول برای مبلغ این پیش‌فاکتور فعال نیست؛ پیش‌فاکتور تازه بگیرید.", cancellationToken: token);
                    return true;
                }
                if (!await EnsureTenantPurchaseSelectionIsCurrentAsync(client, callback, store, selection, token)) return true;
                order = CreateTenantOrder(store, customer, chat, selection, price, "wallet");
                order.SalePriceToman = quote.NetToman;
                order.ProfitToman = PricePolicy.Margin(quote.NetToman, price.BaseCostToman);
                var admissionKey = $"tcw-quote:{store.Id}:{actor}:{chat}:{callback.Message.MessageId}";
                try
                {
                    order = await funding.AdmitQuotedAsync(order, admissionKey, quote.Id, callback.Message.MessageId,
                        quote.SelectionKey, price.SalePriceToman, price.BaseCostToman, token);
                }
                catch (InvalidOperationException)
                {
                    await client.SendMessage(chat, "کد، ظرفیت یا پیش‌فاکتور تغییر کرده است؛ خرید را دوباره آغاز کنید.", cancellationToken: token);
                    return true;
                }
            }
            else if (purchase)
            {
                var selection = PARSESELECTIONFROMPAYACTION(action["TN:PAYWALLET:".Length..]);
                if (callback?.Message != null && await _serviceProvider.GetRequiredService<TenantDiscountService>()
                    .HasQuoteForMessageAsync(store.Id, actor, chat, callback.Message.MessageId, token))
                {
                    await client.SendMessage(chat, "این پیش‌فاکتور به کد تخفیف متصل است؛ از دکمه‌های همان پیش‌فاکتور استفاده کنید.", cancellationToken: token);
                    return true;
                }
                if (selection != null && callback?.Message != null)
                {
                    var admissionKey = $"tcw:{store.Id}:{actor}:{chat}:{callback.Message.MessageId}";
                    var original = await _workflow.ReadAsync(db => db.TenantBotOrders.AsNoTracking().SingleOrDefaultAsync(x =>
                        x.CustomerWalletAdmissionKey == admissionKey && x.TenantBotId == store.Id
                        && x.CustomerTelegramUserId == actor && x.CustomerChatId == chat && x.PaymentProvider == "wallet"
                        && x.OrderKind == TenantBotOrderKinds.Purchase && x.ServiceKey == selection.ServiceKey
                        && x.TrafficGb == selection.TrafficGb && x.DurationKey == selection.DurationKey
                        && x.UnlimitedPlanKey == selection.UnlimitedPlanKey, token));
                    // Receipt proof, not an admitted unpaid row, authorizes replay before the live sale/catalog gate.
                    if (original != null && await funding.ReadPaidEvidenceAsync(original, token) is { } receipt)
                    {
                        await funding.ReconcileReceiptAsync(original, receipt, token);
                        await FULFILLPAIDTENANTORDERASYNC(original, "customer-wallet", null, null, false, token);
                        return true;
                    }
                }
                if (selection == null || callback.Message == null || !await EnsureTenantPurchaseSelectionIsCurrentAsync(client, callback, store, selection, token)) return true;
                var price = CalculateTenantPrice(store, selection);
                order = CreateTenantOrder(store, customer, chat, selection, price, "wallet");
                // Multiple clicks on one invoice message identify one sale even when Telegram update ids differ.
                order = await funding.AdmitAsync(order, $"tcw:{store.Id}:{actor}:{chat}:{callback.Message.MessageId}", token);
            }
            else
            {
                if (!int.TryParse(action["TN:RNWALLET:".Length..], out var id)) return true;
                order = await _workflow.ReadAsync(db => db.TenantBotOrders.AsNoTracking().SingleOrDefaultAsync(x =>
                    x.Id == id && x.CustomerTelegramUserId == actor && x.TenantBotId == store.Id && x.OrderKind == TenantBotOrderKinds.Renew, token));
                if (order == null) return true;
                if (order.PaymentProvider != "wallet")
                {
                    order = await GetPendingTenantRenewOrderAsync(id, store, customer, token);
                    if (order == null) return true;
                    try { order = await funding.AdmitAsync(order, $"tcw-renew:{id}", token); }
                    catch (InvalidOperationException)
                    {
                        await client.SendMessage(chat, "سهمیه یا روش پرداخت این تمدید تغییر کرده است؛ تایید تازه ثبت کنید.", cancellationToken: token);
                        return true;
                    }
                }
                else if (await funding.ReadPaidEvidenceAsync(order, token) == null)
                {
                    // An insufficient-balance attempt is still unpaid; its old quote cannot bypass live renewal checks.
                    order = await GetPendingTenantRenewOrderCoreAsync(id, store, customer, token, allowCustomerWallet: true);
                    if (order == null) return true;
                }
            }
            long? freshGross = null, freshBase = null;
            if (order.TenantDiscountCodeId.HasValue && await funding.ReadPaidEvidenceAsync(order, token) == null)
            {
                try
                {
                    var selected = new XuiV3PurchaseSelection
                    {
                        ServiceKey = order.ServiceKey, TrafficGb = order.TrafficGb,
                        DurationKey = order.DurationKey, UnlimitedPlanKey = order.UnlimitedPlanKey
                    };
                    var fresh = CalculateTenantPrice(store, selected);
                    freshGross = fresh.SalePriceToman;
                    freshBase = fresh.BaseCostToman;
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OverflowException)
                {
                    await client.SendMessage(chat, "تعرفه یا سرویس تغییر کرده است؛ خرید را دوباره آغاز کنید.", cancellationToken: token);
                    return true;
                }
            }
            if (await funding.ReadPaidEvidenceAsync(order, token) == null &&
                !await EnsureTenantOrderSalesEnabledAsync(client, callback, order, token)) return true;
            bool paid;
            try { paid = await funding.DebitAsync(order, token, freshGross, freshBase); }
            catch (InvalidOperationException)
            {
                await client.SendMessage(chat, "نتیجه برداشت این سفارش برای بررسی محفوظ است؛ برداشت خودکار تکرار نمی‌شود. برای خرید جدید پیش‌فاکتور تازه بگیرید.", cancellationToken: token);
                return true;
            }
            if (!paid)
            {
                var currentStore = await _workflow.ReadAsync(db => db.BotInstances.AsNoTracking().SingleOrDefaultAsync(x => x.Id == store.Id, token));
                var freshQuoteNotice = order.DiscountInvoiceAttemptState != null
                    ? "\nاین سفارش بسته شد؛ پس از افزایش موجودی، خرید یا تایید تمدید تازه ثبت کنید." : string.Empty;
                await client.SendMessage(chat, $"موجودی کیف پول کافی نیست.\nموجودی: {await _credentialsDbContext.GetAccountBalance(actor):N0} تومان\nمبلغ لازم: {order.SalePriceToman:N0} تومان{freshQuoteNotice}",
                    replyMarkup: TenantCustomerWalletPolicy.IsApproved(currentStore)
                        ? new InlineKeyboardMarkup(InlineKeyboardButton.WithCallbackData("افزایش موجودی", "TCW:charge")) : null,
                    cancellationToken: token);
                return true;
            }
            await FULFILLPAIDTENANTORDERASYNC(order, "customer-wallet", null, null, false, token);
            return true;
        }
        await client.SendMessage(chat, $"💰 کیف پول\n🆔 آیدی عددی: {actor}\n💳 موجودی: {(await _credentialsDbContext.GetAccountBalance(actor)).FormatCurrency()}",
            replyMarkup: new InlineKeyboardMarkup(new[] {
                new[] { InlineKeyboardButton.WithCallbackData("افزایش موجودی", "TCW:charge") },
                new[] { InlineKeyboardButton.WithCallbackData("📒 تراکنش‌های من", "TCW:h:0") },
                new[] { InlineKeyboardButton.WithCallbackData("بازگشت به فروشگاه", "TN:home") }
            }), cancellationToken: token);
        return true;
    }

    /// <summary>Resumes paid customer-wallet orders from durable proof after restart or approval revocation.</summary>
    /// <param name="orderId">Internal users.db tenant order id selected by recovery.</param>
    /// <param name="token">Host cancellation propagated to the existing fulfillment saga.</param>
    /// <returns>A task completing after receipt reconciliation and existing guarded fulfillment.</returns>
    /// <remarks>No automatic debit is permitted. Refund authorization remains terminal for provisioning.</remarks>
    public async Task RecoverCustomerWalletOrderAsync(int orderId, CancellationToken token)
    {
        var order = await _workflow.ReadAsync(db => db.TenantBotOrders.AsNoTracking().SingleOrDefaultAsync(x => x.Id == orderId, token));
        if (order?.PaymentProvider != "wallet" || order.IsFulfilled) return;
        if (order.CustomerWalletState == "definitive_failed" || order.PaymentStatus == TenantBotOrderStatuses.DiscountExpired) return;
        var funding = _serviceProvider.GetRequiredService<TenantCustomerWalletFunding>();
        if (order.CustomerWalletState is "refund_pending" or "refunded")
        { await funding.RefundRejectedAsync(order.Id, token); return; }
        var receipt = await funding.ReadPaidEvidenceAsync(order, token);
        if (receipt == null) return;
        await funding.ReconcileReceiptAsync(order, receipt, token);
        await FULFILLPAIDTENANTORDERASYNC(order, "customer-wallet-recovery", null, null, false, token);
    }

    /// <summary>Creates a manual personal-card wallet top-up only while the exact store owner's funding permits it.</summary>
    /// <param name="client">Required Telegram client for the current tenant; card details are sent only through this bot.</param>
    /// <param name="store">Required persisted tenant snapshot; its global owner Telegram id selects the shared owner funding.</param>
    /// <param name="customer">Required authenticated customer's global Telegram profile, never the store owner substituted for the sender.</param>
    /// <param name="chatId">Telegram chat id of this customer's conversation in the current tenant bot.</param>
    /// <param name="amountToman">Requested wallet credit in whole Iranian toman; must be greater than zero.</param>
    /// <param name="token">Cancellation of the fresh funding read, order persistence, bot-scoped state and Telegram delivery.</param>
    /// <returns>A task completing after the receipt order is saved and this store's card instructions are sent.</returns>
    /// <remarks>
    /// Admission requires a positive owner bot wallet or a usable Gozargah wallet at the configured site threshold.
    /// This read is financial-mode admission only: it never transfers owner funds or changes saved card preferences.
    /// The owner receives the card transfer outside the platform. Approval credits only the customer's shared wallet;
    /// no owner mirror, XUI fulfillment, provisional account, base-cost debit, or referral side effect is allowed.
    /// Already-issued receipt evidence remains settleable after owner funding falls; only new top-ups use this gate.
    /// The receipt target is scoped by the current tenant bot plus customer Telegram id, not by the owner.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The amount is nonpositive, card configuration is absent, or fresh owner funding forbids personal-card payment.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels an admission read, persistence, or delivery operation.</exception>
    /// <example><code>await CreateTenantWalletCardChargeAsync(client, store, customer, chatId, 100_000, token);</code></example>
    private async Task CreateTenantWalletCardChargeAsync(
        ITelegramBotClient client,
        BotInstance store,
        CredUser customer,
        long chatId,
        long amountToman,
        CancellationToken token)
    {
        if (amountToman <= 0 || !TenantPaymentGatewayPolicy.IsPersonalCardEnabled(store, await GetTenantPaymentAccessAsync(store, token)))
            throw new InvalidOperationException("Tenant personal card wallet charge is unavailable.");

        var order = new TenantBotOrder
        {
            OrderId = CreateTenantOrderId(store, customer.TelegramUserId),
            TenantBotId = store.Id,
            TenantBotUsername = store.Username,
            OwnerTelegramUserId = store.OwnerTelegramUserId ?? 0,
            CustomerTelegramUserId = customer.TelegramUserId,
            CustomerChatId = chatId,
            CustomerUsername = customer.Username,
            CustomerFirstName = customer.FirstName,
            CustomerLastName = customer.LastName,
            OrderKind = TenantBotOrderKinds.WalletCharge,
            AccountCount = 0,
            SalePriceToman = amountToman,
            BaseCostToman = 0,
            ProfitToman = 0,
            PaymentProvider = "tenant_card",
            PaymentStatus = TenantBotOrderStatuses.AwaitingReceipt,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow
        };
        _workflow.Add(order);
        await _workflow.SaveAsync(token);
        await _state.SetPendingReceiptTargetAsync(customer.TelegramUserId, order.Id, token);

        await client.SendMessage(
            chatId,
            "💳 <b>شارژ کیف پول با کارت‌به‌کارت فروشگاه</b>\n\n" +
            $"مبلغ دقیق: <code>{Html(amountToman.FormatCurrency())}</code>\n" +
            $"شماره کارت: <code>{Html(store.TenantCardNumber)}</code>\n" +
            $"نام صاحب کارت: <b>{Html(store.TenantCardHolderName)}</b>\n" +
            $"شماره پیگیری: <code>{Html(order.OrderId)}</code>\n\n" +
            "مبلغ را دقیق واریز کنید و سپس عکس رسید را همینجا بفرستید. پس از تایید مالک فروشگاه، فقط موجودی کیف پول شما به همین مبلغ افزایش پیدا می‌کند.",
            parseMode: ParseMode.Html,
            replyMarkup: BuildTenantCardPaymentKeyboard(order),
            cancellationToken: token);
    }

    /// <summary>Persists a short-lived confirmation in the owned bot/user conversation, binding approval to the displayed storefront.</summary>
    /// <param name="BotId">Internal storefront id in users.db.</param>
    /// <param name="TelegramBotId">Verified BotFather identity at display time.</param>
    /// <param name="OwnerId">Storefront owner's Telegram user id at display time.</param>
    /// <param name="ExpiresAtUtc">UTC deadline after which confirmation is rejected.</param>
    /// <param name="Revision">Persisted storefront modification ticks used to reject stale confirmations.</param>
    private sealed record WalletApprovalPanel(string BotId, long TelegramBotId, long OwnerId, DateTime ExpiresAtUtc, long Revision);

    /// <summary>Lists/searches storefronts and processes super-admin-only customer-wallet approval from owned bots.</summary>
    /// <param name="client">Current owned bot client; never a tenant-owner-controlled client.</param>
    /// <param name="update">Telegram update whose authenticated sender supplies the administrator identity.</param>
    /// <param name="token">Cancellation of reads, permission persistence and Telegram delivery.</param>
    /// <returns>True when the wallet administration command or callback was consumed, including rejected attempts.</returns>
    /// <remarks>Use the super-admin menu action or /tenantwallet with an optional username, brand, internal id or owner id.
    /// Confirmation callbacks carry only a nonce and expire after five minutes. Tenant owners can only toggle their separate
    /// opt-in after a grant; they cannot grant permission. Every grant mutation rechecks configured super-admin authority.</remarks>
    public async Task<bool> TryHandleWalletAdminAsync(ITelegramBotClient client, Update update, CancellationToken token)
    {
        var callback = update.CallbackQuery;
        var text = update.Message?.Text;
        var isMenuAction = string.Equals(text, TenantWalletAdminMenuAction, StringComparison.Ordinal);
        if (callback?.Data?.StartsWith("TWA:", StringComparison.Ordinal) != true
            && !isMenuAction
            && text != "/tenantwallet"
            && text?.StartsWith("/tenantwallet ", StringComparison.Ordinal) != true) return false;
        var actor = callback?.From.Id ?? update.Message?.From?.Id ?? 0;
        var chat = callback?.Message?.Chat.Id ?? update.Message?.Chat.Id ?? actor;
        if (BotContextAccessor.CurrentBotType != BotInstanceTypes.Owned || actor <= 0 || _appConfig.AdminsUserIds?.Contains(actor) != true)
        {
            await client.SendMessage(chat, "دسترسی مجاز نیست.", cancellationToken: token);
            return true;
        }
        if (callback == null)
        {
            var search = !isMenuAction && text.Length > 13 ? text[13..].Trim() : "";
            var rows = await _workflow.ReadAsync(db => db.BotInstances.AsNoTracking()
                .Where(x => x.Type == BotInstanceTypes.Tenant && (search == "" || x.Id.Contains(search)
                    || (x.Username != null && x.Username.Contains(search)) || (x.BrandName != null && x.BrandName.Contains(search))
                    || x.OwnerTelegramUserId.ToString() == search))
                .OrderBy(x => x.OwnerTelegramUserId).ThenBy(x => x.TenantStoreNumber).Take(30).ToListAsync(token));
            await client.SendMessage(chat, "مدیریت مجوز کیف پول مشتری\nبرای جستجو: /tenantwallet نام یا شناسه مالک\nحداکثر ۳۰ نتیجه:\n\nمجوز مدیر و فعال‌سازی مالک مستقل هستند؛ کیف پول فقط با هر دو فعال می‌شود.",
                replyMarkup: new InlineKeyboardMarkup(rows.Select(x => new[] { InlineKeyboardButton.WithCallbackData(
                    $"{x.BrandName ?? x.Username ?? x.Id} | {(TenantCustomerWalletPolicy.HasValidGrant(x) ? "مجوز✅" : "مجوز❌")} | {(x.TenantCustomerWalletOwnerEnabled ? "مالک✅" : "مالک❌")}",
                    $"TWA:o:{x.OwnerTelegramUserId}:{x.TenantStoreNumber}") })), cancellationToken: token);
            return true;
        }
        await SafeAnswerCallbackQueryAsync(client, callback.Id, cancellationToken: token);
        var parts = callback.Data.Split(':');
        if (parts.Length == 4 && parts[1] == "o" && long.TryParse(parts[2], out var owner) && int.TryParse(parts[3], out var number))
        {
            var store = await _workflow.ReadAsync(db => db.BotInstances.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Type == BotInstanceTypes.Tenant && x.OwnerTelegramUserId == owner && x.TenantStoreNumber == number, token));
            if (store?.TelegramBotId is not > 0) { await client.SendMessage(chat, "هویت ربات فروشگاه ثبت نشده است.", cancellationToken: token); return true; }
            var nonce = Guid.NewGuid().ToString("N");
            await _state.SaveUserStatus(new User { Id = actor, Flow = "tenant-wallet-admin", LastStep = "confirm",
                ConfigLink = nonce, SubLink = JsonConvert.SerializeObject(new WalletApprovalPanel(store.Id, store.TelegramBotId.Value, owner, DateTime.UtcNow.AddMinutes(5), (store.UpdatedAtUtc ?? store.CreatedAtUtc).Ticks)) });
            await client.SendMessage(chat,
                $"فروشگاه: {store.BrandName} @{store.Username}\nشناسه: {store.Id}\nمالک: {owner}\nربات: {store.TelegramBotId}\nروشن بودن فروشگاه: {store.Enabled}\nمجوز سوپرادمین: {TenantCustomerWalletPolicy.HasValidGrant(store)}\nفعال‌سازی توسط مالک: {store.TenantCustomerWalletOwnerEnabled}\nوضعیت نهایی کیف پول: {TenantCustomerWalletPolicy.IsApproved(store)}\nتأییدکننده: {store.TenantCustomerWalletApprovedByTelegramUserId}\nزمان تأیید: {store.TenantCustomerWalletApprovedAtUtc:O}\n\n⚠️ اعطای مجوز به‌تنهایی کیف پول را فعال نمی‌کند. مالک همان فروشگاه باید بعداً از پنل مدیریتی خودش آن را فعال کند.",
                replyMarkup: new InlineKeyboardMarkup(new[] {
                    new[] { InlineKeyboardButton.WithCallbackData("اعطای مجوز کیف پول به مالک", "TWA:y:" + nonce) },
                    new[] { InlineKeyboardButton.WithCallbackData("لغو مجوز کیف پول مشتری", "TWA:n:" + nonce) }
                }), cancellationToken: token);
            return true;
        }
        var state = await _state.GetUserStatus(actor);
        WalletApprovalPanel panel = null;
        if (state.Flow == "tenant-wallet-admin" && state.LastStep == "confirm" && parts.Length == 3 && state.ConfigLink == parts[2])
            panel = JsonConvert.DeserializeObject<WalletApprovalPanel>(state.SubLink ?? "null");
        if (panel == null || panel.ExpiresAtUtc <= DateTime.UtcNow || parts[1] is not ("y" or "n"))
        { await client.SendMessage(chat, "این پنل منقضی شده است. /tenantwallet را دوباره باز کنید.", cancellationToken: token); return true; }
        try
        {
            await _serviceProvider.GetRequiredService<TenantCustomerWalletPolicy>().SetAsync(actor, panel.BotId,
                panel.TelegramBotId, panel.OwnerId, parts[1] == "y", token, panel.Revision);
            await _state.ResetUserStatus(new User { Id = actor });
            await client.SendMessage(chat,
                parts[1] == "y"
                    ? "✅ مجوز کیف پول برای این فروشگاه صادر شد. کیف پول هنوز خاموش است و مالک باید آن را از پنل مدیریتی فروشگاه فعال کند."
                    : "⛔️ مجوز کیف پول لغو شد و فعال‌سازی مالک نیز خاموش شد. عملیات مالی قبلاً commit‌شده همچنان از مسیر recovery امن ادامه می‌یابد.",
                cancellationToken: token);
        }
        catch (InvalidOperationException)
        { await client.SendMessage(chat, "هویت فروشگاه تغییر کرده است. /tenantwallet را دوباره باز کنید.", cancellationToken: token); }
        return true;
    }
}
