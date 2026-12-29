using System.Globalization;
using System.Text.Json;
using Adminbot.Persistence.Background;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Adminbot.Persistence.PostgreSql;

/// <summary>Lossless conversions for values whose SQLite semantics differ from native PostgreSQL defaults.</summary>
/// <remarks>EF passes nulls through without invoking these converters. Apply the same conversion to parameters and writes.</remarks>
internal static class StorageConversions
{
    /// <summary>Preserves seven fractional digits for UTC leases, code revisions and receipt comparisons.</summary>
    internal static readonly ValueConverter<DateTime, long> UtcTicks =
        new(value => ToUtcTicks(value), ticks => new DateTime(ticks, DateTimeKind.Utc));

    /// <summary>Legacy trial and Zibal wall-clock fields have no proven offset. Keep ticks, never shift the clock.</summary>
    internal static readonly ValueConverter<DateTime, long> WallTicks =
        new(value => value.Ticks, ticks => new DateTime(ticks, DateTimeKind.Unspecified));

    /// <summary>The trial day is a Tehran calendar label, not an instant at UTC midnight.</summary>
    internal static readonly ValueConverter<DateTime, DateOnly> IranDay =
        new(value => ToDay(value), day => day.ToDateTime(TimeOnly.MinValue));

    /// <summary>Cookie deadlines retain their actual offset and fractional ticks instead of normalizing to UTC.</summary>
    internal static readonly ValueConverter<DateTimeOffset, string> OffsetText =
        new(value => value.ToString("O", CultureInfo.InvariantCulture),
            text => DateTimeOffset.ParseExact(text, "O", CultureInfo.InvariantCulture, DateTimeStyles.None));

    /// <summary>Preserves recipient order and page boundaries in the existing compact JSON array format.</summary>
    internal static readonly ValueConverter<long[], string> Addresses =
        new(ids => JsonSerializer.Serialize(VerifyPage(ids), (JsonSerializerOptions?)null),
            json => VerifyPage(JsonSerializer.Deserialize<long[]>(json, (JsonSerializerOptions?)null)));

    /// <summary>Compares and snapshots ordered recipients by value, including edits in place.</summary>
    internal static readonly ValueComparer<long[]> AddressComparer =
        new((left, right) => left == right || (left != null && right != null && left.SequenceEqual(right)),
            ids => ids.Aggregate(0, (hash, id) => HashCode.Combine(hash, id)), ids => ids.ToArray());

    /// <summary>Rejects wall clocks at an instant boundary instead of guessing a server time zone.</summary>
    /// <param name="value">Required UTC instant or the existing zero-tick minimum sentinel.</param>
    /// <returns>Exact .NET ticks since 0001-01-01, not Unix milliseconds.</returns>
    /// <exception cref="ArgumentException">A nonzero value lacks explicit UTC semantics.</exception>
    /// <example><code>var ticks = ToUtcTicks(DateTime.UtcNow);</code></example>
    private static long ToUtcTicks(DateTime value) =>
        value.Kind == DateTimeKind.Utc || value.Ticks == 0
            ? value.Ticks
            : throw new ArgumentException("An explicit UTC instant is required.", nameof(value));

    /// <summary>Guards against truncating a timestamp to a different trial eligibility day.</summary>
    /// <param name="value">Required Tehran calendar date at midnight, without conversion to machine-local time.</param>
    /// <returns>The recorded calendar date, not a shifted instant.</returns>
    /// <exception cref="ArgumentException">The supplied day contains a time component.</exception>
    /// <example><code>var date = ToDay(new DateTime(2026, 3, 21));</code></example>
    private static DateOnly ToDay(DateTime value) =>
        value.TimeOfDay == TimeSpan.Zero
            ? DateOnly.FromDateTime(value)
            : throw new ArgumentException("A trial calendar day must be midnight.", nameof(value));

    /// <summary>Checks a single broadcast page without sorting, deduplicating or logging recipients.</summary>
    /// <param name="ids">Ordered positive private chat IDs for one campaign, at most one full page.</param>
    /// <returns>The validated input array; never expose its contents in logs.</returns>
    /// <exception cref="InvalidDataException">The page is null, empty, oversized or has an invalid recipient.</exception>
    /// <example><code>var page = VerifyPage([123L]);</code></example>
    private static long[] VerifyPage(long[]? ids) =>
        ids is { Length: > 0 and <= BroadcastPage.Width } && ids.All(id => id > 0)
            ? ids
            : throw new InvalidDataException("Invalid broadcast page.");
}
