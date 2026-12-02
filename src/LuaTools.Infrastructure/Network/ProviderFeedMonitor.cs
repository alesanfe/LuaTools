using LuaTools.Domain;

namespace LuaTools.Infrastructure.Network;

/// <summary>
/// Watches the upstream repos the app downloads tools or datasets from, via their public Atom
/// feeds — GitHub's <c>releases.atom</c> costs a conditional GET on repeat polls, so this is
/// near-free to refresh. The answer to "is there a new build of X?" shows up in Settings under
/// the provider-health dashboard, next to the sources that consume those builds.
/// </summary>
public sealed class ProviderFeedMonitor(SyndicationFeedService feeds)
{
    /// <summary>One watched repo's freshest release entry.</summary>
    public sealed record SourceUpdate(string Name, string Title, string? Link, DateTimeOffset? Published)
    {
        /// <summary>"DepotDownloaderMod · v3.4.1 · 2026-01-02" for a single dashboard row.</summary>
        public string Display =>
            Published is { } p ? $"{Name} · {Title} · {p:yyyy-MM-dd}" : $"{Name} · {Title}";
    }

    // The tools/datasets the app itself downloads — an upstream release is actionable info here,
    // not trivia. Kept aligned with the AppConfig repo constants rather than read from them, so
    // a feed can be added for something that isn't a download (or dropped for a noisy repo).
    private static readonly (string Name, string FeedUrl)[] Watched =
    [
        ("DepotDownloaderMod", "https://github.com/mendy-tools/DepotDownloaderMod/releases.atom"),
        ("lancache-pics", "https://github.com/regix1/lancache-pics/releases.atom"),
        ("Steamless", "https://github.com/atom0s/Steamless/releases.atom"),
        ("SteamAutoCrack", "https://github.com/SteamAutoCracks/Steam-auto-crack/releases.atom"),
        ("CloudRedirect", "https://github.com/Vigno04/CloudRedirect/releases.atom"),
    ];

    /// <summary>Latest release entry per watched repo — parallel conditional GETs, a repo with no
    /// releases (or a dead feed) just contributes nothing.</summary>
    public async Task<IReadOnlyList<SourceUpdate>> RefreshAsync(CancellationToken ct = default)
    {
        var tasks = Watched.Select(async w =>
        {
            var entries = await feeds.GetAsync(w.FeedUrl, ct: ct).ConfigureAwait(false);
            var first = entries?.FirstOrDefault();
            return first is null ? null : new SourceUpdate(w.Name, first.Title, first.Link, first.Published);
        });
        return (await Task.WhenAll(tasks).ConfigureAwait(false))
            .OfType<SourceUpdate>().ToList();
    }
}
