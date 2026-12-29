using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

/// <summary>Provider-compatible ordering for bounded batches of due notifications.</summary>
internal static class WorkflowOrdering
{
    /// <summary>Preserves SQLite's null-first priority for pending rows without a scheduled retry.</summary>
    /// <typeparam name="T">Workflow entity belonging to the supplied context.</typeparam>
    /// <param name="rows">Already filtered due candidates; ordering does not authorize a send.</param>
    /// <param name="db">Active workflow context used only for provider selection.</param>
    /// <param name="due">Nullable UTC timestamp selector; null denotes an immediately eligible row.</param>
    /// <returns>Deferred server query, ordered by missing date first and then ascending retry time.</returns>
    /// <remarks>Append the unique id before taking a bounded batch. Preserve the original SQLite index plan.</remarks>
    /// <example><code>var page = due.OrderByDue(db, n => n.NextAttemptAtUtc).ThenBy(n => n.Id).Take(10);</code></example>
    internal static IOrderedQueryable<T> OrderByDue<T>(this IQueryable<T> rows, UserDbContext db,
        Expression<Func<T, DateTime?>> due)
    {
        if (!db.Database.IsNpgsql()) return rows.OrderBy(due);
        var scheduled = Expression.Lambda<Func<T, bool>>(
            Expression.Property(due.Body, nameof(Nullable<DateTime>.HasValue)), due.Parameters);
        return rows.OrderBy(scheduled).ThenBy(due);
    }
}
