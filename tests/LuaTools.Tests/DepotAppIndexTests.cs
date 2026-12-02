using System.IO;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// The depot→app index (lancache-pics → compact local map) and the jsDelivr candidate that gives
/// every raw.githubusercontent.com fetch an independent CDN path. Both are the "no backend needed"
/// machinery behind pack depot-manifest urls and CLI 'manifests fetch'.
/// </summary>
public class DepotAppIndexTests
{
    // ── jsDelivr candidates ───────────────────────────────────────────

    [Fact]
    public void Candidates_RawGithubUrl_GetsAJsdelivrFallback()
    {
        var candidates = GithubProxy.Candidates(
            "https://raw.githubusercontent.com/manilua-hub/ManifestHub3/105600/105600.lua").ToList();

        Assert.Contains("https://cdn.jsdelivr.net/gh/manilua-hub/ManifestHub3@105600/105600.lua",
            candidates);
        Assert.Equal("https://raw.githubusercontent.com/manilua-hub/ManifestHub3/105600/105600.lua",
            candidates[0]); // direct still first
    }

    [Fact]
    public void Candidates_NonRawGithubUrls_StayJsdelivrFree()
    {
        // Releases / archives aren't repo files — jsDelivr would only ever 404 them, so it must
        // not be offered as a candidate.
        Assert.DoesNotContain(GithubProxy.Candidates(
            "https://github.com/SteamRE/DepotDownloader/releases/latest/download/x.zip"),
            c => c.Contains("jsdelivr", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(GithubProxy.Candidates(
            "https://api.github.com/repos/SteamRE/DepotDownloader/releases/latest"),
            c => c.Contains("jsdelivr", StringComparison.OrdinalIgnoreCase));
    }

    // ── Index building ────────────────────────────────────────────────

    [Fact]
    public void BuildIndex_Extracts_DepotToOwner()
    {
        const string upstream = """
            {
              "metadata": { "lastUpdated": "2026-11-30T00:00:00Z", "totalMappings": 2 },
              "depotMappings": {
                "105601": { "ownerId": 105600, "appIds": [105600],
                            "relationships": [{"manifestAppId": 105600, "dlcAppId": null}] },
                "228983": { "ownerId": 228980, "appIds": [228980, 105600] },
                "bad":    { "ownerId": 1 },
                "42":     { "ownerId": 0 }
              }
            }
            """;

        var index = DepotAppIndex.BuildIndex(upstream);

        Assert.Equal(105600, index[105601]);
        Assert.Equal(228980, index[228983]);
        Assert.False(index.ContainsKey(42));   // ownerId 0 is not a real app
        Assert.False(index.ContainsKey(-1));   // non-numeric depot key skipped
        Assert.Equal(2, index.Count);
    }

    [Fact]
    public void BuildIndex_EmptyOrMalformed_YieldsEmpty()
    {
        Assert.Empty(DepotAppIndex.BuildIndex("{}"));
        Assert.Empty(DepotAppIndex.BuildIndex("{\"depotMappings\":null}"));
    }

    // ── persistence roundtrip ─────────────────────────────────────────

    [Fact]
    public void ResolveAppId_Reads_ThePersistedMap()
    {
        // The on-disk contract: {"f":fetchedAt,"m":{"<depot>":<app>}} — written by Save(), read by
        // EnsureLoaded(). A hand-written file proves a restart still resolves without refetch.
        string path = Path.Combine(Path.GetTempPath(), $"lt-dai-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, """{"f":"2026-11-30T00:00:00.0000000+00:00","m":{"105601":105600}}""");
        try
        {
            var index = new DepotAppIndex(new GithubProxy(), path);
            Assert.Equal(105600, index.ResolveAppId(105601));
            Assert.Null(index.ResolveAppId(999));
        }
        finally { try { File.Delete(path); } catch { } }
    }
}
