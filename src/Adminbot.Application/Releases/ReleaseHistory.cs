using Adminbot.Domain.Releases;

namespace Adminbot.Application.Releases;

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

    /// <summary>Builds plain-text pages with just the public outcomes, not artifact or deployment diagnostics.</summary>
    /// <param name="tenant">True for the current tenant bot, false for an owned bot.</param>
    /// <param name="automatic">True to offer the current release only; false to request all relevant history.</param>
    /// <returns>One message per relevant version, newest first; automatic delivery returns zero or one.</returns>
    /// <remarks>The release gate bounds each page. A manual request always identifies the running version.</remarks>
    /// <example><code>var pages = history.Pages(tenant: false, automatic: false);</code></example>
    public IEnumerable<string> Pages(bool tenant, bool automatic)
    {
        foreach (var release in automatic ? _releases.Take(1) : _releases)
        {
            var lines = release.ForStorefront(tenant);
            if (lines.Length == 0 && (automatic || release != Current))
                continue;
            var heading = release == Current ? "🆕 نسخهٔ فعلی ربات" : "📌 نسخهٔ";
            yield return $"{heading} {release.Version}" + string.Concat(lines.Select(line => $"\n• {line}"));
        }
    }
}
