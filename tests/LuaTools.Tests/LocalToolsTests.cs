using System.IO;
using System.Text.Json;
using LuaTools.Application.Abstractions;
using LuaTools.Domain;
using LuaTools.Infrastructure.Local;
using LuaTools.Infrastructure.Network;
using Xunit;

namespace LuaTools.Tests;

public sealed class LocalToolsTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "luatools-tests-" + Guid.NewGuid().ToString("N"));

    public LocalToolsTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, recursive: true); } catch { } }

    private sealed class TestPaths(string root) : IPlatformPaths
    {
        public string DataDir => root;
        public string LogsDir => Path.Combine(root, "logs");
        public string SecretsDir => Path.Combine(root, "secrets");
        public string VaultDir => Path.Combine(root, "vault");
        public string DepotCacheDir => Path.Combine(root, "depot");
        public string QueueFile => Path.Combine(root, "queue.json");
    }

    // ── SaveGameManager ────────────────────────────────────────────────────

    [Fact]
    public void Save_Backup_Then_PruneList_Keeps_The_Retention_Schedule()
    {
        var now = DateTime.UtcNow;
        var backups = Enumerable.Range(0, 40)
            .Select(i => (Path: $"b-{i:D2}", Time: now.AddHours(-6 * i)))
            .ToList();

        var pruned = SaveGameManager.PruneList(backups);
        var kept = backups.Select(b => b.Path).Except(pruned, StringComparer.Ordinal).ToList();

        // 5 recent + up to 5 days + 4 weeks + 6 months; 40 backups @6h spacing covers 10 days.
        Assert.Equal(backups[0].Path, kept[0]); // newest always kept
        Assert.InRange(kept.Count, 5, 15);
        Assert.Equal(40, kept.Count + pruned.Count);
    }

    [Fact]
    public void Save_ExpandPcgwPath_Expands_Known_Tokens_And_Rejects_Unresolvable()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        Assert.Equal(Path.Combine(appData, "Foo", "saves"),
            SaveGameManager.ExpandPcgwPath(@"{{p|appdata}}\Foo\saves"));
        Assert.Null(SaveGameManager.ExpandPcgwPath(@"{{p|unknown_token}}\Foo"));
        Assert.Null(SaveGameManager.ExpandPcgwPath("relative\\path"));
        Assert.Null(SaveGameManager.ExpandPcgwPath(""));
    }

    [Fact]
    public async Task Save_BackupAsync_Zips_The_Folder_And_Lists_It()
    {
        var saves = Path.Combine(_tmp, "saves");
        Directory.CreateDirectory(saves);
        File.WriteAllText(Path.Combine(saves, "slot1.sav"), "payload");

        var mgr = new SaveGameManager(new TestPaths(Path.Combine(_tmp, "data")));
        var backup = await mgr.BackupAsync(1234, saves);

        Assert.NotNull(backup);
        Assert.True(File.Exists(backup!.Path));
        var listed = mgr.ListBackups(1234);
        Assert.Single(listed);

        var target = Path.Combine(_tmp, "restored");
        Assert.Equal(1, await mgr.RestoreAsync(backup.Path, target));
        Assert.Equal("payload", File.ReadAllText(Path.Combine(target, "slot1.sav")));
    }

    // ── DiskSpacePlanner ───────────────────────────────────────────────────

    [Fact]
    public void Disk_Plan_Uses_The_Larger_Of_Ten_Percent_Or_Five_Gb()
    {
        // 1 GB required → margin is 5 GB (the floor wins).
        var small = DiskSpacePlanner.PlanFreeSpace(7L * 1024 * 1024 * 1024, 1L * 1024 * 1024 * 1024);
        Assert.True(small.Ok);
        Assert.Equal(5L * 1024 * 1024 * 1024, small.MarginBytes);

        // 100 GB required → margin is 10 GB (10% wins).
        var large = DiskSpacePlanner.PlanFreeSpace(105L * 1024 * 1024 * 1024, 100L * 1024 * 1024 * 1024);
        Assert.False(large.Ok); // 105 < 110 needed
        Assert.Equal(10L * 1024 * 1024 * 1024, large.MarginBytes);
    }

    // ── LaunchOptionManager ────────────────────────────────────────────────

    [Fact]
    public void Launch_Validate_Rejects_Control_Chars_And_Oversized_Options()
    {
        Assert.NotNull(LaunchOptionManager.Validate(new LaunchProfile { Name = "", Options = "-x" }));
        Assert.NotNull(LaunchOptionManager.Validate(new LaunchProfile { Name = "a", Options = new string('x', 2000) }));
        Assert.NotNull(LaunchOptionManager.Validate(new LaunchProfile { Name = "a", Options = "-x\n-y" }));
        Assert.Null(LaunchOptionManager.Validate(new LaunchProfile { Name = "safe", Options = "-windowed -novid" }));
    }

    [Fact]
    public void Launch_BuildOptionString_Puts_Env_Vars_First()
    {
        var p = new LaunchProfile
        {
            Name = "modded",
            Options = "-windowed",
            EnvVars = { ["DXVK_HUD"] = "fps", ["PROTON_LOG"] = "1" },
        };
        var s = LaunchOptionManager.BuildOptionString(p);
        Assert.EndsWith("-windowed", s);
        Assert.Contains("+DXVK_HUD fps", s);
        Assert.Contains("+PROTON_LOG 1", s);
    }

    [Fact]
    public void Launch_Save_List_Delete_Roundtrip()
    {
        var mgr = new LaunchOptionManager(new TestPaths(Path.Combine(_tmp, "data")));
        Assert.Null(mgr.Save(42, new LaunchProfile { Name = "bench", Options = "-benchmark" }));
        Assert.Single(mgr.List(42));
        Assert.True(mgr.Delete(42, "bench"));
        Assert.Empty(mgr.List(42));
        Assert.False(mgr.Delete(42, "bench"));
    }

    // ── PcGamingWikiService ────────────────────────────────────────────────

    [Fact]
    public void Pcgw_ParseWikitext_Extracts_Engines_Paths_And_Flags()
    {
        const string wt = """
            {{Infobox game
            |engine = {{Infobox game/row/engine|Unreal Engine 5}}
            |ultrawidescreen = true
            |hdr = limited
            |controller support = full
            |save game cloud = true
            |crossplay = hackable
            }}
            {{Game data/saves|Windows|%LOCALAPPDATA%\Game\Saved}}
            {{Game data/config|Windows|{{p|localappdata}}\Game\Config}}
            """;
        var p = PcGamingWikiService.ParseWikitext("Some Game", wt);

        Assert.Contains("Unreal Engine 5", p.Engines);
        Assert.Equal("true", p.Ultrawide);
        Assert.Equal("limited", p.Hdr);
        Assert.Equal("full", p.Controller);
        Assert.Equal("true", p.SaveCloud);
        Assert.Equal("hackable", p.Crossplay);
        Assert.Single(p.SavePaths);
        Assert.Single(p.ConfigPaths);
    }

    [Fact]
    public void Pcgw_ParseWikitext_Strips_Markup_From_Values()
    {
        const string wt = "|ultrawide = true<ref>citation</ref><!-- note -->\n";
        var p = PcGamingWikiService.ParseWikitext("G", wt);
        Assert.Equal("true", p.Ultrawide);
    }

    // ── ProviderRegistry ───────────────────────────────────────────────────

    [Fact]
    public void Provider_State_Transitions_Follow_The_Outcome_Sequences()
    {
        var now = DateTimeOffset.Parse("2025-01-01T00:00:00Z");
        var reg = new ProviderRegistry(() => now);

        Assert.Equal(ProviderState.Healthy, reg.State("a")); // never reported → healthy

        reg.Report("a", ProviderOutcome.Transient);
        Assert.Equal(ProviderState.Healthy, reg.State("a")); // first failure tolerated
        reg.Report("a", ProviderOutcome.Transient);
        Assert.Equal(ProviderState.Degraded, reg.State("a"));
        for (int i = 0; i < 3; i++) reg.Report("a", ProviderOutcome.Transient);
        Assert.Equal(ProviderState.Offline, reg.State("a"));

        reg.Report("a", ProviderOutcome.Success);
        Assert.Equal(ProviderState.Healthy, reg.State("a"));

        reg.Report("b", ProviderOutcome.RateLimited);
        Assert.Equal(ProviderState.RateLimited, reg.State("b"));
        reg.Report("b", ProviderOutcome.Unauthorized);
        Assert.Equal(ProviderState.Unauthorized, reg.State("b")); // sticky
        reg.Report("b", ProviderOutcome.Success);
        Assert.Equal(ProviderState.Unauthorized, reg.State("b")); // sticky does not self-heal
        reg.SetState("b", ProviderState.Healthy);
        Assert.Equal(ProviderState.RateLimited, reg.State("b")); // cooldown window still real
        now = now.AddMinutes(2); // window expires → healthy
        Assert.Equal(ProviderState.Healthy, reg.State("b"));
    }

    [Fact]
    public void Provider_Snapshot_Sorts_Worst_First()
    {
        var reg = new ProviderRegistry(() => DateTimeOffset.UtcNow);
        reg.Report("good", ProviderOutcome.Success);
        for (int i = 0; i < 6; i++) reg.Report("bad", ProviderOutcome.Transient);

        var snap = reg.Snapshot();
        Assert.Equal("bad", snap[0].Name);
        Assert.True(snap[0].Score < snap[1].Score);
    }

    // ── LocalIntegrityService ──────────────────────────────────────────────

    [Fact]
    public async Task Integrity_Snapshot_Then_Diff_Detects_Add_Remove_Modify()
    {
        var dir = Path.Combine(_tmp, "game");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "keep.txt"), "same");
        File.WriteAllText(Path.Combine(dir, "change.txt"), "old");
        File.WriteAllText(Path.Combine(dir, "gone.txt"), "bye");

        var svc = new LocalIntegrityService(new TestPaths(Path.Combine(_tmp, "data")));
        Assert.Equal(3, await svc.SnapshotAsync(77, dir));

        File.WriteAllText(Path.Combine(dir, "change.txt"), "new!");
        File.Delete(Path.Combine(dir, "gone.txt"));
        File.WriteAllText(Path.Combine(dir, "fresh.txt"), "hi");

        var diff = await svc.DiffAsync(77, dir);
        Assert.NotNull(diff);
        Assert.Equal(["fresh.txt"], diff!.Added);
        Assert.Equal(["gone.txt"], diff.Removed);
        Assert.Equal(["change.txt"], diff.Modified);
        Assert.Equal(3, diff.TotalChanges);
        Assert.NotNull(svc.SnapshotTime(77));
        Assert.Null(await svc.DiffAsync(999, dir)); // no snapshot → null
    }

    // ── DependencyDetector ─────────────────────────────────────────────────

    [Fact]
    public void Dep_PeArch_Reads_The_Coff_Machine_Type()
    {
        // Minimal PE: MZ header with e_lfanew=0x80, "PE\0\0" + machine 0x8664 (x64).
        var bytes = new byte[0x100];
        bytes[0] = (byte)'M'; bytes[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(bytes, 0x3C);
        bytes[0x80] = (byte)'P'; bytes[0x81] = (byte)'E';
        BitConverter.GetBytes((ushort)0x8664).CopyTo(bytes, 0x84);
        var path = Path.Combine(_tmp, "fake.exe");
        File.WriteAllBytes(path, bytes);

        Assert.Equal("x64", DependencyDetector.PeArch(path));
        Assert.Null(DependencyDetector.PeArch(Path.Combine(_tmp, "missing.exe")));
    }

    // ── SteamCapabilityService ─────────────────────────────────────────────

    [Fact]
    public async Task Capability_Snapshot_Loads_And_Supports_Matches_Interface()
    {
        var path = Path.Combine(_tmp, "steam-capabilities.json");
        var stored = new
        {
            Interfaces = new[]
            {
                new
                {
                    name = "ISteamNews",
                    methods = new[] { new { name = "GetNewsForApp", version = 2, httpmethod = "GET" } },
                },
            },
        };
        File.WriteAllText(path, JsonSerializer.Serialize(stored));

        var svc = new SteamCapabilityService(new SteamPublicApi(), path, now: () => DateTimeOffset.UtcNow);
        await svc.EnsureFreshAsync(); // fresh snapshot → no network needed

        Assert.True(svc.Supports("ISteamNews", "GetNewsForApp"));
        Assert.False(svc.Supports("ISteamNews", "NoSuchMethod"));
        Assert.False(svc.Supports("INoSuch", "GetNewsForApp"));
        Assert.NotNull(svc.Interfaces);
    }
}
