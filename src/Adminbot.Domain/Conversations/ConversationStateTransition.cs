namespace Adminbot.Domain.Conversations;

/// <summary>
/// Immutable snapshot of one bot-scoped conversation row, separating transient flow fields from long-lived markers.
/// </summary>
/// <remarks>
/// Mirrors <c>BotUserState</c> in pure BCL so conversation transition rules, store-switch draft cancellation, reset
/// boundaries, and readiness checks can be tested and reused without EF Core or Telegram SDK types (ADR-008).
/// </remarks>
public sealed record ConversationStateSnapshot
{
    /// <summary>Selected storefront database id for owner input in this owned-bot/user conversation.</summary>
    public string? OwnerStoreId { get; init; }

    /// <summary>Store-bound owner discount editor draft JSON; cleared on store switch or conversation reset.</summary>
    public string? OwnerDiscountDraftJson { get; init; }

    /// <summary>Store-bound owner pricing editor draft JSON; cleared on store switch or conversation reset.</summary>
    public string? OwnerPricingDraftJson { get; init; }

    /// <summary>Tenant renewal discount selection JSON; cleared with the conversation and revalidated at admission.</summary>
    public string? RenewalDiscountSelectionJson { get; init; }

    /// <summary>Purchase quote awaiting customer discount code input; cleared by reset, never by partial null updates.</summary>
    public int? PurchaseDiscountQuoteId { get; init; }

    /// <summary>Selected service or legacy country key.</summary>
    public string? SelectedCountry { get; init; }

    /// <summary>Selected duration key or legacy period label.</summary>
    public string? SelectedPeriod { get; init; }

    /// <summary>Selected account/plan type marker.</summary>
    public string? Type { get; init; }

    /// <summary>Active flow identifier (for example purchase, renewal, or owner settings).</summary>
    public string? Flow { get; init; }

    /// <summary>Current step identifier inside <see cref="Flow"/>.</summary>
    public string? LastStep { get; init; }

    /// <summary>Selected traffic amount text (legacy <c>TotoalGB</c> column).</summary>
    public string? TotalGb { get; init; }

    /// <summary>Temporary target email, order reference, or legacy config link field.</summary>
    public string? ConfigLink { get; init; }

    /// <summary>Temporary subscription link or search payload.</summary>
    public string? SubLink { get; init; }

    /// <summary>Temporary account email input.</summary>
    public string? Email { get; init; }

    /// <summary>Temporary displayed price string (legacy <c>_ConfigPrice</c> column).</summary>
    public string? ConfigPrice { get; init; }

    /// <summary>Selected payment method key; defaults to <c>credit</c>.</summary>
    public string? PaymentMethod { get; init; } = "credit";

    /// <summary>Normalized XUI client UUID pinning the renewal target; never grants management rights.</summary>
    public string? RenewTargetUuid { get; init; }

    /// <summary>Stable renewal confirmation session id reused across retries until conversation clear.</summary>
    public string? RenewalSessionId { get; init; }

    /// <summary>Stable owned purchase session id scoped to this conversation.</summary>
    public string? PurchaseSessionId { get; init; }

    /// <summary>Evidence mode for temporary renewal service-family resolution.</summary>
    public string? RenewalServiceResolutionMode { get; init; }

    /// <summary>Pending bulk account count; cleared to zero on reset.</summary>
    public int PendingAccountCount { get; init; }

    /// <summary>Pending customer comment text; cleared on reset.</summary>
    public string? PendingUserComment { get; init; }

    /// <summary>Long-lived monotonic account counter preserved across transient resets.</summary>
    public int AccountCounter { get; init; }

    /// <summary>Long-lived legacy free-trial timestamp preserved across transient resets.</summary>
    public DateTime LastFreeAcc { get; init; } = DateTime.MinValue;

    /// <summary>Long-lived national trial timestamp preserved across transient resets.</summary>
    public DateTime LastFreeNationalAcc { get; init; } = DateTime.MinValue;

    /// <summary>Long-lived normal trial timestamp preserved across transient resets.</summary>
    public DateTime LastFreeNormalAcc { get; init; } = DateTime.MinValue;

    /// <summary>
    /// Durable tenant receipt upload target id (<c>PendingReceiptOrderDbId</c>). Preserved across ordinary
    /// conversation resets so navigating to <c>/start</c> or a guide does not drop an active receipt upload binding.
    /// </summary>
    public int? PendingReceiptOrderDbId { get; init; }
}

/// <summary>
/// Pure domain transition rules for one bot-scoped Telegram conversation (ADR-008).
/// </summary>
/// <remarks>
/// Keeps exact compatibility with persisted <c>BotUserState</c> partial-update and clear semantics while guaranteeing
/// that transient resets never erase long-lived trial cooldowns, counters, pending receipt targets, or another bot's
/// conversation.
/// </remarks>
public static class ConversationStateTransition
{
    /// <summary>
    /// Applies a partial conversation update to an existing bot-scoped snapshot.
    /// </summary>
    /// <param name="current">
    /// Existing persisted state for this <see cref="ConversationKey"/>. Must not be <c>null</c>.
    /// </param>
    /// <param name="partial">
    /// Partial update carrying fields to merge. Following ADR-008 legacy partial-update rules, <c>null</c> preserves the
    /// existing string field while an explicit empty string (<c>""</c>) clears it.
    /// </param>
    /// <returns>
    /// A new <see cref="ConversationStateSnapshot"/> with the partial merge applied.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="current"/> or <paramref name="partial"/> is <c>null</c>.
    /// </exception>
    /// <remarks>
    /// Switching <see cref="ConversationStateSnapshot.OwnerStoreId"/> to a different non-null storefront immediately
    /// clears both <see cref="ConversationStateSnapshot.OwnerDiscountDraftJson"/> and
    /// <see cref="ConversationStateSnapshot.OwnerPricingDraftJson"/> even if the incoming partial update also supplies
    /// draft JSON, preventing one store's draft from being saved into a sibling store.
    /// <see cref="ConversationStateSnapshot.PendingReceiptOrderDbId"/> is never altered by partial flow updates.
    /// </remarks>
    /// <example>
    /// <code>
    /// var next = ConversationStateTransition.ApplyPartial(current, new ConversationStateSnapshot { LastStep = "select-duration" });
    /// </code>
    /// </example>
    public static ConversationStateSnapshot ApplyPartial(
        ConversationStateSnapshot current,
        ConversationStateSnapshot partial)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(partial);

        var switchingStore = partial.OwnerStoreId != null &&
            !string.Equals(current.OwnerStoreId, partial.OwnerStoreId, StringComparison.Ordinal);

        return current with
        {
            OwnerStoreId = partial.OwnerStoreId ?? current.OwnerStoreId,
            OwnerDiscountDraftJson = switchingStore
                ? null
                : (partial.OwnerDiscountDraftJson ?? current.OwnerDiscountDraftJson),
            OwnerPricingDraftJson = switchingStore
                ? null
                : (partial.OwnerPricingDraftJson ?? current.OwnerPricingDraftJson),
            RenewalDiscountSelectionJson = partial.RenewalDiscountSelectionJson ?? current.RenewalDiscountSelectionJson,
            PurchaseDiscountQuoteId = partial.PurchaseDiscountQuoteId.HasValue
                ? partial.PurchaseDiscountQuoteId
                : current.PurchaseDiscountQuoteId,
            SelectedCountry = partial.SelectedCountry ?? current.SelectedCountry,
            SelectedPeriod = partial.SelectedPeriod ?? current.SelectedPeriod,
            Type = partial.Type ?? current.Type,
            Flow = partial.Flow ?? current.Flow,
            LastStep = partial.LastStep ?? current.LastStep,
            TotalGb = partial.TotalGb ?? current.TotalGb,
            ConfigLink = partial.ConfigLink ?? current.ConfigLink,
            SubLink = partial.SubLink ?? current.SubLink,
            Email = partial.Email ?? current.Email,
            ConfigPrice = partial.ConfigPrice ?? current.ConfigPrice,
            AccountCounter = partial.AccountCounter > current.AccountCounter
                ? partial.AccountCounter
                : current.AccountCounter,
            PaymentMethod = partial.PaymentMethod != current.PaymentMethod
                ? partial.PaymentMethod
                : current.PaymentMethod,
            RenewTargetUuid = partial.RenewTargetUuid ?? current.RenewTargetUuid,
            RenewalSessionId = partial.RenewalSessionId ?? current.RenewalSessionId,
            PurchaseSessionId = partial.PurchaseSessionId ?? current.PurchaseSessionId,
            RenewalServiceResolutionMode = partial.RenewalServiceResolutionMode ?? current.RenewalServiceResolutionMode,
            PendingAccountCount = partial.PendingAccountCount > 0
                ? partial.PendingAccountCount
                : current.PendingAccountCount,
            PendingUserComment = partial.PendingUserComment ?? current.PendingUserComment,
            LastFreeAcc = partial.LastFreeAcc > DateTime.MinValue
                ? partial.LastFreeAcc
                : current.LastFreeAcc,
            LastFreeNationalAcc = partial.LastFreeNationalAcc > DateTime.MinValue
                ? partial.LastFreeNationalAcc
                : current.LastFreeNationalAcc,
            LastFreeNormalAcc = partial.LastFreeNormalAcc > DateTime.MinValue
                ? partial.LastFreeNormalAcc
                : current.LastFreeNormalAcc
        };
    }

    /// <summary>
    /// Clears all transient conversation fields while preserving long-lived counters, trial cooldown timestamps, and
    /// any durable pending receipt upload binding.
    /// </summary>
    /// <param name="current">Existing bot-scoped state snapshot. Must not be <c>null</c>.</param>
    /// <returns>
    /// A cleared <see cref="ConversationStateSnapshot"/> whose transient selections, drafts, renewal locks, and session
    /// ids are reset to their canonical empty defaults.
    /// </returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="current"/> is <c>null</c>.</exception>
    /// <remarks>
    /// Used by <c>/start</c>, owned <c>/refresh</c>, explicit flow cancellations, and atomic reset transitions.
    /// Never clears <see cref="ConversationStateSnapshot.AccountCounter"/>,
    /// <see cref="ConversationStateSnapshot.LastFreeAcc"/>,
    /// <see cref="ConversationStateSnapshot.LastFreeNationalAcc"/>,
    /// <see cref="ConversationStateSnapshot.LastFreeNormalAcc"/>, or
    /// <see cref="ConversationStateSnapshot.PendingReceiptOrderDbId"/>.
    /// </remarks>
    /// <example>
    /// <code>
    /// var cleared = ConversationStateTransition.ClearTransient(current);
    /// </code>
    /// </example>
    public static ConversationStateSnapshot ClearTransient(ConversationStateSnapshot current)
    {
        ArgumentNullException.ThrowIfNull(current);

        return current with
        {
            OwnerStoreId = "",
            OwnerDiscountDraftJson = null,
            OwnerPricingDraftJson = null,
            RenewalDiscountSelectionJson = null,
            PurchaseDiscountQuoteId = null,
            SelectedCountry = "",
            SelectedPeriod = "",
            Type = "",
            LastStep = "",
            Flow = "",
            TotalGb = "",
            ConfigLink = "",
            Email = "",
            SubLink = "",
            ConfigPrice = "0",
            PaymentMethod = "credit",
            RenewTargetUuid = "",
            RenewalSessionId = "",
            PurchaseSessionId = "",
            RenewalServiceResolutionMode = "",
            PendingAccountCount = 0,
            PendingUserComment = ""
        };
    }

    /// <summary>
    /// Evaluates whether legacy account-creation conversation prerequisites are populated.
    /// </summary>
    /// <param name="state">Bot-scoped conversation snapshot to inspect.</param>
    /// <returns>
    /// <c>true</c> when step, country/service, period, type, and required traffic are present; otherwise <c>false</c>.
    /// </returns>
    /// <remarks>
    /// Readiness checks conversation completeness only and never authorizes pricing, wallet debit, or panel creation.
    /// </remarks>
    /// <example>
    /// <code>
    /// var ready = ConversationStateTransition.IsReadyToCreate(snapshot);
    /// </code>
    /// </example>
    public static bool IsReadyToCreate(ConversationStateSnapshot? state) =>
        state != null &&
        !string.IsNullOrEmpty(state.LastStep) &&
        !string.IsNullOrEmpty(state.SelectedCountry) &&
        !string.IsNullOrEmpty(state.SelectedPeriod) &&
        !string.IsNullOrEmpty(state.Type) &&
        (string.Equals(state.Type, "realityv6", StringComparison.Ordinal) || !string.IsNullOrEmpty(state.TotalGb));

    /// <summary>
    /// Evaluates whether legacy account-renewal conversation prerequisites are populated.
    /// </summary>
    /// <param name="state">Bot-scoped conversation snapshot to inspect.</param>
    /// <returns>
    /// <c>true</c> when step, period, and required traffic are present; otherwise <c>false</c>.
    /// </returns>
    /// <remarks>
    /// Readiness checks conversation completeness only and never authorizes ownership, pricing, or panel mutation.
    /// </remarks>
    /// <example>
    /// <code>
    /// var ready = ConversationStateTransition.IsReadyToUpdate(snapshot);
    /// </code>
    /// </example>
    public static bool IsReadyToUpdate(ConversationStateSnapshot? state) =>
        state != null &&
        !string.IsNullOrEmpty(state.LastStep) &&
        !string.IsNullOrEmpty(state.SelectedPeriod) &&
        (string.Equals(state.Type, "realityv6", StringComparison.Ordinal) || !string.IsNullOrEmpty(state.TotalGb));
}
