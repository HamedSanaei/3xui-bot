namespace Adminbot.Domain.Releases;

/// <summary>One reviewed, plain-text product change. Operator notes never enter a storefront view.</summary>
/// <param name="Audience">Required release audience: all, owned, tenant or internal; never a tenant identifier.</param>
/// <param name="Category">Required editorial classification, not a command or a delivery policy.</param>
/// <param name="Text">Required short reviewed Persian outcome, without customer, server or build details.</param>
public sealed record ReleaseNote(string Audience, string Category, string Text);

/// <summary>Stable product release shared by every build of this version; not the software download catalog.</summary>
/// <param name="Version">Required stable major.minor.patch from the embedded release filename.</param>
/// <param name="Notes">Required reviewed entries in editorial order; internal entries are not advertised.</param>
public sealed record ProductRelease(Version Version, IReadOnlyList<ReleaseNote> Notes)
{
    /// <summary>Fixed-width numeric components keep SQLite binary order identical to semantic version order.</summary>
    public string SortKey => FormattableString.Invariant($"{Version.Major:D10}.{Version.Minor:D10}.{Version.Build:D10}");

    /// <summary>Selects only outcomes intended for this storefront family.</summary>
    /// <param name="tenant">True for a tenant shop, false for an owned bot; never inferred from the sender.</param>
    /// <returns>Public text in review order. Empty means no announcement for this audience.</returns>
    /// <remarks>Unknown or operator-only scopes fail closed. No per-user data is read.</remarks>
    /// <example><code>var visible = release.ForStorefront(tenant: true);</code></example>
    public string[] ForStorefront(bool tenant) =>
        Notes.Where(note => note.Audience == "all" || note.Audience == (tenant ? "tenant" : "owned"))
            .Select(note => note.Text).ToArray();
}
