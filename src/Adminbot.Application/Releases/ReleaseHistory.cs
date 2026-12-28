using Adminbot.Domain.Releases;

namespace Adminbot.Application.Releases;

/// <summary>Structured release page filtered for one storefront audience, independent of transport formatting.</summary>
/// <param name="Version">Stable major.minor.patch product version for this page.</param>
/// <param name="IsCurrent">True when this page represents the running artifact's latest release.</param>
/// <param name="Lines">Reviewed public outcome lines in editorial order; may be empty only for the current manual header.</param>
/// <remarks>
/// Telegram presenters render headings, bullet lists, and combined welcome text from this immutable model so audience
/// filtering remains in Application while presentation markup lives in the Telegram layer.
/// </remarks>
public sealed record ReleaseHistoryPage(Version Version, bool IsCurrent, IReadOnlyList<string> Lines);

/// <summary>Read-only product history for one artifact. Only this artifact's latest release can prompt a user.</summary>
public sealed class ReleaseHistory
{
    private readonly ProductRelease[] _releases;

    /// <summary>Constructs a descending history and prevents a draft or missing release from being advertised.</summary>
    /// <param name="current">Required stable product version embedded in the host, not a build sequence.</param>
    /// <param name="releases">Required embedded catalog; includes the running version exactly once.</param>
    /// <remarks>A newer artifact must not lend its notes to an older host on rollback.</remarks>
    /// <exception cref="InvalidDataException">The catalog does not uniquely end at the running version.</exception>
    /// <example><code>var history = new ReleaseHistory(productVersion, entries);</code></example>
    public ReleaseHistory(Version current, IEnumerable<ProductRelease> releases)
    {
        _releases = releases.OrderByDescending(x => x.Version).ToArray();
        if (_releases.FirstOrDefault()?.Version != current ||
            _releases.DistinctBy(x => x.Version).Count() != _releases.Length)
            throw new InvalidDataException("Product version and release history disagree.");
    }

    /// <summary>Current release for durable deduplication, including when this audience has no new changes.</summary>
    public ProductRelease Current => _releases[0];

    /// <summary>Selects structured release pages for one storefront audience without binding to a transport format.</summary>
    /// <param name="tenant">True for a tenant storefront bot; false for an owned bot.</param>
    /// <param name="automatic">True to inspect only the running release for automatic notice; false for complete visible history.</param>
    /// <returns>Zero or more structured pages, newest first; automatic delivery yields zero or one page.</returns>
    /// <remarks>Internal and opposite-storefront entries are excluded. Manual requests always include the running version.</remarks>
    /// <example><code>var pages = history.SelectPages(tenant: true, automatic: false);</code></example>
    public IEnumerable<ReleaseHistoryPage> SelectPages(bool tenant, bool automatic)
    {
        foreach (var release in automatic ? _releases.Take(1) : _releases)
        {
            var lines = release.ForStorefront(tenant);
            if (lines.Length == 0 && (automatic || release != Current))
                continue;
            yield return new ReleaseHistoryPage(release.Version, release == Current, lines);
        }
    }

    /// <summary>Builds plain-text pages with just the public outcomes, not artifact or deployment diagnostics.</summary>
    /// <param name="tenant">True for the current tenant bot, false for an owned bot.</param>
    /// <param name="automatic">True to offer the current release only; false to request all relevant history.</param>
    /// <returns>One message per relevant version, newest first; automatic delivery returns zero or one.</returns>
    /// <remarks>The release gate bounds each page. A manual request always identifies the running version.</remarks>
    /// <example><code>var pages = history.Pages(tenant: false, automatic: false);</code></example>
    public IEnumerable<string> Pages(bool tenant, bool automatic)
    {
        foreach (var page in SelectPages(tenant, automatic))
        {
            var heading = page.IsCurrent ? "🆕 نسخهٔ فعلی ربات" : "📌 نسخهٔ";
            yield return $"{heading} {page.Version}" + string.Concat(page.Lines.Select(line => $"\n• {line}"));
        }
    }
}
