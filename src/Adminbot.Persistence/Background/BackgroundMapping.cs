using Adminbot.Domain.Background;
using Microsoft.EntityFrameworkCore;

namespace Adminbot.Persistence.Background;

/// <summary>Compact private-chat page kept only until a campaign's cursor has finished.</summary>
/// <remarks>Pages avoid duplicating message text and rewriting a large audience on each status update.</remarks>
internal sealed class BroadcastPage
{
    /// <summary>Maximum recipients per row. This fixes the persisted layout across configuration changes.</summary>
    internal const int Width = 256;

    /// <summary>Opaque parent campaign key. The foreign key prevents orphan pages.</summary>
    public required string JobId { get; init; }

    /// <summary>Zero-based position divided by the fixed page width.</summary>
    public int Page { get; init; }

    /// <summary>Private positive Telegram chat identifiers in admission order; never expose this array to logs.</summary>
    public required long[] Addresses { get; init; }
}

/// <summary>One daily time-reminder barrier per bot, owner and client. Contains neither comments nor account credentials.</summary>
/// <remarks>A barrier is consumed even after an ambiguous send. It may be pruned only after the daily deduplication window.</remarks>
public sealed class DailyReminderReceipt
{
    /// <summary>Local Tehran day number, independent of host time zone.</summary>
    public int IranDay { get; init; }

    /// <summary>Exact internal routing id from the selected account's metadata or the configured owned default.</summary>
    public required string BotId { get; init; }

    /// <summary>Positive Telegram owner id within that bot; never a mutable username.</summary>
    public long UserId { get; init; }

    /// <summary>Numeric XUI client id in the single configured panel.</summary>
    public int ClientId { get; init; }
}

/// <summary>Additive users.db tables for background sends, not a ledger or a source of customer eligibility.</summary>
public static class BackgroundMapping
{
    /// <summary>Maps the broadcast cursor, immutable page snapshots and the daily reminder send barrier.</summary>
    /// <param name="model">Required model builder belonging to the application users database.</param>
    /// <remarks>The incoming confirmation identifies one campaign within a specific Telegram bot and chat. Revision
    /// rejects stale completion writes. Only disposable audience pages cascade; there is no financial foreign key.</remarks>
    /// <example><code>BackgroundMapping.Configure(modelBuilder);</code></example>
    public static void Configure(ModelBuilder model)
    {
        model.Entity<BroadcastJob>(job =>
        {
            job.ToTable("BroadcastJobs");
            job.HasKey(x => x.Id);
            job.Property(x => x.Revision).IsConcurrencyToken();
            job.HasIndex(x => new { x.StatusIdentity, x.AdminChatId, x.OriginMessageId }).IsUnique();
            job.HasIndex(x => new { x.CompletedAtUtc, x.NotBeforeUtc });
            job.HasIndex(x => new { x.SenderIdentity, x.CompletedAtUtc, x.CreatedAtUtc });
        });
        model.Entity<BroadcastPage>(page =>
        {
            page.ToTable("BroadcastPages");
            page.HasKey(x => new { x.JobId, x.Page });
            page.HasOne<BroadcastJob>().WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<DailyReminderReceipt>(receipt =>
        {
            receipt.ToTable("DailyReminderReceipts");
            receipt.HasKey(x => new { x.IranDay, x.BotId, x.UserId, x.ClientId });
        });
    }
}
