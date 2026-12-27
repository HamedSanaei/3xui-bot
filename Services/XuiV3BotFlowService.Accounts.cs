using Adminbot.Application.Accounts;
using Adminbot.Domain;
using Adminbot.Domain.Access;
using Adminbot.Domain.Accounts;
using Adminbot.Domain.Conversations;
using Adminbot.Services;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.ReplyMarkups;

/// <summary>Shared customer account boundary for platform and tenant menus. Renewal has no management capability.</summary>
public partial class XuiV3BotFlowService
{
    /// <summary>Separates an identity mismatch from correctable non-identity fields after a link change.</summary>
    /// <param name="client">New live panel response before a repair or delivery.</param>
    /// <param name="id">Positive numeric client id from the immutable snapshot.</param>
    /// <param name="expected">Saved replacement including private UUID and the original Telegram owner.</param>
    /// <returns>True only for the intended replacement account within the current bot's ownership boundary.</returns>
    /// <remarks>A different account must never be overwritten to make the saved payload match.</remarks>
    /// <example><code>if (!IsReplacementAccount(current, id, payload)) return;</code></example>
    private static bool IsReplacementAccount(XuiV3Client client, int id, XuiV3ClientPayload expected) =>
        id > 0 && client?.Id == id && client.Email == expected.Email &&
        !string.IsNullOrWhiteSpace(expected.Uuid) && ChangeLinkTextEquals(expected.Uuid, client.Uuid) &&
        ClientBelongsToUser(client, expected.TgId);

    /// <summary>Guards link status, cancellation and confirmation, including the store's duplicate-claim result.</summary>
    /// <param name="operation">Possibly absent durable link row resolved by its opaque key.</param>
    /// <param name="actor">Positive Telegram sender authenticated in this receiver.</param>
    /// <returns>True only for this sender in the exact original bot.</returns>
    /// <remarks>Operation keys can appear in status messages and are not authorization.</remarks>
    /// <example><code>if (!OwnsLinkOperation(operation, sender.Id)) return;</code></example>
    internal static bool OwnsLinkOperation(XuiV3LinkChangeOperation operation, long actor) =>
        actor > 0 && operation?.TelegramUserId == actor &&
        string.Equals(operation.BotId, BotContextAccessor.CurrentBotId, StringComparison.Ordinal);

    /// <summary>Rejects a recycled panel id before preparing a durable identity change.</summary>
    /// <param name="operation">Persisted original identity; not the replacement generated after confirmation.</param>
    /// <param name="client">Live list row or full pre-mutation snapshot; null means absent.</param>
    /// <returns>True for the same original name, numeric id, UUID and subscription identity.</returns>
    /// <remarks>Only for pre-mutation checks. Recovery after a committed change must use the saved new target.</remarks>
    /// <example><code>if (!MatchesLinkTarget(operation, live)) return;</code></example>
    internal static bool MatchesLinkTarget(XuiV3LinkChangeOperation operation, XuiV3Client client) =>
        client is { Id: > 0 } && operation.ClientId == client.Id &&
        !string.IsNullOrWhiteSpace(client.Email) && operation.OldEmail == client.Email &&
        string.Equals(operation.OldUuid ?? "", client.Uuid ?? "", StringComparison.OrdinalIgnoreCase) &&
        operation.OldSubId == (string.IsNullOrWhiteSpace(client.SubId) ? client.Email : client.SubId);

    /// <summary>Creates the access policy from the current receiver, never a callback-supplied bot.</summary>
    /// <param name="actor">Authenticated positive Telegram sender id from the current update.</param>
    /// <returns>Bot-scoped access policy; an unknown bot kind grants no access.</returns>
    /// <remarks>Applies equally to list, search, account-number lookup and mutations.</remarks>
    /// <example><code>var access = CustomerAccess(profile.TelegramUserId);</code></example>
    private static AccountAccess CustomerAccess(long actor) =>
        BotOwnershipKindParser.TryParse(BotContextAccessor.CurrentBotType, out var kind)
            ? new AccountAccess(new ConversationKey(BotContextAccessor.CurrentBotId, actor), kind)
            : default;

    /// <summary>Builds a proof using stable panel fields, not the editable comment, remaining quota or last update time.</summary>
    /// <param name="client">Required panel snapshot; its private fields stay in process.</param>
    /// <param name="actor">Authenticated numeric Telegram sender in the active bot.</param>
    /// <returns>Request-local signer/verifier that cannot bind a foreign or unidentifiable account.</returns>
    /// <remarks>Keep panel credentials out of buttons, persisted state and logs.</remarks>
    /// <example><code>var token = AccountProof(client, sender).Bind(command);</code></example>
    private AccountActionProof AccountProof(XuiV3Client client, long actor) =>
        new(CustomerAccess(actor), ReadAccountOwnership(client),
            XuiV3LinkChangeOperationStore.BuildPanelKey(BuildConfiguredPanelServerInfo()), _appConfig.XuiV3ApiToken,
            client.Id, client.Email, client.Uuid, XuiV3ClientUsageResolver.ReadLongExtra(client, "createdAt"),
            client.Password, client.SubId);

    /// <summary>Signs a management button or sends an unbindable target back to safe navigation.</summary>
    /// <param name="proof">Required proof for the displayed client and actual recipient.</param>
    /// <param name="command">Non-secret route from the callback builder, including its numeric target and origin.</param>
    /// <returns>Bound command, or a list refresh with no management authority.</returns>
    /// <remarks>Renewal, pagination and home routes are separate and are not signed by this helper.</remarks>
    /// <example><code>var data = BindAccount(proof, XuiV3PurchaseCallbacks.AccountConfigs(client.Id));</code></example>
    private static string BindAccount(AccountActionProof proof, string command) =>
        proof.Bind(command) ?? XuiV3PurchaseCallbacks.AccountList(0);

    /// <summary>Reads an unambiguous current panel record and verifies the original signed selection before any action.</summary>
    /// <param name="clientId">Untrusted panel-local numeric id parsed from a button or saved comment step.</param>
    /// <param name="command">Whole untrusted signed action. Old numeric-only commands cannot authorize anything.</param>
    /// <param name="actor">Authenticated Telegram sender in the active owned or tenant bot.</param>
    /// <param name="cancellationToken">Update lifetime for the read-only panel requests.</param>
    /// <returns>Verified current client or null on missing proof, denied ownership, replacement or panel failure.</returns>
    /// <remarks>Does not log credentials, issue mutations, grant renewal rights or modify state.</remarks>
    /// <example><code>var client = await ReadManagedAccountAsync(id, data, sender, token);</code></example>
    private async Task<XuiV3Client> ReadManagedAccountAsync(int? clientId, string command, long actor, CancellationToken cancellationToken)
    {
        if (clientId is not > 0 || command is not { Length: > 23 and <= 64 } || command[^23] != ':')
            return null;

        try
        {
            var server = BuildConfiguredPanelServerInfo();
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            budget.CancelAfter(ApiServicev3.ResolveForegroundReadOverallBudget(_appConfig));
            var response = await ApiServicev3.GetClientsAsync(server, _configuration, budget.Token, XuiV3RequestExecutionPolicy.ForegroundRead);
            if (!response.Success || response.Obj == null) return null;
            var matches = response.Obj.Where(item => item.Id == clientId).Take(2).ToList();
            if (matches.Count != 1 || !ClientBelongsToUser(matches[0], actor)) return null;
            var listProof = AccountProof(matches[0], actor).Accepts(command);
            // A card built from full details can have a creation marker omitted from the list.
            if (!listProof && XuiV3ClientUsageResolver.ReadLongExtra(matches[0], "createdAt") > 0) return null;
            var detail = await ReadAccountDetailAsync(server, matches[0], actor, budget.Token);
            return detail != null && (listProof || AccountProof(detail, actor).Accepts(command)) ? detail : null;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("XUI account access lookup failed. clientId={ClientId}, failureType={FailureType}", clientId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Checks the live detail against the selected list row before using its full ownership metadata.</summary>
    /// <param name="server">Configured XUI panel that supplied the list; contains a private token.</param>
    /// <param name="selected">Required list row; an id or account name alone is insufficient.</param>
    /// <param name="actor">Positive Telegram sender; tenants must also match the original storefront.</param>
    /// <param name="cancellationToken">Cancels the single read-only detail request.</param>
    /// <returns>Detached detail with list membership and traffic, or null on missing or contradictory identity.</returns>
    /// <remarks>Never trust a missing list comment as evidence of an unscoped legacy account in another tenant.</remarks>
    /// <example><code>var current = await ReadAccountDetailAsync(server, item, sender, token);</code></example>
    private async Task<XuiV3Client> ReadAccountDetailAsync(ServerInfo server, XuiV3Client selected, long actor, CancellationToken cancellationToken)
    {
        if (selected == null || !ClientBelongsToUser(selected, actor) || string.IsNullOrWhiteSpace(selected.Email)) return null;
        XuiV3Client detail;
        try
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            budget.CancelAfter(ApiServicev3.ResolveForegroundReadOverallBudget(_appConfig));
            var response = await ApiServicev3.GetClientAsync(server, _configuration, selected.Email, budget.Token,
                suppressIdentifierBearingRetryLogs: true);
            if (!response.Success) return null;
            detail = response.Obj;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("XUI account detail unavailable. clientId={ClientId}, failureType={FailureType}", selected.Id, ex.GetType().Name);
            return null;
        }
        if (detail == null || !ClientBelongsToUser(detail, actor) ||
            detail.Id != 0 && detail.Id != selected.Id || !string.Equals(detail.Email, selected.Email, StringComparison.Ordinal) ||
            !string.Equals(detail.Uuid ?? "", selected.Uuid ?? "", StringComparison.OrdinalIgnoreCase))
            return null;

        var created = XuiV3ClientUsageResolver.ReadLongExtra(selected, "createdAt");
        var observed = XuiV3ClientUsageResolver.ReadLongExtra(detail, "createdAt");
        if (created > 0 && observed > 0 && created != observed) return null;
        if (string.IsNullOrWhiteSpace(selected.Uuid) &&
            (selected.Password != detail.Password || selected.SubId != detail.SubId || created != observed)) return null;

        // Retain the list creation marker for subsequent proofs even when the detail omits extensions.
        var current = BuildCanonicalChangeLinkClient(selected, detail, selected.InboundIds ?? detail.InboundIds,
            selected.Traffic ?? detail.Traffic);
        current.SubId = detail.SubId ?? selected.SubId;
        return current;
    }

    /// <summary>Dispatches a customer action only after checking the sender, signed command and live account.</summary>
    /// <param name="botClient">Active owned or tenant Telegram transport, never selected by callback data.</param>
    /// <param name="query">Original untrusted callback, already acknowledged by the outer router.</param>
    /// <param name="callback">Parsed route including numeric client id, source and optional page.</param>
    /// <param name="profile">Authenticated customer profile matching the Telegram sender, not a merchant or payer.</param>
    /// <param name="cancellationToken">Cancellation for panel reads and the selected handler.</param>
    /// <returns>Completes after one rejection or one authorized action. No alternative action is tried on failure.</returns>
    /// <remarks>Only the two-step delete confirmation may delete. Timing includes authorization reads for audited writes.
    /// Link changes retain the durable operation guard.
    /// Neither exact external search nor renewal state grants a management capability.</remarks>
    /// <example><code>await DispatchAccountActionAsync(bot, query, route, customer, token);</code></example>
    private async Task DispatchAccountActionAsync(ITelegramBotClient botClient, CallbackQuery query,
        XuiV3PurchaseCallback callback, CredUser profile, CancellationToken cancellationToken)
    {
        if (query.From?.Id != profile.TelegramUserId || query.Message?.Chat.Id != profile.TelegramUserId) return;
        var chatId = query.Message.Chat.Id;
        var messageId = query.Message.MessageId;
        var page = callback.Page ?? 0;
        var fromSearch = callback.Action.StartsWith("as", StringComparison.Ordinal);
        using var timing = callback.Action is "adel" or "asdel" or "acct" or "asacct" ? XuiOperationTiming.Start() : null;
        var client = await ReadManagedAccountAsync(callback.ClientId, query.Data, profile.TelegramUserId, cancellationToken);
        if (client == null)
        {
            await botClient.SendMessage(chatId,
                "اعتبار این دکمه یا مالکیت اکانت تأیید نشد. لطفاً اکانت را دوباره از فهرست انتخاب کنید.",
                replyMarkup: new InlineKeyboardMarkup(InlineKeyboardButton.WithCallbackData(
                    "بازگشت به لیست", XuiV3PurchaseCallbacks.AccountList(0))), cancellationToken: cancellationToken);
            return;
        }

        switch (callback.Action)
        {
            case "aview" or "asv":
                await SendOrEditTextAsync(botClient, chatId, messageId,
                    BuildV3ClientInfo(client, BuildConfiguredPanelServerInfo(), profile.IsColleague, IsClientRenewable(client)),
                    Telegram.Bot.Types.Enums.ParseMode.Html,
                    BuildAccountDetailsKeyboard(client, profile.TelegramUserId, page, IsClientRenewable(client), fromSearch),
                    cancellationToken);
                break;
            case "acfg":
                await HandleAccountConfigsCallbackAsync(botClient, chatId, client, cancellationToken);
                break;
            case "ach" or "asch":
                await HandleAccountChangeLinkCallbackAsync(botClient, chatId, messageId, profile, client, page, fromSearch, cancellationToken);
                break;
            case "acom" or "ascom":
                await HandleAccountCommentStartCallbackAsync(botClient, chatId, messageId, profile, client, page, fromSearch, cancellationToken);
                break;
            case "adelask" or "asdelask":
                await HandleAccountDeleteAskCallbackAsync(botClient, chatId, messageId, profile, client, page, fromSearch, cancellationToken);
                break;
            case "adel" or "asdel":
                await HandleAccountDeleteConfirmCallbackAsync(botClient, chatId, messageId, profile, client, page, fromSearch, timing, cancellationToken);
                break;
            case "acct" or "asacct" when callback.AccountOperation is "en" or "dis":
                await HandleAccountStateCallbackAsync(botClient, chatId, messageId, profile, client, page,
                    fromSearch, callback.AccountOperation == "en", timing, cancellationToken);
                break;
        }
    }
}
