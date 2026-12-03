using LuaTools.Domain;
using LuaTools.Infrastructure.Sources;
using LuaTools.Application.Abstractions;
using Xunit;

namespace LuaTools.Tests;

// ARCH-002: manifest source selection — ordering, synthesized Hubcap row, keyless lock,
// FastFetch picks incl. Hubcap-direct and quota-exhausted fallback.
public class ManifestSourceSelectorTests
{
    private sealed class FakeHubcap : IHubcapApi
    {
        public HubcapStats? Stats { get; set; }
        public bool? HasManifest { get; set; }
        public Task<HubcapStats?> GetStatsAsync(string key, CancellationToken ct = default)
            => Task.FromResult(Stats);
        public Task<HubcapManifestStatus?> CheckStatusAsync(string key, string appid, CancellationToken ct = default)
            => Task.FromResult<HubcapManifestStatus?>(HasManifest is null ? null
                : new HubcapManifestStatus { ManifestFileExists = HasManifest.Value });
    }

    private sealed class FakeSources : ISourceStatusApi
    {
        public Dictionary<string, string> Statuses { get; set; } = new();
        public Task<IReadOnlyDictionary<string, string>> CheckSourcesAsync(string appid, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>(Statuses));
    }

    private sealed class FakeSecrets(string? key) : IProviderSecrets
    {
        public Dictionary<string, string?> Keys { get; } = new();
        public string? HubcapApiKey { get; set; } = key;
        public string? KeyFor(string keyId) =>
            keyId is "hubcap" ? HubcapApiKey
                : Keys.TryGetValue(keyId, out var v) ? v : null;
    }

    private static ManifestSourceSelector Selector(FakeHubcap h, FakeSources s, string? key)
        => new(h, s, new FakeSecrets(key));

    private static HubcapStats Quota(bool can) => new() { CanMakeRequests = can, DailyUsage = 12, DailyLimit = 25 };

    [Fact]
    public async Task Resolve_PremiumFirst_HubcapRowSynthesized()
    {
        var h = new FakeHubcap { HasManifest = true };
        var s = new FakeSources { Statuses = { ["Ryuu"] = "available", ["Sushi"] = "unavailable" } };
        var res = await Selector(h, s, "key").ResolveAsync(730);

        Assert.Equal("Sadie (Morrenus)", res.Rows[0].Name);   // premium sorts first
        Assert.True(res.Rows[0].NeedsKey);
        Assert.False(res.Rows[0].Locked);                     // key set → not locked
        Assert.Equal("available", res.Rows[0].Status);
        Assert.True(res.HubcapAvailable);
        Assert.Equal("Sadie (Hubcap)", res.Rows[0].DisplayName);
    }

    [Fact]
    public async Task Resolve_NoKey_LocksPremiumRowWithUnknownStatus()
    {
        var h = new FakeHubcap(); // never called (no key → no status check)
        var s = new FakeSources { Statuses = { ["Ryuu"] = "available" } };
        var res = await Selector(h, s, null).ResolveAsync(730);

        var hubcap = res.Rows[0];
        Assert.True(hubcap.Locked);
        Assert.False(hubcap.CanDownload);
        Assert.Equal("unknown", hubcap.Status);               // no misleading badge
        Assert.False(res.HubcapAvailable);
    }

    [Fact]
    public async Task Resolve_KeySetButNotOnHubcap_MarkedUnavailable()
    {
        var h = new FakeHubcap { HasManifest = false };
        var s = new FakeSources { Statuses = { ["Ryuu"] = "available" } };
        var res = await Selector(h, s, "key").ResolveAsync(730);

        Assert.Equal("unavailable", res.Rows[0].Status);
        Assert.False(res.HubcapAvailable);
    }

    [Fact]
    public async Task FastPick_HubcapAvailableInQuota_DirectWin()
    {
        var h = new FakeHubcap { HasManifest = true, Stats = Quota(can: true) };
        var s = new FakeSources { Statuses = { ["Ryuu"] = "available" } };
        var sel = Selector(h, s, "key");
        var pick = await sel.FastPickAsync(await sel.ResolveAsync(730));

        Assert.NotNull(pick);
        Assert.True(pick.HubcapDirect);
        Assert.Equal("Sadie (Morrenus)", pick.Pick.Name);
        Assert.Equal(12, pick.Quota?.DailyUsage);             // badge numbers ride along
    }

    [Fact]
    public async Task FastPick_QuotaExhausted_FallsBackToStandard()
    {
        var h = new FakeHubcap { HasManifest = true, Stats = Quota(can: false) };
        var s = new FakeSources { Statuses = { ["Ryuu"] = "available" } };
        var sel = Selector(h, s, "key");
        var pick = await sel.FastPickAsync(await sel.ResolveAsync(730));

        Assert.NotNull(pick);
        Assert.False(pick.HubcapDirect);
        Assert.Equal("Ryuu", pick.Pick.Name);
    }

    [Fact]
    public async Task FastPick_NoSourceAvailable_ReturnsNull()
    {
        var h = new FakeHubcap { HasManifest = false };
        var s = new FakeSources { Statuses = { ["Ryuu"] = "unavailable" } };
        var sel = Selector(h, s, "key");
        Assert.Null(await sel.FastPickAsync(await sel.ResolveAsync(730)));
    }

    [Fact]
    public async Task FastPick_NoKey_PicksFirstAvailableNonPremium()
    {
        var h = new FakeHubcap();
        var s = new FakeSources { Statuses = { ["Ryuu"] = "unavailable", ["Sushi"] = "available" } };
        var sel = Selector(h, s, null);
        var pick = await sel.FastPickAsync(await sel.ResolveAsync(730));

        Assert.NotNull(pick);
        Assert.Equal("Sushi", pick.Pick.Name);                // premium row locked → skipped
    }

    // ── Source packs ────────────────────────────────────────────────
    // A pack the user dropped in the folder is an explicit opt-in: it ranks right after the keyed
    // rows, ahead of the built-in keyless ones — so FastFetch picks a quota-free mirror over a
    // 25-per-day lua.tools row when both have the game.

    private sealed class FakePacks(params PackSource[] sources) : IPackCatalog
    {
        public IReadOnlyList<LoadedPack> Packs { get; } = [];
        public IReadOnlyList<PackSource> Sources { get; } = sources;
        public void Reload(IReadOnlyCollection<string> reservedNames) { }
    }

    private sealed class FakeProber(PackProbeResult result) : IPackProber
    {
        public Task<PackProbeResult> HasGameAsync(PackSource source, long appId, CancellationToken ct = default)
            => Task.FromResult(result);
    }

    private sealed class FakeRyuu(bool? result) : IRyuuStatusApi
    {
        public Task<bool?> CheckStatusAsync(string apiKey, string appid, CancellationToken ct = default)
            => Task.FromResult(result);
    }

    private static PackSource Pack(string name) =>
        new(name, name, SourceKind.LuaFile, "https://example.com/{appid}.lua", [], "test");

    [Fact]
    public async Task Resolve_PackRowsRankAfterKeyedBeforeStandard()
    {
        var h = new FakeHubcap { HasManifest = true };
        var s = new FakeSources { Statuses = { ["Ryuu"] = "available" } };
        var sel = new ManifestSourceSelector(h, s, new FakeSecrets("key"),
            packs: new FakePacks(Pack("mirror")), packProber: new FakeProber(PackProbeResult.Found));
        var res = await sel.ResolveAsync(730);

        Assert.Equal("Sadie (Morrenus)", res.Rows[0].Name);   // keyed still first
        Assert.Equal("mirror", res.Rows[1].Name);             // pack beats the built-in row
        Assert.Equal("Ryuu", res.Rows[2].Name);
        Assert.True(res.Rows[1].IsPack);
    }

    [Fact]
    public async Task FastPick_PackAvailable_PickedOverLuaTools()
    {
        var h = new FakeHubcap();
        var s = new FakeSources { Statuses = { ["Ryuu"] = "available" } };
        var sel = new ManifestSourceSelector(h, s, new FakeSecrets(null),
            packs: new FakePacks(Pack("mirror")), packProber: new FakeProber(PackProbeResult.Found));
        var pick = await sel.FastPickAsync(await sel.ResolveAsync(730));

        Assert.NotNull(pick);
        Assert.Equal("mirror", pick.Pick.Name);               // quota-free source wins the fetch
    }

    [Fact]
    public async Task Resolve_PackNotFound_ShowsUnavailableRowLikeBuiltIns()
    {
        var s = new FakeSources { Statuses = { ["Ryuu"] = "available" } };
        var sel = new ManifestSourceSelector(new FakeHubcap(), s, new FakeSecrets(null),
            packs: new FakePacks(Pack("mirror")), packProber: new FakeProber(PackProbeResult.NotFound));
        var res = await sel.ResolveAsync(730);

        var row = Assert.Single(res.Rows, r => r.Name == "mirror");
        Assert.False(row.Available);
        Assert.False(row.CanDownload);
    }

    [Fact]
    public async Task Resolve_PackProbeInconclusive_NoRow()
    {
        var s = new FakeSources { Statuses = { ["Ryuu"] = "available" } };
        var sel = new ManifestSourceSelector(new FakeHubcap(), s, new FakeSecrets(null),
            packs: new FakePacks(Pack("mirror")), packProber: new FakeProber(PackProbeResult.Unknown));
        var res = await sel.ResolveAsync(730);

        Assert.DoesNotContain(res.Rows, r => r.Name == "mirror");
    }

    // ── Keyed pack rows: the user's own credential unlocks them ─────

    private static PackSource KeyedPack(string name) =>
        new(name, name, SourceKind.LuaFile, "https://example.com/{appid}.lua", [], "test",
            new PackAuth("X-Auth-Key", null, "ryuu"));

    [Fact]
    public async Task Resolve_KeyedPackRow_LockedWithoutTheKey()
    {
        var sel = new ManifestSourceSelector(new FakeHubcap(), new FakeSources(), new FakeSecrets(null),
            packs: new FakePacks(KeyedPack("ryuu-pack")), packProber: new FakeProber(PackProbeResult.Found));
        var res = await sel.ResolveAsync(730);

        var row = Assert.Single(res.Rows, r => r.Name == "ryuu-pack");
        Assert.True(row.NeedsKey);
        Assert.True(row.Locked);        // the UI shows "needs a key", not a failed download
        Assert.False(row.CanDownload);
    }

    [Fact]
    public async Task Resolve_KeyedPackRow_UnlockedWithTheKey()
    {
        var secrets = new FakeSecrets(null);
        secrets.Keys["ryuu"] = "user-key";
        var sel = new ManifestSourceSelector(new FakeHubcap(), new FakeSources(), secrets,
            packs: new FakePacks(KeyedPack("ryuu-pack")), packProber: new FakeProber(PackProbeResult.Found));
        var res = await sel.ResolveAsync(730);

        var row = Assert.Single(res.Rows, r => r.Name == "ryuu-pack");
        Assert.True(row.NeedsKey);
        Assert.False(row.Locked);
        Assert.True(row.CanDownload);   // own quota, direct fetch — no lua.tools round-trip
    }

    // ── Ryuu row with the user's own key: probe overrides the backend's guest verdict ─────

    private static (ManifestSourceSelector, FakeSecrets) RyuuSelector(Dictionary<string, string> statuses, bool? probe)
    {
        var secrets = new FakeSecrets(null);
        secrets.Keys["ryuu"] = "user-key";
        var sel = new ManifestSourceSelector(new FakeHubcap(), new FakeSources { Statuses = statuses },
            secrets, ryuu: new FakeRyuu(probe));
        return (sel, secrets);
    }

    [Fact]
    public async Task Resolve_KeyedRyuu_ProbeOverridesBackend403()
    {
        var (sel, _) = RyuuSelector(new() { ["Ryuu"] = "error 403" }, probe: true);
        var res = await sel.ResolveAsync(730);

        var row = Assert.Single(res.Rows, r => r.Name == "Ryuu");
        Assert.Equal("available", row.Status);   // key holder sees their real availability
        Assert.True(row.CanDownload);
    }

    [Fact]
    public async Task Resolve_KeyedRyuu_GameMissing_ShowsUnavailable()
    {
        var (sel, _) = RyuuSelector(new() { ["Ryuu"] = "error 403" }, probe: false);
        var res = await sel.ResolveAsync(730);

        var row = Assert.Single(res.Rows, r => r.Name == "Ryuu");
        Assert.Equal("unavailable", row.Status);
        Assert.False(row.CanDownload);
    }

    [Fact]
    public async Task Resolve_KeyedRyuu_ProbeInconclusive_ShowsUnknown()
    {
        var (sel, _) = RyuuSelector(new() { ["Ryuu"] = "error 403" }, probe: null);
        var res = await sel.ResolveAsync(730);

        var row = Assert.Single(res.Rows, r => r.Name == "Ryuu");
        Assert.Equal("unknown", row.Status);     // honest — not the backend's stale guest 403
    }

    [Fact]
    public async Task Resolve_KeylessRyuu_KeepsBackendVerdict()
    {
        var s = new FakeSources { Statuses = { ["Ryuu"] = "error 403" } };
        var sel = new ManifestSourceSelector(new FakeHubcap(), s, new FakeSecrets(null),
            ryuu: new FakeRyuu(true));
        var res = await sel.ResolveAsync(730);

        var row = Assert.Single(res.Rows, r => r.Name == "Ryuu");
        Assert.Equal("error 403", row.Status);   // no key → the guest-level status is honest
    }
}
