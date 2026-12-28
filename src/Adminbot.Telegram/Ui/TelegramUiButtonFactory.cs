using Telegram.Bot.Types.ReplyMarkups;

namespace Adminbot.Telegram.Ui;

/// <summary>
/// Semantic tone of a Telegram keyboard button, independent of any provider or brand wording.
/// </summary>
/// <remarks>
/// In classic mode <see cref="TelegramUiButtonFactory"/> always leaves the style unset so existing customer keyboards
/// remain unchanged.
/// </remarks>
public enum TelegramUiButtonTone
{
    /// <summary>No explicit tone; Telegram applies its own app-specific style.</summary>
    Default,

    /// <summary>Primary / informational action (Telegram "primary" blue).</summary>
    Primary,

    /// <summary>Affirmative action such as confirm or enable (Telegram "success" green).</summary>
    Success,

    /// <summary>Destructive action such as delete, disable, or cancel (Telegram "danger" red).</summary>
    Danger
}

/// <summary>
/// Central builder for Telegram keyboard buttons that supports ordinary fallback emoji, curated custom emoji, and
/// semantic button tones without duplicating Telegram request construction in feature code.
/// </summary>
/// <remarks>
/// Classic mode renders <c>"{fallback} {label}"</c> with no custom emoji identifier or style. Premium mode attaches a
/// curated custom emoji identifier without duplicating the fallback, and applies the semantic button style even when a
/// key has no curated custom emoji yet.
/// </remarks>
public sealed class TelegramUiButtonFactory
{
    private readonly ITelegramUiEmojiCatalog _catalog;

    /// <summary>Creates a button factory over the immutable emoji catalog.</summary>
    /// <param name="catalog">Catalog used to resolve logical emoji keys; must not be <c>null</c>.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="catalog"/> is <c>null</c>.</exception>
    public TelegramUiButtonFactory(ITelegramUiEmojiCatalog catalog) =>
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));

    /// <summary>Maps a semantic tone to the Telegram button style used in premium visual mode.</summary>
    /// <param name="tone">Semantic tone requested by the caller.</param>
    /// <returns>The matching Telegram style, or <c>null</c> for <see cref="TelegramUiButtonTone.Default"/>.</returns>
    public static KeyboardButtonStyle? ToStyle(TelegramUiButtonTone tone) => tone switch
    {
        TelegramUiButtonTone.Primary => KeyboardButtonStyle.Primary,
        TelegramUiButtonTone.Success => KeyboardButtonStyle.Success,
        TelegramUiButtonTone.Danger => KeyboardButtonStyle.Danger,
        _ => null
    };

    /// <summary>Creates an inline callback button.</summary>
    /// <param name="label">User-visible button text without any emoji prefix.</param>
    /// <param name="callbackData">Telegram callback payload of at most 64 bytes, passed through unchanged.</param>
    /// <param name="emojiKey">Optional logical emoji key from <see cref="TelegramUiEmojiKeys"/>.</param>
    /// <param name="tone">Semantic tone; only applied in premium mode.</param>
    /// <param name="premiumMode"><c>true</c> only when the resolved premium visual mode is active for the executing bot.</param>
    /// <returns>A callback button with exactly one action field set.</returns>
    /// <example>
    /// <code>
    /// var button = buttons.Callback("مدیریت", callbackData, TelegramUiEmojiKeys.Settings, TelegramUiButtonTone.Primary, false);
    /// </code>
    /// </example>
    public InlineKeyboardButton Callback(
        string? label,
        string callbackData,
        string? emojiKey = null,
        TelegramUiButtonTone tone = TelegramUiButtonTone.Default,
        bool premiumMode = false)
    {
        var decoration = Resolve(label, emojiKey, tone, premiumMode);
        return new InlineKeyboardButton
        {
            Text = decoration.Text,
            CallbackData = callbackData,
            IconCustomEmojiId = decoration.IconCustomEmojiId,
            Style = decoration.Style
        };
    }

    /// <summary>Creates an inline URL button.</summary>
    /// <param name="label">User-visible button text without any emoji prefix.</param>
    /// <param name="url">Absolute HTTP, HTTPS, or tg:// URL opened when the button is pressed.</param>
    /// <param name="emojiKey">Optional logical emoji key from <see cref="TelegramUiEmojiKeys"/>.</param>
    /// <param name="tone">Semantic tone; only applied in premium mode.</param>
    /// <param name="premiumMode">Whether the resolved premium visual mode is active for the executing bot.</param>
    /// <returns>A URL button with exactly one action field set.</returns>
    public InlineKeyboardButton Url(
        string? label,
        string url,
        string? emojiKey = null,
        TelegramUiButtonTone tone = TelegramUiButtonTone.Default,
        bool premiumMode = false)
    {
        var decoration = Resolve(label, emojiKey, tone, premiumMode);
        return new InlineKeyboardButton
        {
            Text = decoration.Text,
            Url = url,
            IconCustomEmojiId = decoration.IconCustomEmojiId,
            Style = decoration.Style
        };
    }

    /// <summary>Creates a reply-keyboard button.</summary>
    /// <param name="label">User-visible button text without any emoji prefix.</param>
    /// <param name="emojiKey">Optional logical emoji key from <see cref="TelegramUiEmojiKeys"/>.</param>
    /// <param name="tone">Semantic tone; only applied in premium mode.</param>
    /// <param name="premiumMode">Whether the resolved premium visual mode is active for the executing bot.</param>
    /// <returns>A reply button carrying the same decoration rules as inline buttons.</returns>
    public KeyboardButton Reply(
        string? label,
        string? emojiKey = null,
        TelegramUiButtonTone tone = TelegramUiButtonTone.Default,
        bool premiumMode = false)
    {
        var decoration = Resolve(label, emojiKey, tone, premiumMode);
        return new KeyboardButton
        {
            Text = decoration.Text,
            IconCustomEmojiId = decoration.IconCustomEmojiId,
            Style = decoration.Style
        };
    }

    /// <summary>Computes the label, custom emoji identifier, and style for one requested button.</summary>
    /// <param name="label">Caller-supplied label without an emoji prefix.</param>
    /// <param name="emojiKey">Optional logical emoji key.</param>
    /// <param name="tone">Requested semantic tone.</param>
    /// <param name="premiumMode">Whether premium visual mode is active.</param>
    /// <returns>The decoration tuple applied to the produced Telegram button.</returns>
    private (string Text, string? IconCustomEmojiId, KeyboardButtonStyle? Style) Resolve(
        string? label,
        string? emojiKey,
        TelegramUiButtonTone tone,
        bool premiumMode)
    {
        var safeLabel = label ?? string.Empty;

        if (!premiumMode)
            return (PrefixWithFallback(safeLabel, emojiKey), null, null);

        if (!string.IsNullOrEmpty(emojiKey) && _catalog.TryGetCustomEmojiId(emojiKey, out var customEmojiId))
            return (safeLabel, customEmojiId, ToStyle(tone));

        return (PrefixWithFallback(safeLabel, emojiKey), null, ToStyle(tone));
    }

    /// <summary>Prefixes a label with the catalog fallback emoji for one logical key.</summary>
    /// <param name="label">Label without an emoji prefix.</param>
    /// <param name="emojiKey">Optional logical emoji key.</param>
    /// <returns><c>"{fallback} {label}"</c> when a non-empty fallback exists; otherwise the unchanged label.</returns>
    private string PrefixWithFallback(string label, string? emojiKey)
    {
        var fallback = _catalog.GetFallback(emojiKey);
        if (string.IsNullOrEmpty(fallback))
            return label;

        return label.Length == 0 ? fallback : $"{fallback} {label}";
    }
}
