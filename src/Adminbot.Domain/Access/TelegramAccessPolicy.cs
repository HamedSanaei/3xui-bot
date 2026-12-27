namespace Adminbot.Domain.Access;

/// <summary>
/// Pure access-control policies governing global super-admins, emergency control paths, customer blocking, owned phone
/// verification, and stale storefront owner callback authorization.
/// </summary>
/// <remarks>
/// Every predicate in this class is pure and fail-closed. Display names, usernames, callback text, and conversation
/// state never establish authority; callers must always pass authenticated numeric Telegram sender ids and reloaded
/// configuration or store records.
/// </remarks>
public static class TelegramAccessPolicy
{
    /// <summary>
    /// Determines whether an authenticated Telegram sender is explicitly listed in the global super-admin allow-list.
    /// </summary>
    /// <param name="actorTelegramUserId">
    /// Numeric Telegram user id from <c>Message.From.Id</c> or <c>CallbackQuery.From.Id</c>. Non-positive ids are
    /// always denied.
    /// </param>
    /// <param name="superAdminIds">
    /// Current global <c>AdminsUserIds</c> allow-list from live application configuration. A null or empty sequence
    /// denies all actors.
    /// </param>
    /// <returns>
    /// <c>true</c> only when <paramref name="actorTelegramUserId"/> is positive and explicitly present in
    /// <paramref name="superAdminIds"/>; otherwise <c>false</c>.
    /// </returns>
    /// <remarks>
    /// Colleague status and tenant store ownership never confer global super-admin authority.
    /// </remarks>
    /// <example>
    /// <code>
    /// var allowed = TelegramAccessPolicy.IsGlobalSuperAdmin(message.From.Id, appConfig.AdminsUserIds);
    /// </code>
    /// </example>
    public static bool IsGlobalSuperAdmin(long actorTelegramUserId, IEnumerable<long>? superAdminIds)
    {
        if (actorTelegramUserId <= 0 || superAdminIds == null)
            return false;

        foreach (var id in superAdminIds)
        {
            if (id == actorTelegramUserId)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Determines whether a customer update must be rejected because of the global account block flag.
    /// </summary>
    /// <param name="isSuperAdmin">
    /// Whether the authenticated sender passed <see cref="IsGlobalSuperAdmin"/>. Configured super-admins cannot be
    /// locked out of administrative controls by a customer block flag.
    /// </param>
    /// <param name="isProfileBlocked">
    /// Global <c>CredUser.IsBlocked</c> flag read from <c>credentials.db</c> for this Telegram user.
    /// </param>
    /// <returns>
    /// <c>true</c> when the update must be refused with the global block notice; <c>false</c> when routing may proceed.
    /// </returns>
    /// <remarks>
    /// Evaluated after bot-scoped navigation reset and before business handlers so even <c>/start</c> or
    /// <c>/refresh</c> cannot bypass a global block.
    /// </remarks>
    /// <example>
    /// <code>
    /// if (TelegramAccessPolicy.IsGloballyBlocked(isSuperAdmin, credUser?.IsBlocked == true)) return;
    /// </code>
    /// </example>
    public static bool IsGloballyBlocked(bool isSuperAdmin, bool isProfileBlocked) =>
        !isSuperAdmin && isProfileBlocked;

    /// <summary>
    /// Authorizes the narrowly scoped receiver-side emergency inbox control path.
    /// </summary>
    /// <param name="receivingBotId">
    /// Exact internal runtime bot id of the receiver handling the update. Must match <paramref name="defaultBotId"/>
    /// exactly; blank values fail closed.
    /// </param>
    /// <param name="defaultBotId">
    /// Internal runtime bot id of the configured default control bot.
    /// </param>
    /// <param name="defaultBotKind">
    /// Ownership kind of the configured default bot. Tenant bots are never authorized as emergency control hosts.
    /// </param>
    /// <param name="actorTelegramUserId">
    /// Numeric Telegram user id from <c>Message.From.Id</c>, never from command arguments.
    /// </param>
    /// <param name="isPrivateChat">
    /// <c>true</c> only when Telegram reports a private chat. Group and channel messages are denied.
    /// </param>
    /// <param name="superAdminIds">
    /// Current global super-admin Telegram user id allow-list.
    /// </param>
    /// <returns>
    /// <c>true</c> only when all emergency control-plane constraints hold simultaneously; otherwise <c>false</c>.
    /// </returns>
    /// <remarks>
    /// Enforces ADR-007's emergency admin path boundary: the control path stays reachable when durable customer inbox
    /// capacity is saturated, while preventing tenant owners, non-default bots, or group chats from reading or resolving
    /// operational recovery receipts.
    /// </remarks>
    /// <example>
    /// <code>
    /// var allowed = TelegramAccessPolicy.CanAccessEmergencyInboxControl(
    ///     botId, defaultBot.Id, BotOwnershipKind.Owned, actorId, isPrivateChat: true, adminIds);
    /// </code>
    /// </example>
    public static bool CanAccessEmergencyInboxControl(
        string? receivingBotId,
        string? defaultBotId,
        BotOwnershipKind defaultBotKind,
        long actorTelegramUserId,
        bool isPrivateChat,
        IEnumerable<long>? superAdminIds) =>
        isPrivateChat &&
        !string.IsNullOrWhiteSpace(receivingBotId) &&
        !string.IsNullOrWhiteSpace(defaultBotId) &&
        string.Equals(receivingBotId, defaultBotId, StringComparison.Ordinal) &&
        defaultBotKind != BotOwnershipKind.Tenant &&
        IsGlobalSuperAdmin(actorTelegramUserId, superAdminIds);

    /// <summary>
    /// Authorizes high-priority owned-bot super-admin panel navigation such as <c>🗽 Admin</c> and <c>📑 Menu</c>.
    /// </summary>
    /// <param name="botKind">Ownership family of the active receiving bot.</param>
    /// <param name="actorTelegramUserId">Authenticated sender's numeric Telegram user id.</param>
    /// <param name="superAdminIds">Current global super-admin allow-list.</param>
    /// <returns>
    /// <c>true</c> only inside an owned bot for an explicitly configured global super-admin; otherwise <c>false</c>.
    /// </returns>
    /// <remarks>
    /// Tenant storefronts and assistant bots never expose the platform administration menu.
    /// </remarks>
    /// <example>
    /// <code>
    /// if (!TelegramAccessPolicy.CanAccessOwnedSuperAdminPanel(botKind, message.From.Id, adminIds)) return false;
    /// </code>
    /// </example>
    public static bool CanAccessOwnedSuperAdminPanel(
        BotOwnershipKind botKind,
        long actorTelegramUserId,
        IEnumerable<long>? superAdminIds) =>
        botKind == BotOwnershipKind.Owned &&
        IsGlobalSuperAdmin(actorTelegramUserId, superAdminIds);

    /// <summary>
    /// Authorizes a private-chat super-admin control callback or command whose target chat must equal the actor's id.
    /// </summary>
    /// <param name="botKind">Ownership family of the active receiving bot.</param>
    /// <param name="isPrivateChat">Whether the Telegram chat containing the control message is private.</param>
    /// <param name="chatId">Numeric Telegram chat id of the control message.</param>
    /// <param name="actorTelegramUserId">Authenticated sender's numeric Telegram user id.</param>
    /// <param name="superAdminIds">Current global super-admin allow-list.</param>
    /// <returns>
    /// <c>true</c> only when the action runs in a private owned-bot chat owned by the super-admin actor; otherwise
    /// <c>false</c>.
    /// </returns>
    /// <remarks>
    /// Protects live platform switches (such as owned phone-verification settings) from forged group callbacks or
    /// tenant contexts.
    /// </remarks>
    /// <example>
    /// <code>
    /// var allowed = TelegramAccessPolicy.CanAccessPrivateOwnedSuperAdminControl(
    ///     BotOwnershipKind.Owned, isPrivateChat: true, chatId, actorId, adminIds);
    /// </code>
    /// </example>
    public static bool CanAccessPrivateOwnedSuperAdminControl(
        BotOwnershipKind botKind,
        bool isPrivateChat,
        long chatId,
        long actorTelegramUserId,
        IEnumerable<long>? superAdminIds) =>
        isPrivateChat &&
        chatId == actorTelegramUserId &&
        CanAccessOwnedSuperAdminPanel(botKind, actorTelegramUserId, superAdminIds);

    /// <summary>
    /// Checks whether an owned customer must verify an Iranian mobile number before entering the main menu or trial flow.
    /// </summary>
    /// <param name="requirementEnabled">Live <c>ownedPhoneVerificationRequired</c> switch snapshot.</param>
    /// <param name="verifiedPhoneNumber">Previously stored verified phone number from global <c>credentials.db</c>.</param>
    /// <returns>
    /// <c>true</c> when verification is enabled and the user has no stored verified phone number; otherwise <c>false</c>.
    /// </returns>
    /// <remarks>
    /// Super-admins and recognized payment-return commands are routed separately before this customer entry check.
    /// </remarks>
    /// <example>
    /// <code>
    /// if (TelegramAccessPolicy.NeedsOwnedPhoneVerification(snapshot.Enabled, profile?.PhoneNumber)) { ... }
    /// </code>
    /// </example>
    public static bool NeedsOwnedPhoneVerification(bool requirementEnabled, string? verifiedPhoneNumber) =>
        requirementEnabled && string.IsNullOrWhiteSpace(verifiedPhoneNumber);

    /// <summary>
    /// Verifies that a decoded storefront owner callback still matches the exact reloaded owner, store number, and
    /// optimistic store revision.
    /// </summary>
    /// <param name="actorTelegramUserId">Authenticated callback sender's numeric Telegram user id.</param>
    /// <param name="persistedOwnerTelegramUserId">Reloaded <c>BotInstance.OwnerTelegramUserId</c> from users.db.</param>
    /// <param name="persistedStoreNumber">Reloaded stable one-based <c>BotInstance.TenantStoreNumber</c>.</param>
    /// <param name="callbackStoreNumber">Storefront number parsed from the <c>TBM:</c> callback envelope.</param>
    /// <param name="persistedRevisionTicks">
    /// Reloaded store revision ticks (<c>(UpdatedAtUtc ?? CreatedAtUtc).Ticks</c>) from users.db.
    /// </param>
    /// <param name="callbackRevisionTicks">Store revision ticks carried by the callback envelope.</param>
    /// <param name="requireExactRevision">
    /// <c>true</c> for state-mutating settings/enable/price/broadcast actions that must reject stale buttons;
    /// <c>false</c> for read-only panel navigation that only checks owner and store identity.
    /// </param>
    /// <returns>
    /// <c>true</c> only when the actor is the reloaded store's owner, the positive store numbers match, and any
    /// required revision check matches identically; otherwise <c>false</c>.
    /// </returns>
    /// <remarks>
    /// Enforces ADR-007 and risk R1: switching stores, losing ownership, or pressing a stale button from an older panel
    /// message can never mutate another storefront or trigger unauthorized financial/settings changes.
    /// </remarks>
    /// <example>
    /// <code>
    /// var allowed = TelegramAccessPolicy.IsStorefrontOwnerCallbackAuthorized(
    ///     actorId, store.OwnerTelegramUserId, store.TenantStoreNumber, callbackStoreNumber,
    ///     currentRevisionTicks, callbackRevisionTicks, requireExactRevision: true);
    /// </code>
    /// </example>
    public static bool IsStorefrontOwnerCallbackAuthorized(
        long actorTelegramUserId,
        long? persistedOwnerTelegramUserId,
        int? persistedStoreNumber,
        int callbackStoreNumber,
        long persistedRevisionTicks,
        long callbackRevisionTicks,
        bool requireExactRevision = true)
    {
        if (actorTelegramUserId <= 0 ||
            persistedOwnerTelegramUserId != actorTelegramUserId ||
            persistedStoreNumber is not > 0 ||
            callbackStoreNumber <= 0 ||
            persistedStoreNumber.Value != callbackStoreNumber)
        {
            return false;
        }

        return !requireExactRevision || persistedRevisionTicks == callbackRevisionTicks;
    }
}
