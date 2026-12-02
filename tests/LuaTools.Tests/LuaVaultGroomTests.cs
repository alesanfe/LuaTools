using System.IO;
using System.Net.Http;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using Xunit;

namespace LuaTools.Tests;

/// <summary>CACHE-002: LuaVault size bounds, orphan cleanup, corrupt quarantine, LRU eviction.</summary>
public class LuaVaultGroomTests : IDisposable
{
    private const long AppId = 386940;

    private readonly string _tmp = Path.Combine(Path.GetTempPath(), $"groom_{Guid.NewGuid():N}");
    private readonly string _plugIn;
    private readonly string _root;
    private readonly LuaVault _vault;

    private const string PlainLua = "addappid(386940)\n";
    private const string PinnedLua = """
        addappid(386940)
        setManifestid(228983,"222222222")
        """;

    public LuaVaultGroomTests()
    {
        _plugIn = Path.Combine(_tmp, "stplug-in");
        _root = Path.Combine(_tmp, "luavault");
        Directory.CreateDirectory(_plugIn);
        _vault = new LuaVault(() => _plugIn, _root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tmp, recursive: true); } catch { }
    }

    private string WriteSource(string text, string name)
    {
        string p = Path.Combine(_tmp, name);
        File.WriteAllText(p, text);
        return p;
    }

    [Fact]
    public void Groom_Deletes_Orphan_Files()
    {
        _vault.Capture(AppId, WriteSource(PlainLua, "a.lua"), LuaVariantKind.Default);
        // Drop a stray .lua into the app dir that no index row references.
        string orphan = Path.Combine(_root, AppId.ToString(), "deadbeef.lua");
        File.WriteAllText(orphan, "junk");

        var stats = _vault.CollectStats();
        Assert.Equal(1, stats.OrphanFiles);

        var result = _vault.Groom(long.MaxValue);
        Assert.Equal(1, result.OrphansDeleted);
        Assert.False(File.Exists(orphan));
        Assert.Equal(0, _vault.CollectStats().OrphanFiles);
    }

    [Fact]
    public void Groom_Quarantines_Corrupt_Entries()
    {
        var v = _vault.Capture(AppId, WriteSource(PlainLua, "a.lua"), LuaVariantKind.Default)!;
        // Overwrite the stored bytes — filename no longer matches content hash.
        File.WriteAllText(Path.Combine(_root, AppId.ToString(), v.Hash + ".lua"), "tampered!");

        var stats = _vault.CollectStats();
        Assert.Equal(1, stats.CorruptFiles);

        var result = _vault.Groom(long.MaxValue);
        Assert.Equal(1, result.CorruptQuarantined);
        Assert.Empty(_vault.GetVariants(AppId)); // de-indexed
        // Quarantined file itself is cleaned on the NEXT groom (grace period for inspection).
        Assert.True(Directory.EnumerateFiles(_root, "*.corrupt", SearchOption.AllDirectories).Any());
        _vault.Groom(long.MaxValue);
        Assert.False(Directory.EnumerateFiles(_root, "*.corrupt", SearchOption.AllDirectories).Any());
    }

    [Fact]
    public void Groom_Never_Evicts_Active_Pinned_Or_Preset()
    {
        // Active variant: live lua matches its bytes.
        File.WriteAllText(Path.Combine(_plugIn, $"{AppId}.lua"), PlainLua);
        var active = _vault.Capture(AppId, WriteSource(PlainLua, "live.lua"), LuaVariantKind.Default);
        var pinned = _vault.Capture(AppId, WriteSource(PinnedLua, "pin.lua"), LuaVariantKind.Build, "9999");
        var preset = _vault.SaveText(AppId, "addappid(386940) -- my preset\n", "keep me");

        // Tiny cap → everything eligible would go, but none of these is eligible.
        var result = _vault.Groom(1);
        Assert.Equal(0, result.VariantsEvicted);
        Assert.Equal(3, _vault.GetVariants(AppId).Count);
    }

    [Fact]
    public void Groom_Evicts_Oldest_NonProtected_First()
    {
        // Two non-protected defaults (no live file → neither is "active").
        var old = _vault.Capture(AppId, WriteSource("addappid(386940) -- old\n", "old.lua"), LuaVariantKind.Default)!;
        var newer = _vault.Capture(AppId, WriteSource("addappid(386940) -- new\n", "new.lua"), LuaVariantKind.Default)!;

        long totalBytes = _vault.CollectStats().TotalBytes;
        // Cap just under total → at least one must go; the older goes first.
        var result = _vault.Groom(totalBytes - 1);
        Assert.Equal(1, result.VariantsEvicted);
        var remaining = _vault.GetVariants(AppId);
        Assert.Single(remaining);
        Assert.Equal(newer.Hash, remaining[0].Hash);
    }

    [Fact]
    public void Groom_Reports_When_Nothing_Evictable()
    {
        var preset = _vault.SaveText(AppId, "addappid(386940) -- preset\n", "only");
        var stats = _vault.CollectStats();
        Assert.Equal(0, stats.EvictableVariants); // preset is user data — never counted
        var result = _vault.Groom(1);
        Assert.Equal(0, result.VariantsEvicted);
        Assert.Single(_vault.GetVariants(AppId));
    }

    [Fact]
    public void Settings_Clamp_Vault_Limit()
    {
        var file = Path.Combine(Path.GetTempPath(), "lt-vault-clamp-" + Guid.NewGuid().ToString("N"), "settings.json");
        var s = new SettingsService(file);
        s.LuaVaultMaxBytes = 1;                                    // below 256 MB
        Assert.Equal(SettingsService.VaultLimitMinBytes, s.LuaVaultMaxBytes);
        s.LuaVaultMaxBytes = 100L * 1024 * 1024 * 1024;            // above 20 GB
        Assert.Equal(SettingsService.VaultLimitMaxBytes, s.LuaVaultMaxBytes);
    }
}

/// <summary>CACHE-003: negative caching — definitive absences cached, transient faults not.</summary>
public class NegativeCacheTests
{
    private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private NegativeCacheService New() => new(() => _now);

    private static HttpResponseMessage Resp(System.Net.HttpStatusCode code, TimeSpan? retryAfter = null)
    {
        var r = new HttpResponseMessage(code);
        if (retryAfter is { } ra) r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(ra);
        return r;
    }

    [Fact]
    public void NotFound_Is_Negated_For_The_Policy_Ttl()
    {
        var c = New();
        Assert.True(c.RecordIfAbsence("u", Resp(System.Net.HttpStatusCode.NotFound)));
        Assert.True(c.IsNegated("u"));
        _now += TimeSpan.FromMinutes(9);
        Assert.True(c.IsNegated("u"));
        _now += TimeSpan.FromMinutes(2); // past 10 min
        Assert.False(c.IsNegated("u"));
    }

    [Fact]
    public void RateLimit_Honors_RetryAfter()
    {
        var c = New();
        Assert.True(c.RecordIfAbsence("u", Resp((System.Net.HttpStatusCode)429, TimeSpan.FromSeconds(90))));
        Assert.True(c.Remaining("u") <= TimeSpan.FromSeconds(90));
        _now += TimeSpan.FromSeconds(91);
        Assert.False(c.IsNegated("u"));
    }

    [Fact]
    public void RateLimit_Without_Header_Uses_Default_Ttl_And_Clamps_Huge_Values()
    {
        var c = New();
        c.RecordIfAbsence("u", Resp((System.Net.HttpStatusCode)429));
        Assert.True(c.IsNegated("u"));

        c.Invalidate("u");
        Assert.False(c.IsNegated("u"));

        // A hostile Retry-After of 30 days must not bench the URL for a month.
        c.RecordIfAbsence("u", Resp((System.Net.HttpStatusCode)429, TimeSpan.FromDays(30)));
        Assert.True(c.Remaining("u") <= NegativeCacheService.MaxRetryAfter);
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.InternalServerError)]
    [InlineData(System.Net.HttpStatusCode.BadGateway)]
    [InlineData(System.Net.HttpStatusCode.ServiceUnavailable)]
    public void Server_Errors_Are_Never_Cached_As_Absences(System.Net.HttpStatusCode code)
    {
        var c = New();
        Assert.False(c.RecordIfAbsence("u", Resp(code)));   // policy: 5xx is transient, not "missing"
        Assert.False(c.IsNegated("u"));
    }

    [Fact]
    public void Manual_Invalidate_Works()
    {
        var c = New();
        c.RecordIfAbsence("u", Resp(System.Net.HttpStatusCode.NotFound));
        Assert.True(c.IsNegated("u"));
        c.Invalidate("u");
        Assert.False(c.IsNegated("u"));
    }
}

/// <summary>CACHE-001: every cache documents its policy through one contract.</summary>
public class CacheContractTests
{
    [Fact]
    public void Registry_Lists_All_Caches_With_Policies()
    {
        var vault = new LuaVault(() => null, Path.Combine(Path.GetTempPath(), "noop"));
        var registry = new CacheRegistry(
            vault,
            new SteamAppInfoCache(new CacheService(), Microsoft.Extensions.Logging.Abstractions.NullLogger<SteamAppInfoCache>.Instance),
            new CoverCache(),
            new ThumbnailCache(),
            new NegativeCacheService());

        Assert.Equal(5, registry.Caches.Count);
        foreach (var c in registry.Caches)
        {
            Assert.False(string.IsNullOrEmpty(c.Policy.Eviction));
            Assert.False(string.IsNullOrEmpty(c.Policy.NegativeSemantics));
            Assert.False(string.IsNullOrEmpty(c.Policy.Persistence));
            Assert.False(string.IsNullOrEmpty(c.Policy.Provenance));
        }
        // The vault holds user data — it's listed but can't be bulk-cleared.
        Assert.False(registry.Caches.Single(c => c.Id == "luavault").CanClear);
        Assert.True(registry.Caches.Where(c => c.Id != "luavault").All(c => c.CanClear));
    }
}
