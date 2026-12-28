using System.Text.RegularExpressions;

namespace Adminbot.Application.Routing;

/// <summary>
/// Closed vocabulary of reserved receiver-side emergency inbox recovery commands.
/// </summary>
public enum TelegramEmergencyInboxCommandKind
{
    /// <summary>Message is not an emergency inbox control command.</summary>
    None = 0,

    /// <summary><c>/inbox_uncertain</c>: read-only listing or inspection of reviewable inbox rows.</summary>
    InboxUncertain = 1,

    /// <summary><c>/inbox_resolve</c>: explicitly marks an eligible reviewed receipt resolved without replay.</summary>
    InboxResolve = 2,

    /// <summary><c>/inbox_reconcile</c>: read-only XUI GET reconciliation for linked uncertain creation rows.</summary>
    InboxReconcile = 3,

    /// <summary><c>/inbox_reject_creation</c>: records reviewed absence after exact authenticated panel GET proof.</summary>
    InboxRejectCreation = 4,

    /// <summary><c>/inbox_retry_tenant_order</c>: explicitly authorized retry for one paid unfulfilled tenant purchase.</summary>
    InboxRetryTenantOrder = 5
}

/// <summary>
/// Represents a parsed emergency inbox control command and its raw whitespace-split tokens.
/// </summary>
/// <param name="Kind">Recognized emergency inbox command kind.</param>
/// <param name="Tokens">Non-empty command tokens after splitting on ASCII space.</param>
public readonly record struct TelegramEmergencyInboxCommand(
    TelegramEmergencyInboxCommandKind Kind,
    string[] Tokens);

/// <summary>
/// Recognizes receiver-side emergency inbox recovery commands and validates restricted <c>review-N</c> references.
/// </summary>
/// <remarks>
/// Recognition does not grant authority: callers must still enforce
/// <see cref="Adminbot.Domain.Access.TelegramAccessPolicy.CanAccessEmergencyInboxControl"/> and the non-blocking
/// concurrency gate before reading or mutating any recovery record.
/// </remarks>
public static class TelegramEmergencyCommandParser
{
    /// <summary>Compiled pattern allowing strictly <c>review-</c> followed by 1 to 12 ASCII digits.</summary>
    private static readonly Regex ReviewReferencePattern = new(@"\Areview-[0-9]{1,12}\z", RegexOptions.CultureInvariant);

    /// <summary>
    /// Attempts to recognize a reserved emergency inbox command from raw Telegram message text.
    /// </summary>
    /// <param name="text">Nullable raw Telegram message text.</param>
    /// <param name="command">Receives the recognized command kind and split tokens on success; default otherwise.</param>
    /// <returns>
    /// <c>true</c> when the leading command token matches one of the five reserved inbox recovery commands (with or
    /// without an <c>@mention</c> suffix); otherwise <c>false</c>.
    /// </returns>
    /// <remarks>
    /// Preserves exact compatibility with receiver-side matching so unauthorized attempts to invoke these commands are
    /// swallowed by the emergency path rather than entering the customer durable inbox.
    /// </remarks>
    /// <example>
    /// <code>
    /// if (TelegramEmergencyCommandParser.TryParseInboxCommand(message.Text, out var cmd)) { ... }
    /// </code>
    /// </example>
    public static bool TryParseInboxCommand(string? text, out TelegramEmergencyInboxCommand command)
    {
        command = default;
        if (string.IsNullOrEmpty(text))
            return false;

        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return false;

        var baseCommand = parts[0].Split('@')[0];
        var kind = baseCommand switch
        {
            "/inbox_uncertain" => TelegramEmergencyInboxCommandKind.InboxUncertain,
            "/inbox_resolve" => TelegramEmergencyInboxCommandKind.InboxResolve,
            "/inbox_reconcile" => TelegramEmergencyInboxCommandKind.InboxReconcile,
            "/inbox_reject_creation" => TelegramEmergencyInboxCommandKind.InboxRejectCreation,
            "/inbox_retry_tenant_order" => TelegramEmergencyInboxCommandKind.InboxRetryTenantOrder,
            _ => TelegramEmergencyInboxCommandKind.None
        };

        if (kind == TelegramEmergencyInboxCommandKind.None)
            return false;

        command = new TelegramEmergencyInboxCommand(kind, parts);
        return true;
    }

    /// <summary>
    /// Validates whether an operator-supplied review ticket matches the closed <c>review-N</c> audit format.
    /// </summary>
    /// <param name="reference">Untrusted command token expected to contain <c>review-</c> and 1 to 12 ASCII digits.</param>
    /// <returns><c>true</c> for a valid ticket; otherwise <c>false</c>.</returns>
    /// <remarks>
    /// Rejects arbitrary text, spaces, newlines, or oversized strings so operator audit fields remain safe and bounded.
    /// </remarks>
    /// <example>
    /// <code>
    /// var valid = TelegramEmergencyCommandParser.IsValidReviewReference("review-42"); // true
    /// </code>
    /// </example>
    public static bool IsValidReviewReference(string? reference) =>
        reference != null && ReviewReferencePattern.IsMatch(reference);
}
