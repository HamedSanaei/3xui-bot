using Adminbot.Telegram.Routing;
using Telegram.Bot.Types;

/// <summary>Separates one bot's user conversation from every other bot and user.</summary>
/// <param name="BotId">Required internal runtime bot id.</param>
/// <param name="TelegramUserId">Telegram actor id; zero denotes the separate bot fallback lane.</param>
public readonly record struct TelegramUpdateExecutionKey(string BotId, long TelegramUserId);

/// <summary>Owns the input of one scheduled handler; contains no stored client or token.</summary>
/// <param name="Sequence">Internal durable acceptance sequence.</param>
/// <param name="Key">Bot/user serialization identity.</param>
/// <param name="Update">Private Telegram update; never log this object.</param>
/// <param name="AcceptedAtUtc">UTC time when the update was durably accepted.</param>
/// <param name="StartedAtUtc">Persisted UTC claim time, used as the actual wait endpoint rather than a post-read clock sample.</param>
public sealed record TelegramUpdateWorkItem(long Sequence, TelegramUpdateExecutionKey Key, Update Update, DateTime AcceptedAtUtc, DateTime StartedAtUtc);

/// <summary>Determines stable actor identity for the Telegram.Bot version used by the application.</summary>
public static class TelegramUpdateIdentity
{
    /// <summary>Resolves the sender rather than the callback message's bot author or a group chat id.</summary>
    /// <param name="update">Required incoming Telegram update.</param>
    /// <returns>Actor Telegram user id, or zero when no reliable user is present.</returns>
    /// <remarks>Delegates to <see cref="TelegramUpdateActorResolver.ResolveInboxLaneUserId"/>. Anonymous channel posts and poll totals intentionally use the fallback lane.</remarks>
    public static long ResolveUserId(Update update) =>
        TelegramUpdateActorResolver.ResolveInboxLaneUserId(update);
}
