using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Adminbot.Domain.Accounts;
using Adminbot.Domain.Identity;

namespace Adminbot.Application.Accounts;

/// <summary>Binds a management command to one incarnation of an owned panel account without exposing credentials.</summary>
/// <remarks>
/// Construct from a trusted panel snapshot, never from renewal state. Reconstruct from a fresh snapshot on execution.
/// There is no server-side token cache: a process restart preserves valid cards, while panel key rotation invalidates them.
/// A proof is not a one-use financial or mutation receipt.
/// </remarks>
public sealed class AccountActionProof
{
    /// <summary>Per-target MAC key; never persisted or included in diagnostics.</summary>
    private readonly byte[]? _key;

    /// <summary>Derives an action key only if ownership and a stable identity can both be established.</summary>
    /// <param name="access">Runtime bot, kind and authenticated Telegram sender for the current request.</param>
    /// <param name="owner">Fresh panel owner evidence; never the user who last paid for a renewal.</param>
    /// <param name="panelKey">Required stable panel fingerprint including the configured root path.</param>
    /// <param name="secret">Required server-side panel credential, never logged or returned.</param>
    /// <param name="clientId">Positive panel-local numeric client id, which may be recycled.</param>
    /// <param name="email">Exact panel account name; not supplied by the command.</param>
    /// <param name="uuid">Private panel UUID when present.</param>
    /// <param name="createdAt">Panel creation timestamp in milliseconds, zero when absent. Updates are not creations.</param>
    /// <param name="credential">Optional legacy protocol credential if a client has no UUID. Never log.</param>
    /// <param name="subscription">Optional private subscription id for legacy clients without a UUID.</param>
    /// <remarks>Identity fields are length-prefixed. A numeric id and email alone cannot distinguish a replacement account.</remarks>
    /// <example><code>var proof = new AccountActionProof(scope, owner, panel, secret, id, email, uuid, createdAt, password, subId);</code></example>
    public AccountActionProof(AccountAccess access, AccountOwnership owner, string? panelKey, string? secret,
        int clientId, string? email, string? uuid, long createdAt, string? credential, string? subscription)
    {
        if (!access.CanManage(owner) || clientId <= 0 || string.IsNullOrWhiteSpace(email) ||
            string.IsNullOrWhiteSpace(panelKey) || string.IsNullOrWhiteSpace(secret))
            return;

        var legacy = string.IsNullOrWhiteSpace(uuid);
        if (legacy && createdAt <= 0 && string.IsNullOrWhiteSpace(credential) &&
            (string.IsNullOrWhiteSpace(subscription) || subscription == email))
            return;

        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes, Encoding.UTF8);
        writer.Write("account-management:v1");
        writer.Write(panelKey);
        writer.Write((int)access.Kind);
        writer.Write(access.Conversation.BotId);
        writer.Write(access.Conversation.TelegramUserId);
        writer.Write(clientId);
        writer.Write(email);
        writer.Write(uuid ?? "");
        writer.Write(createdAt);
        if (legacy)
        {
            writer.Write(credential ?? "");
            writer.Write(subscription ?? "");
        }
        _key = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), bytes.ToArray());
    }

    /// <summary>Authenticates the complete action including its source, operation, target and page.</summary>
    /// <param name="command">Required non-secret command from the trusted menu builder, at most 41 UTF-8 bytes.</param>
    /// <returns>Command with a 128-bit URL-safe tag, or null if binding is unsafe or exceeds 64 bytes.</returns>
    /// <remarks>The caller must not substitute an unsigned command when binding fails.</remarks>
    /// <example><code>var button = proof.Bind("x3:acfg:42");</code></example>
    public string? Bind(string command)
    {
        if (_key == null || string.IsNullOrWhiteSpace(command) || Encoding.UTF8.GetByteCount(command) > 41)
            return null;

        var tag = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(command));
        return command + ":" + Base64Url.EncodeToString(tag.AsSpan(0, 16));
    }

    /// <summary>Checks an untrusted action against this live actor and account before any disclosure or write.</summary>
    /// <param name="value">Raw button or saved pending command, possibly missing, stale or tampered with.</param>
    /// <returns>True only for a byte-exact signed command. The dispatcher must also require the intended action family.</returns>
    /// <remarks>Legacy unsigned buttons must be refreshed. Never log rejected input.</remarks>
    /// <example><code>if (!liveProof.Accepts(callback)) return RefreshList();</code></example>
    public bool Accepts(string? value)
    {
        if (value is not { Length: > 23 and <= 64 } || value[^23] != ':')
            return false;

        var expected = Bind(value[..^23]);
        return expected != null && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(value));
    }
}
