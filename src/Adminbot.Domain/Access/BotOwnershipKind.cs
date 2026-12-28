namespace Adminbot.Domain.Access;

/// <summary>
/// Identifies the ownership and routing family of a configured Telegram bot instance.
/// </summary>
/// <remarks>
/// Routing and access policies use this closed enum instead of ad-hoc string comparisons so owned bots, colleague
/// tenant storefronts, and the sales assistant bot never inherit each other's menus, commands, or administrative rights.
/// </remarks>
public enum BotOwnershipKind
{
    /// <summary>
    /// A platform-owned sales bot configured in application settings.
    /// </summary>
    Owned = 0,

    /// <summary>
    /// A colleague-owned storefront bot persisted in users.db and isolated per store.
    /// </summary>
    Tenant = 1,

    /// <summary>
    /// The dedicated moderation and reporting assistant bot used for receipt review and owner notifications.
    /// </summary>
    SalesAssistant = 2
}

/// <summary>
/// Parses persisted and runtime bot type strings into <see cref="BotOwnershipKind"/> values.
/// </summary>
public static class BotOwnershipKindParser
{
    /// <summary>Canonical persisted marker for platform-owned bots.</summary>
    public const string OwnedValue = "owned";

    /// <summary>Canonical persisted marker for colleague tenant storefronts.</summary>
    public const string TenantValue = "tenant";

    /// <summary>Canonical persisted marker for the sales assistant bot.</summary>
    public const string SalesAssistantValue = "sales_assistant";

    /// <summary>
    /// Tries to parse an explicit bot type value into its closed <see cref="BotOwnershipKind"/>.
    /// </summary>
    /// <param name="botType">
    /// Optional runtime or persisted bot type string (for example <c>owned</c>, <c>tenant</c>, or
    /// <c>sales_assistant</c>). Matching is ASCII case-insensitive after trimming.
    /// </param>
    /// <param name="kind">Receives the parsed ownership kind when recognized; otherwise <see cref="BotOwnershipKind.Owned"/>.</param>
    /// <returns>
    /// <c>true</c> when <paramref name="botType"/> matches one of the three known bot types; otherwise <c>false</c>.
    /// </returns>
    /// <remarks>
    /// Blank or unknown strings return <c>false</c> so strict callers can fail closed rather than assuming a family.
    /// </remarks>
    /// <example>
    /// <code>
    /// if (BotOwnershipKindParser.TryParse(config.Type, out var kind) &amp;&amp; kind == BotOwnershipKind.Tenant)
    /// {
    ///     // Route exclusively to the storefront pipeline.
    /// }
    /// </code>
    /// </example>
    public static bool TryParse(string? botType, out BotOwnershipKind kind)
    {
        var normalized = botType?.Trim();
        if (string.Equals(normalized, OwnedValue, StringComparison.OrdinalIgnoreCase))
        {
            kind = BotOwnershipKind.Owned;
            return true;
        }

        if (string.Equals(normalized, TenantValue, StringComparison.OrdinalIgnoreCase))
        {
            kind = BotOwnershipKind.Tenant;
            return true;
        }

        if (string.Equals(normalized, SalesAssistantValue, StringComparison.OrdinalIgnoreCase))
        {
            kind = BotOwnershipKind.SalesAssistant;
            return true;
        }

        kind = BotOwnershipKind.Owned;
        return false;
    }

    /// <summary>
    /// Resolves a runtime bot type string using the legacy compatibility rule where blank values represent an owned bot.
    /// </summary>
    /// <param name="botType">
    /// Runtime bot type from configuration or ambient bot context. Null or whitespace resolves to
    /// <see cref="BotOwnershipKind.Owned"/> to match legacy single-bot configurations.
    /// </param>
    /// <returns>
    /// The parsed <see cref="BotOwnershipKind"/> for known values, or <see cref="BotOwnershipKind.Owned"/> when
    /// <paramref name="botType"/> is null or whitespace.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="botType"/> is non-empty and does not match any supported bot type.
    /// </exception>
    /// <remarks>
    /// Unknown non-empty values are rejected rather than silently treated as owned so misconfigured bots cannot gain
    /// owned-bot navigation or super-admin access.
    /// </remarks>
    /// <example>
    /// <code>
    /// var kind = BotOwnershipKindParser.ResolveOrOwned(currentBot?.Type);
    /// </code>
    /// </example>
    public static BotOwnershipKind ResolveOrOwned(string? botType)
    {
        if (string.IsNullOrWhiteSpace(botType))
            return BotOwnershipKind.Owned;

        if (TryParse(botType, out var kind))
            return kind;

        throw new ArgumentException($"Unsupported bot ownership type '{botType}'.", nameof(botType));
    }
}
