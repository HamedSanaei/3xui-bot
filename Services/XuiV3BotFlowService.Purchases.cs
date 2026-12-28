using Adminbot.Application.Orders;
using Adminbot.Domain;
using Adminbot.Domain.Orders;
using Adminbot.Domain.Pricing;
using Adminbot.Services;
using Adminbot.Services.Orders;
using Adminbot.Utils;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

public partial class XuiV3BotFlowService
{
    /// <summary>Routes one authorized owned sale either to live preview validation or to the existing order's read-only recovery.</summary>
    /// <param name="botClient">Authenticated transport for the active owned bot.</param>
    /// <param name="callbackQuery">Acknowledged Telegram confirmation; never a source of price, quantity or account identity.</param>
    /// <param name="credUser">Authenticated buyer with refreshed audience role and global balance.</param>
    /// <param name="chatId">Original private Telegram chat, which must match the buyer.</param>
    /// <param name="messageId">Original Telegram approval message ID, or zero when not editable.</param>
    /// <param name="useSiteWallet">True only for the website payment action; a started order cannot switch sources.</param>
    /// <param name="mainReplyMarkup">Optional existing owned menu to restore on completion.</param>
    /// <param name="cancellationToken">Cancellation of this update; partial effects retain their business keys.</param>
    /// <returns>True once handled, including a safe refusal or an order left for recovery.</returns>
    /// <remarks>Load durable state inside the bot/user gate. Recover before checking remaining funds or today's price.
    /// No confirmation with an expired quote can start a new order. Tenant purchases use their own admission policy.</remarks>
    /// <exception cref="OperationCanceledException">The update was cancelled. No receipt or claim is reset.</exception>
    /// <example><code>return await ConfirmOwnedPurchaseAsync(client, query, profile, chat, message, false, menu, token);</code></example>
    private async Task<bool> ConfirmOwnedPurchaseAsync(ITelegramBotClient botClient, CallbackQuery callbackQuery,
        CredUser credUser, long chatId, int messageId, bool useSiteWallet, ReplyMarkup mainReplyMarkup,
        CancellationToken cancellationToken)
    {
        var botId = BotContextAccessor.CurrentBotId;
        var buyerId = credUser.TelegramUserId;
        if (chatId != buyerId || callbackQuery.From.Id != buyerId)
            return true;
        using var gate = await PurchaseConfirmations.EnterAsync($"{botId}:{buyerId}", cancellationToken);
        var user = await _state.GetUserStatus(buyerId);
        var session = user.PurchaseSessionId;
        var bound = PurchaseQuote.IsBound(session);
        var action = useSiteWallet ? "sitepay" : "ok";
        if (user.Flow != PurchaseFlowName || user.LastStep != PurchaseStepConfirm ||
            (bound && callbackQuery.Data != $"x3:{action}:{session}"))
        {
            if (messageId != 0)
                await SafeEditMessageTextAsync(botClient, chatId, messageId,
                    "این درخواست خرید منقضی شده است. لطفاً خرید را از ابتدا آغاز کنید.",
                    cancellationToken: cancellationToken);
            return true;
        }

        var retry = new InlineKeyboardMarkup(InlineKeyboardButton.WithCallbackData("🔄 پیگیری خرید", callbackQuery.Data));
        XuiOperationTiming operationTiming = null;
        try
        {
            var serverInfo = BuildConfiguredPanelServerInfo();
            var existing = await _purchaseJournal.FindAsync(botId, buyerId, session, cancellationToken);
            if (existing != null)
            {
                // Older keyboards encode the selection, not the session. Bind them to the accepted terms, not today's catalog.
                if (!bound)
                {
                    var accepted = new XuiV3PurchaseSelection
                    {
                        ServiceKey = existing.ServiceKey, TrafficGb = existing.TrafficGb,
                        DurationKey = existing.IsUnlimited ? null : existing.PlanKey,
                        UnlimitedPlanKey = existing.IsUnlimited ? existing.PlanKey : null
                    };
                    if (callbackQuery.Data != (useSiteWallet ? XuiV3PurchaseCallbacks.SiteWalletConfirm(accepted)
                            : XuiV3PurchaseCallbacks.Confirm(accepted)))
                        return true;
                }
                if (!existing.CanResume(botId, buyerId, chatId, XuiV3LinkChangeOperationStore.BuildPanelKey(serverInfo), useSiteWallet))
                {
                    await botClient.SendMessage(chatId, "این سفارش با مشخصات یا روش پرداخت دیگری ثبت شده است. برای پیگیری از همان پیام خرید استفاده کنید.",
                        cancellationToken: cancellationToken);
                    return true;
                }
                operationTiming = XuiOperationTiming.Start();
                var resumed = await _purchaseExecution.ResumeAsync(existing, serverInfo, cancellationToken);
                return await FinishOwnedPurchaseAsync(botClient, credUser, user, messageId, mainReplyMarkup, retry,
                    serverInfo, resumed.Order, resumed.Batch, operationTiming, cancellationToken);
            }

            // Callback fields cannot replace an active selection, even when the memory session survived a prior screen.
            var selection = new XuiV3PurchaseSelection
            {
                ServiceKey = user.SelectedCountry,
                AccountCount = XuiV3PurchaseService.NormalizeAccountCount(user.PendingAccountCount),
                UserComment = user.PendingUserComment
            };
            var confirmationService = FindService(selection.ServiceKey);
            if (confirmationService != null)
                RehydratePurchaseSelectionFromState(selection, confirmationService, user);

            if (confirmationService != null && !await AdmitOwnedSaleExecutionAsync(
                    botClient, chatId, credUser, user, confirmationService, cancellationToken))
                return true;

            var confirmationRecoveryTarget = DeterminePurchaseRecoveryTarget(
                confirmationService,
                selection,
                PurchaseStepConfirm,
                credUser.IsColleague);
            if (confirmationRecoveryTarget != PurchaseRecoveryTarget.None)
            {
                await RecoverPurchaseStateAsync(
                    botClient,
                    chatId,
                    messageId,
                    credUser,
                    user,
                    selection,
                    confirmationService,
                    confirmationRecoveryTarget,
                    cancellationToken);
                return true;
            }
            if (!bound && callbackQuery.Data != (useSiteWallet
                    ? XuiV3PurchaseCallbacks.SiteWalletConfirm(selection) : XuiV3PurchaseCallbacks.Confirm(selection)))
                return true;

            var resolved = _purchaseService.ResolveOwnedPurchase(selection, credUser.IsColleague);
            var accountCount = selection.AccountCount;
            var totalPrice = PricePolicy.ForAccounts(resolved.PriceToman, accountCount);
            var quote = OwnedPurchaseExecution.Quote(resolved, selection, credUser.IsColleague);
            if (bound && !quote.Matches(session))
            {
                var next = quote.Issue();
                var allowSite = await CanUseGozargahSiteWalletAsync(buyerId, totalPrice, cancellationToken);
                await _state.SaveUserStatus(new User { Id = buyerId, PurchaseSessionId = next });
                await botClient.SendMessage(chatId,
                    "🔄 شرایط خرید تغییر کرده است. لطفاً پیش‌فاکتور جدید را بررسی و تأیید کنید.\n\n" +
                    _purchaseService.BuildSummaryText(selection, resolved), parseMode: ParseMode.Html,
                    replyMarkup: BuildPurchaseConfirmKeyboard(selection, next, allowSite), cancellationToken: cancellationToken);
                return true;
            }

            if (!useSiteWallet && credUser.AccountBalance < totalPrice)
            {
                await _activityLog.LogWarningAsync(
                    "xui_v3_create_insufficient_balance",
                    credUser,
                    false,
                    new Dictionary<string, object>
                    {
                        ["serviceKey"] = resolved.Service.Key,
                        ["trafficGb"] = resolved.TrafficGb,
                        ["durationDays"] = resolved.DurationDays,
                        ["accountCount"] = accountCount,
                        ["priceToman"] = totalPrice,
                        ["balanceToman"] = credUser.AccountBalance
                    },
                    cancellationToken);

                if (messageId != 0)
                {
                    await SafeEditMessageTextAsync(
                        botClient,
                        chatId: chatId,
                        messageId: messageId,
                        text: "⛔️ موجودی کیف پول شما برای خرید کافی نیست.\n" +
                              $"💳 موجودی فعلی: {credUser.AccountBalance.FormatCurrency()}\n" +
                              $"💰 مبلغ مورد نیاز: {totalPrice.FormatCurrency()}\n\n" +
                              "برای ادامه، کیف پول خود را شارژ کنید.",
                        replyMarkup: BuildPurchaseInsufficientBalanceKeyboard(),
                        cancellationToken: cancellationToken);
                }
                return true;
            }

            if (useSiteWallet)
            {
                var eligibility = await _gozargahSiteSyncService.CheckSiteWalletEligibilityAsync(
                    credUser.TelegramUserId,
                    totalPrice,
                    cancellationToken);
                if (!eligibility.CanUse)
                {
                    if (messageId != 0)
                    {
                        await SafeEditMessageTextAsync(
                            botClient,
                            chatId: chatId,
                            messageId: messageId,
                            text: $"پرداخت با کیف پول سایت گذرگاه ممکن نیست.\n{eligibility.Message}",
                            replyMarkup: BuildPurchaseConfirmKeyboard(selection, session),
                            cancellationToken: cancellationToken);
                    }
                    return true;
                }
            }
            // Begin actual execution only after plan and wallet eligibility are valid. This deliberately excludes
            // the time the customer spent reviewing or confirming the purchase.
            operationTiming = XuiOperationTiming.Start();

            if (messageId != 0)
            {
                await SafeEditMessageTextAsync(
                    botClient,
                    chatId: chatId,
                    messageId: messageId,
                    text: "در حال ساخت اکانت، لطفاً چند لحظه صبر کنید...",
                    replyMarkup: retry, cancellationToken: cancellationToken);
            }

            if (string.IsNullOrWhiteSpace(user.PurchaseSessionId))
            {
                user.PurchaseSessionId = Guid.NewGuid().ToString("N");
                await _state.SaveUserStatus(user);
            }

            // This is the last admission boundary before provisioning. Once the durable batch starts, both
            // bot-wallet and site-wallet settlement must finish even if the global switch closes afterwards.
            if (!await AdmitOwnedSaleExecutionAsync(
                    botClient, chatId, credUser, user, resolved.Service, cancellationToken))
                return true;

            var started = await _purchaseExecution.TryStartAsync(credUser, user, chatId, serverInfo,
                selection, resolved, useSiteWallet, cancellationToken);
            if (started is not { } admitted)
            {
                await botClient.SendMessage(chatId,
                    "ثبت درخواست جدید ممکن نیست. برای بررسی سفارش قبلی با پشتیبانی تماس بگیرید و خرید را تکرار نکنید.",
                    cancellationToken: cancellationToken);
                return true;
            }
            return await FinishOwnedPurchaseAsync(botClient, credUser, user, messageId, mainReplyMarkup, retry,
                serverInfo, admitted.Order, admitted.Batch, operationTiming, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The exception may contain a panel payload, subscription URL or callback. Never log those values.
            _logger.LogWarning("Owned purchase interrupted. BotId={BotId} BuyerId={BuyerId} ErrorType={ErrorType}",
                botId, buyerId, ex.GetType().Name);
            LogXuiOperationOutcome("ساخت اکانت نسخه ۳", $"خطا ({ex.GetType().Name})", credUser, operationTiming, source: "purchase");
            if (messageId != 0)
                await SafeEditMessageTextAsync(botClient, chatId, messageId,
                    "تکمیل خرید متوقف شد. برای بررسی همین سفارش از «پیگیری خرید» استفاده کنید.",
                    replyMarkup: retry, cancellationToken: cancellationToken);
            return true;
        }
        finally
        {
            operationTiming?.Dispose();
        }
    }

    /// <summary>Projects only sealed successes and routes their private details to individually claimed deliveries.</summary>
    /// <param name="botClient">The same owned bot that accepted this purchase.</param>
    /// <param name="credUser">Authorized payer; the committed receipt, not this profile, supplies balance snapshots.</param>
    /// <param name="user">Current confirmation for the same bot and buyer.</param>
    /// <param name="messageId">Original Telegram confirmation message ID, zero when unavailable.</param>
    /// <param name="mainReplyMarkup">Optional main keyboard shown at the end of the conversation.</param>
    /// <param name="retry">Same-order follow-up button kept until delivery finishes.</param>
    /// <param name="serverInfo">Pinned authenticated panel; compensation is permitted only before any site debit attempt.</param>
    /// <param name="order">Detached, sealed order including item proofs, claims and immutable funding route.</param>
    /// <param name="bulkResult">Undelivered private details in slot order and frozen successful subtotal in whole toman.</param>
    /// <param name="operationTiming">Current execution time excluding time spent reviewing the preview.</param>
    /// <param name="cancellationToken">Cancellation leaves committed funding and Telegram send claims intact.</param>
    /// <returns>True after the customer interaction. A stopped or uncertain order never authorizes another creation.</returns>
    /// <remarks>Site refusal before debit may compensate once. An uncertain site response propagates without deletion or
    /// local fallback. Normal settlement completes before the first delivery, including after a ledger interruption.</remarks>
    /// <exception cref="InvalidOperationException">The frozen amount, receipt, or pending item evidence conflicts.</exception>
    /// <example><code>await FinishOwnedPurchaseAsync(bot, payer, state, id, menu, retry, server, saved, batch, timing, token);</code></example>
    private async Task<bool> FinishOwnedPurchaseAsync(ITelegramBotClient botClient, CredUser credUser, User user, int messageId,
        ReplyMarkup mainReplyMarkup, InlineKeyboardMarkup retry, ServerInfo serverInfo, OwnedPurchaseOrder order,
        XuiV3BulkCreationResult bulkResult, XuiOperationTiming operationTiming, CancellationToken cancellationToken)
    {
        var chatId = order.ChatId;
        var accountCount = order.Quantity;
        var useSiteWallet = order.SiteWallet;
        if (bulkResult.SuccessfulCount == 0)
        {
            var failureMessage = XuiV3UserSafeError.ForAccountCreation(
                bulkResult.Failures.FirstOrDefault()?.Message);
            await _activityLog.LogWarningAsync(
                "xui_v3_bulk_account_create_failed",
                credUser,
                false,
                new Dictionary<string, object>
                {
                    ["serviceKey"] = order.ServiceKey,
                    ["trafficGb"] = order.TrafficGb,
                    ["durationDays"] = order.DurationDays,
                    ["accountCount"] = accountCount,
                    ["priceToman"] = bulkResult.TotalRequestedPriceToman,
                    ["message"] = failureMessage
                },
                cancellationToken);

            LogXuiOperationOutcome(
                accountCount > 1 ? "ساخت انبوه اکانت نسخه ۳" : "ساخت اکانت نسخه ۳",
                "ناموفق",
                credUser,
                operationTiming,
                source: "purchase",
                requestedCount: bulkResult.RequestedCount,
                successfulCount: 0);

            if (messageId != 0)
            {
                await SafeEditMessageTextAsync(
                    botClient,
                    chatId: chatId,
                    messageId: messageId,
                    text: $"ساخت اکانت ناموفق بود.\n{failureMessage}",
                    cancellationToken: cancellationToken);
            }
            await ReturnToMainMenuAsync(
                botClient, chatId, 0, credUser, user, mainReplyMarkup, cancellationToken);
            return true;
        }

        var debit = await _purchaseSettlement.ExecuteAsync(order, cancellationToken);
        if (debit == null)
        {
            var cleared = await _purchaseExecution.CompensateRefusalAsync(order, serverInfo, bulkResult, cancellationToken);
            await _activityLog.LogWarningAsync(
                "gozargah_site_wallet_debit_failed_after_create",
                credUser,
                false,
                new Dictionary<string, object>
                {
                    ["bulkOrderId"] = bulkResult.BulkOrderId,
                    ["priceToman"] = bulkResult.TotalSuccessfulPriceToman,
                    ["compensationConfirmed"] = cleared,
                    ["error"] = "site_ineligible_before_debit"
                },
                cancellationToken);

            LogXuiOperationOutcome(
                accountCount > 1 ? "ساخت انبوه اکانت نسخه ۳" : "ساخت اکانت نسخه ۳",
                cleared ? "ساخته شد و پس از خطای تسویه برگشت خورد" : "حذف پس از خطای تسویه نیاز به بررسی دارد",
                credUser,
                operationTiming,
                source: "purchase-site-wallet",
                requestedCount: bulkResult.RequestedCount,
                successfulCount: bulkResult.SuccessfulCount);

            if (messageId != 0)
            {
                await SafeEditMessageTextAsync(
                    botClient,
                    chatId: chatId,
                    messageId: messageId,
                    text: cleared
                        ? "پرداخت از کیف پول سایت گذرگاه انجام نشد. اکانت‌های این سفارش حذف شدند."
                        : "پرداخت از کیف پول سایت گذرگاه انجام نشد. وضعیت سفارش نیاز به بررسی پشتیبانی دارد. خرید را تکرار نکنید.",
                    cancellationToken: cancellationToken);
            }
            await ReturnToMainMenuAsync(
                botClient, chatId, 0, credUser, user, mainReplyMarkup, cancellationToken);
            return true;
        }

        var bulkBeforeBalance = debit.BeforeToman;
        var bulkAfterBalance = debit.AfterToman;
        var siteWalletDebitResult = useSiteWallet
            ? GozargahSiteWalletDebitResult.Applied(bulkBeforeBalance, bulkAfterBalance) : null;
        if (!useSiteWallet)
            credUser.AccountBalance = bulkAfterBalance;
        var pending = order.Items.Where(x => x.Result == PurchaseItemResult.Applied && !x.SendStartedAtUtc.HasValue)
            .OrderBy(x => x.Position).ToArray();
        if (pending.Length != bulkResult.CreatedAccounts.Count)
            throw new InvalidOperationException("Delivery references do not match pending purchase slots.");
        if (messageId != 0 && pending.Length > 0)
        {
            await SafeEditMessageTextAsync(
                botClient,
                chatId: chatId,
                messageId: messageId,
                text: bulkResult.Success
                    ? $"✅ {bulkResult.SuccessfulCount} اکانت ساخته شد. مشخصات و QR Code در پیام‌های بعدی ارسال می‌شود."
                    : $"⚠️ {bulkResult.SuccessfulCount} اکانت ساخته شد، اما ادامه ساخت متوقف شد. مشخصات اکانت‌های موفق ارسال می‌شود.",
                parseMode: ParseMode.Html, replyMarkup: retry,
                cancellationToken: cancellationToken);
        }

        for (var i = 0; i < pending.Length; i++)
        {
            var createdAccount = bulkResult.CreatedAccounts[i];
            // Queue the committed account snapshot before delivery, without any foreground website HTTP.
            await QueueGozargahSyncBestEffortAsync(
                "create",
                () => _gozargahSiteSyncService.QueueCreateAsync(
                    ResolveGozargahSiteOwnerTelegramUserId(credUser),
                    credUser.TelegramUserId,
                    createdAccount,
                    bulkResult.BulkOrderId,
                    ResolveGozargahTenantBotId(),
                    cancellationToken: cancellationToken,
                    deferSend: true));

            var createdAccountText = _purchaseService.BuildCreatedAccountText(createdAccount);
            var connectionGuide = ConnectionGuideFlow.BuildPurchaseMarkup(ConnectionGuideFlow.OwnedPrefix,
                _clientDownloadAvailability?.Snapshot.Enabled == true);
            using var qrStream = string.IsNullOrWhiteSpace(createdAccount.SubLink) ? null
                : new MemoryStream(QrCodeGen.GenerateQRCodeWithMargin(createdAccount.SubLink, 200));
            if (!await _purchaseJournal.TryClaimAsync(pending[i], cancellationToken))
                continue;
            // After this boundary even cancellation may mean Telegram accepted the message. Never resend an uncertain slot.
            var message = qrStream != null
                ? await botClient.SendPhoto(chatId, InputFile.FromStream(qrStream, "subscription-qr.png"),
                    caption: createdAccountText, parseMode: ParseMode.Html, replyMarkup: connectionGuide,
                    cancellationToken: cancellationToken)
                : await botClient.SendMessage(chatId, createdAccountText, parseMode: ParseMode.Html,
                    replyMarkup: connectionGuide, cancellationToken: cancellationToken);
            using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await _purchaseJournal.DeliveredAsync(pending[i], message.Id, persist.Token);
            await Task.Delay(250, cancellationToken);
        }

        var uncertainDelivery = order.Items.Any(x => x.SendStartedAtUtc.HasValue && !x.MessageId.HasValue);
        if (bulkResult.Failures.Count > 0)
        {
            await botClient.SendMessage(
                chatId: chatId,
                text: BuildBulkFailureText(bulkResult),
                parseMode: ParseMode.Html,
                cancellationToken: cancellationToken);
        }

        LogV3Purchase(
            title: accountCount > 1 ? "ساخت انبوه اکانت نسخه ۳" : "ساخت اکانت نسخه ۳",
            credUser: credUser,
            priceToman: bulkResult.TotalSuccessfulPriceToman,
            beforeBalance: bulkBeforeBalance,
            afterBalance: bulkAfterBalance,
            paymentWalletSource: useSiteWallet && siteWalletDebitResult?.Success == true
                ? "کیف پول سایت گذرگاه"
                : "کیف پول ربات",
            details: BuildBulkPurchaseLogDetails(bulkResult, user.PendingUserComment),
            timing: operationTiming.Snapshot());

        var purchaseTiming = operationTiming.Snapshot();

        await _activityLog.LogBotActionAsync(
            accountCount > 1 ? "xui_v3_bulk_accounts_created" : "xui_v3_account_created",
            credUser,
            false,
            new Dictionary<string, object>
            {
                ["bulkOrderId"] = bulkResult.BulkOrderId,
                ["requestedCount"] = bulkResult.RequestedCount,
                ["successfulCount"] = bulkResult.SuccessfulCount,
                ["accountEmails"] = bulkResult.CreatedAccounts.Select(item => item.Email).ToList(),
                ["serviceKey"] = order.ServiceKey,
                ["serviceName"] = order.ServiceName,
                ["trafficGb"] = order.TrafficGb,
                ["trafficBytes"] = bulkResult.TrafficBytes,
                ["durationDays"] = order.DurationDays,
                ["unitPriceToman"] = bulkResult.UnitPriceToman,
                ["priceToman"] = bulkResult.TotalSuccessfulPriceToman,
                ["balanceBeforeToman"] = bulkBeforeBalance,
                ["balanceAfterToman"] = bulkAfterBalance,
                ["paymentSource"] = useSiteWallet && siteWalletDebitResult?.Success == true
                    ? "gozargah_site_wallet"
                    : "bot_wallet",
                ["panelApiElapsedMs"] = (long)purchaseTiming.PanelApiElapsed.TotalMilliseconds,
                ["totalElapsedMs"] = (long)purchaseTiming.TotalElapsed.TotalMilliseconds
            },
            cancellationToken);

        _sessionStore.Clear(credUser.TelegramUserId);
        await _state.ClearUserStatus(user);
        if (messageId > 0)
        {
            // The order is terminal. Failure to remove the progress keyboard must not reopen an already settled sale.
            try
            {
                await botClient.EditMessageReplyMarkup(chatId, messageId, cancellationToken: cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogDebug("Purchase follow-up button cleanup skipped. ErrorType={ErrorType}", ex.GetType().Name);
            }
        }
        await botClient.SendMessage(
            chatId: chatId,
            text: (uncertainDelivery
                    ? "وضعیت ارسال مشخصات بعضی اکانت‌ها قطعی نیست. آن‌ها را در «وضعیت اکانت‌های من» بررسی کنید؛ نیازی به خرید دوباره نیست.\n\n"
                    : "✅ خرید با موفقیت انجام شد.\n\n") +
                  BuildSelectedWalletBalanceText(useSiteWallet, bulkBeforeBalance, bulkResult.TotalSuccessfulPriceToman, bulkAfterBalance, siteWalletDebitResult) +
                  "\n\nمنوی اصلی",
            parseMode: ParseMode.Html,
            replyMarkup: mainReplyMarkup,
            cancellationToken: cancellationToken);
        return true;
    }
}
