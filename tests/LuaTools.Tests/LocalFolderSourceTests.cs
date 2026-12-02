using System.IO;
using LuaTools.Application.Abstractions;
using LuaTools.Application.Sources;
using LuaTools.Domain;
using LuaTools.Infrastructure.Local;
using LuaTools.Infrastructure.Network;
using LuaTools.Infrastructure.Sources;
using LuaTools.Presentation.ViewModels;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// The permanent local-folder provider (<c>DataDir\sources\local\{appid}\</c>) and the surfaces
/// that consume it: the picker row the selector synthesizes, the depot-manifest scan, and the
/// fetch-staging contract the install pipeline relies on.
/// </summary>
public sealed class LocalFolderSourceTests : IDisposable
{
    private const long AppId = 480; // Spacewar — the classic test appid

    private readonly string _tmp = Path.Combine(Path.GetTempPath(), $"lt-local-{Guid.NewGuid():N}");

    public LocalFolderSourceTests() => Directory.CreateDirectory(_tmp);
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

    private LocalFolderService NewService() => new(new TestPaths(_tmp));

    private string GameDir(long appId = AppId) =>
        Path.Combine(_tmp, "sources", "local", appId.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private string WriteGameFile(string name, string content = "x")
    {
        var dir = GameDir();
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    // ── HasGame / finders ────────────────────────────────────────────

    [Fact]
    public void HasGame_EmptyOrMissingDir_False()
    {
        var svc = NewService();
        Assert.False(svc.HasGame(AppId));                    // dir doesn't exist
        Directory.CreateDirectory(GameDir());
        Assert.False(svc.HasGame(AppId));                    // exists but empty
    }

    [Fact]
    public void HasGame_DepotOnlyFolder_False()
    {
        // A lone .manifest is not installable content — the picker's "download this game" offer
        // must never come from a depot-only folder.
        WriteGameFile("480_1234567890.manifest");
        Assert.False(NewService().HasGame(AppId));
    }

    [Fact]
    public void HasGame_LuaOrZip_True()
    {
        WriteGameFile($"{AppId}.lua");
        Assert.True(NewService().HasGame(AppId));
        Directory.Delete(GameDir(), recursive: true);
        WriteGameFile($"{AppId}.zip");
        Assert.True(NewService().HasGame(AppId));
    }

    [Fact]
    public void FindZip_PrefersExactAppidName_ThenSingleFallback()
    {
        var svc = NewService();
        WriteGameFile("other.zip");
        var exact = WriteGameFile($"{AppId}.zip");
        Assert.Equal(exact, svc.FindZip(AppId));              // exact name wins over an arbitrary zip
        File.Delete(exact);
        Assert.EndsWith("other.zip", svc.FindZip(AppId));     // falls back to the only zip present
    }

    [Fact]
    public void FindDepotManifest_EnforcesTheDepotManifestNameShape()
    {
        var svc = NewService();
        var hit = WriteGameFile("480_1234567890.manifest");
        WriteGameFile("notes.manifest");                      // wrong shape — never served

        Assert.Equal(hit, svc.FindDepotManifest(AppId, 480, "1234567890"));
        Assert.Null(svc.FindDepotManifest(AppId, 480, "999"));      // wrong manifest id
        Assert.Null(svc.FindDepotManifest(AppId, 481, "1234567890")); // wrong depot
    }

    [Fact]
    public void FindDepotManifest_WithoutAppId_FlatScansGameFolders()
    {
        var svc = NewService();
        var hit = WriteGameFile("480_1234567890.manifest");
        Assert.Equal(hit, svc.FindDepotManifest(null, 480, "1234567890"));
    }

    // ── FetchAsync staging ───────────────────────────────────────────

    [Fact]
    public async Task FetchAsync_StagesACopy_ThrowingWhenFolderEmpty()
    {
        var svc = NewService();
        await Assert.ThrowsAsync<DownloadAbortedException>(() => svc.FetchAsync(AppId));

        var src = WriteGameFile($"{AppId}.lua", "-- lua");
        var staged = await svc.FetchAsync(AppId);
        try
        {
            Assert.True(File.Exists(staged.FilePath));
            Assert.Equal("-- lua", File.ReadAllText(staged.FilePath));
            Assert.Equal(Path.GetFileName(src), staged.FileName);
        }
        finally { File.Delete(staged.FilePath); }
    }

    // ── Selector row ─────────────────────────────────────────────────

    private sealed class FakeLocal(bool has) : ILocalFolderSource
    {
        public bool HasGame(long appId) => has;
    }

    private sealed class FakeHubcap : IHubcapApi
    {
        public Task<HubcapStats?> GetStatsAsync(string key, CancellationToken ct = default)
            => Task.FromResult<HubcapStats?>(null);
        public Task<HubcapManifestStatus?> CheckStatusAsync(string key, string appid, CancellationToken ct = default)
            => Task.FromResult<HubcapManifestStatus?>(null);
    }

    private sealed class FakeSources : ISourceStatusApi
    {
        public Dictionary<string, string> Statuses { get; set; } = new();
        public Task<IReadOnlyDictionary<string, string>> CheckSourcesAsync(string appid, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>(Statuses));
    }

    private sealed class FakeSecrets : IProviderSecrets
    {
        public string? HubcapApiKey { get; set; }
        public string? KeyFor(string keyId) => null;
    }

    [Fact]
    public async Task Resolve_LocalRowAppears_WhenFolderHasGame()
    {
        var sel = new ManifestSourceSelector(new FakeHubcap(),
            new FakeSources { Statuses = { ["Ryuu"] = "available" } },
            new FakeSecrets(), local: new FakeLocal(true));
        var res = await sel.ResolveAsync(AppId);

        var row = Assert.Single(res.Rows, r => r.Name == "local-files");
        Assert.True(row.IsLocal);
        Assert.False(row.IsPack);
        Assert.Equal("local", row.Badge);
        Assert.True(row.CanDownload);                          // no key, no lock
        var names = res.Rows.Select(r => r.Name).ToList();
        Assert.True(names.IndexOf("local-files") < names.IndexOf("Ryuu")); // beats built-in keyless rows
    }

    [Fact]
    public async Task Resolve_NoLocalRow_WhenFolderEmptyOrSourceAbsent()
    {
        var sel = new ManifestSourceSelector(new FakeHubcap(),
            new FakeSources { Statuses = { ["Ryuu"] = "available" } },
            new FakeSecrets(), local: new FakeLocal(false));
        var res = await sel.ResolveAsync(AppId);
        Assert.DoesNotContain(res.Rows, r => r.IsLocal);

        var noLocal = new ManifestSourceSelector(new FakeHubcap(), new FakeSources(), new FakeSecrets());
        Assert.DoesNotContain((await noLocal.ResolveAsync(AppId)).Rows, r => r.IsLocal);
    }

    [Fact]
    public async Task FastPick_LocalHasGame_WinsOverBuiltInKeyless()
    {
        var sel = new ManifestSourceSelector(new FakeHubcap(),
            new FakeSources { Statuses = { ["Ryuu"] = "available" } },
            new FakeSecrets(), local: new FakeLocal(true));
        var pick = await sel.FastPickAsync(await sel.ResolveAsync(AppId));

        Assert.NotNull(pick);
        Assert.Equal("local-files", pick.Pick.Name);           // bytes on disk beat the network
    }
}

/// <summary>
/// Feed parsing (Atom + RSS → FeedEntry, garbage → null) and the provider-feed monitor's row
/// formatting — the offline half of the source-updates surface.
/// </summary>
public sealed class FeedServiceTests
{
    [Fact]
    public void Parse_AtomFeed_YieldsEntries()
    {
        const string atom = """
            <?xml version="1.0" encoding="utf-8"?>
            <feed xmlns="http://www.w3.org/2005/Atom">
              <entry>
                <id>tag:github.com,2008:Repository/1/v3.4.1</id>
                <title>v3.4.1</title>
                <link href="https://github.com/x/y/releases/tag/v3.4.1"/>
                <updated>2026-01-02T10:00:00Z</updated>
              </entry>
              <entry><id>e2</id><title>v3.4.0</title></entry>
            </feed>
            """;

        var entries = SyndicationFeedService.Parse(atom);

        Assert.NotNull(entries);
        Assert.Equal(2, entries.Count);
        Assert.Equal("v3.4.1", entries[0].Title);
        Assert.Equal("https://github.com/x/y/releases/tag/v3.4.1", entries[0].Link);
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 10, 0, 0, TimeSpan.Zero), entries[0].Published);
    }

    [Fact]
    public void Parse_RssChannel_YieldsItems()
    {
        const string rss = """
            <?xml version="1.0"?>
            <rss version="2.0"><channel>
              <item>
                <guid>g1</guid><title>Release 2.0</title>
                <link>https://example.org/r2</link>
                <pubDate>Fri, 02 Jan 2026 10:00:00 GMT</pubDate>
              </item>
            </channel></rss>
            """;

        var entries = SyndicationFeedService.Parse(rss);

        var e = Assert.Single(entries!);
        Assert.Equal("Release 2.0", e.Title);
        Assert.Equal("https://example.org/r2", e.Link);
        Assert.NotNull(e.Published);
    }

    [Fact]
    public void Parse_GarbageOrNonFeedXml_Null()
    {
        Assert.Null(SyndicationFeedService.Parse("not xml at all"));
        Assert.Null(SyndicationFeedService.Parse("<html><body>nope</body></html>"));
        Assert.Null(SyndicationFeedService.Parse("<rss version=\"2.0\"><channel></channel></rss>"));
    }

    [Fact]
    public void SourceUpdate_Display_FormatsNameTitleAndDate()
    {
        var withDate = new ProviderFeedMonitor.SourceUpdate(
            "DepotDownloaderMod", "v3.4.1", "https://x", new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero));
        var noDate = new ProviderFeedMonitor.SourceUpdate("Steamless", "v3.0", null, null);

        Assert.Equal("DepotDownloaderMod · v3.4.1 · 2026-01-02", withDate.Display);
        Assert.Equal("Steamless · v3.0", noDate.Display);
    }
}

/// <summary>
/// SteamGridDB cover fallback — the "no key → never touches the network" contract, plus the
/// settings credential slot that arms it.
/// </summary>
public sealed class SteamGridDbTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), $"lt-sgdb-{Guid.NewGuid():N}");
    public SteamGridDbTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, recursive: true); } catch { } }

    private SettingsService NewSettings() =>
        new(Path.Combine(_tmp, "settings.json"), Path.Combine(_tmp, "secrets"));

    [Fact]
    public async Task GetGridUrl_NoKeyConfigured_NullWithoutNetwork()
    {
        using var svc = new SteamGridDbService(NewSettings());
        Assert.Null(await svc.GetGridUrlAsync(480));   // returns before _http is ever touched
    }

    [Fact]
    public void SteamGridDbApiKey_Slot_RoundtripsThroughKeyFor()
    {
        var settings = NewSettings();
        Assert.Null(settings.SteamGridDbApiKey);
        Assert.Null(settings.KeyFor("steamgriddb"));

        settings.SteamGridDbApiKey = "  sgdb-key-123  ";
        Assert.Equal("sgdb-key-123", settings.SteamGridDbApiKey);       // trimmed on store
        Assert.Equal("sgdb-key-123", settings.KeyFor("steamgriddb"));   // generic slot resolves

        settings.SteamGridDbApiKey = "  ";
        Assert.Null(settings.SteamGridDbApiKey);                        // whitespace clears
    }

    [Fact]
    public void SteamWebApiKey_Slot_RoundtripsThroughKeyFor()
    {
        var settings = NewSettings();
        Assert.Null(settings.SteamWebApiKey);
        Assert.Null(settings.KeyFor("steam-webapi"));

        settings.SteamWebApiKey = "  steam-key-456  ";
        Assert.Equal("steam-key-456", settings.SteamWebApiKey);         // trimmed on store
        Assert.Equal("steam-key-456", settings.KeyFor("steam-webapi")); // providers read this slot

        settings.SteamWebApiKey = "  ";
        Assert.Null(settings.SteamWebApiKey);                            // whitespace clears
    }
}

/// <summary>
/// The GameInfo flyout's local-tools surface: dep checks, launch profiles, disk space and the
/// mod-folder conflict scan — everything that works with no account and no network.
/// </summary>
public sealed class GameInfoVmLocalTests : IDisposable
{
    private const long AppId = 480;

    private readonly string _tmp = Path.Combine(Path.GetTempPath(), $"lt-gameinfo-{Guid.NewGuid():N}");

    public GameInfoVmLocalTests() => Directory.CreateDirectory(_tmp);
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

    private sealed class ScriptedDialogs(string? folder, bool confirm = false) : IDialogService
    {
        public string? PickFolder(string? title, string? initialDirectory = null) => folder;
        public string? PickSaveFile(string? title, string? filter, string? defaultFileName, string? initialDirectory = null) => null;
        public string? PickOpenFile(string? title, string? filter, string? initialDirectory = null) => null;
        public IReadOnlyList<string> PickOpenFiles(string? title, string? filter, string? initialDirectory = null) => [];
        public Task ShowInformationAsync(string title, string message, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ShowWarningAsync(string title, string message, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ShowErrorAsync(string title, string message, string? details = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> ConfirmAsync(string title, string message, string confirmText, string cancelText, bool isDestructive = false, CancellationToken cancellationToken = default) => Task.FromResult(confirm);
        public Task<DialogChoice> ChooseAsync(string title, string message, string primaryText, string secondaryText, string cancelText, bool isDestructive = false, CancellationToken cancellationToken = default) => Task.FromResult(DialogChoice.Cancel);
    }

    private GameInfoVm NewVm(out LaunchOptionManager launch, IDialogService? dialogs = null)
    {
        var paths = new TestPaths(_tmp);
        launch = new LaunchOptionManager(paths);
        return new GameInfoVm(
            new SteamPublicApi(), new PcGamingWikiService(),
            new SaveGameManager(paths), new LocalIntegrityService(paths),
            launch, dialogs);
    }

    [Fact]
    public void Load_WithInstallDir_PopulatesLocalTools()
    {
        var vm = NewVm(out var launch);
        launch.Save(AppId, new LaunchProfile { Name = "fast", Options = "-novid" });

        vm.Load(AppId, "Spacewar", _tmp);

        Assert.True(vm.HasInstallDir);
        Assert.True(vm.HasDepChecks);                  // registry scan always yields its fixed rows
        Assert.NotEmpty(vm.DiskFree);                  // a real dir reports free space
        var p = Assert.Single(vm.Profiles);
        Assert.Equal("fast", p.Name);
    }

    [Fact]
    public void Load_NoInstallDir_KeepsLocalToolsEmpty()
    {
        var vm = NewVm(out _);
        vm.Load(AppId, "Spacewar", null);

        Assert.False(vm.HasInstallDir);
        Assert.Empty(vm.DepChecks);
        Assert.Empty(vm.DiskFree);
    }

    [Fact]
    public void SaveProfile_Invalid_SetsErrorAndKeepsInputs()
    {
        var vm = NewVm(out _);
        vm.Load(AppId, "Spacewar", _tmp);

        vm.NewProfileName = "";                        // validation: name required
        vm.NewProfileOptions = "-novid";
        vm.SaveProfileCommand.Execute(null);

        Assert.Equal("profile name is required", vm.Status);
        Assert.Empty(vm.Profiles);
        Assert.Equal("-novid", vm.NewProfileOptions);  // inputs preserved for fixing
    }

    [Fact]
    public void SaveProfile_ThenDelete_Roundtrips()
    {
        var vm = NewVm(out _);
        vm.Load(AppId, "Spacewar", _tmp);

        vm.NewProfileName = "windowed";
        vm.NewProfileOptions = "-windowed -noborder";
        vm.SaveProfileCommand.Execute(null);

        var p = Assert.Single(vm.Profiles);
        Assert.Equal("windowed", p.Name);
        Assert.Equal("", vm.NewProfileName);           // inputs reset after a successful save
        Assert.True(vm.HasProfiles);

        vm.DeleteProfileCommand.Execute(p);
        Assert.Empty(vm.Profiles);
        Assert.False(vm.HasProfiles);
    }

    // Convention-discovered save dir: a uniquely-named folder under %LOCALAPPDATA% that
    // SaveGameManager.Discover finds without any PCGW/network involvement — deterministic.
    private string NewConventionSaveDir()
    {
        var name = $"lt-sav-{Guid.NewGuid():N}";
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public async Task Backup_Then_Restore_Roundtrips_Save_Files()
    {
        var saveDir = NewConventionSaveDir();
        try
        {
            var slot = Path.Combine(saveDir, "slot1.sav");
            File.WriteAllText(slot, "level-1");

            var gameName = Path.GetFileName(saveDir);   // Discover matches on the folder name
            var vm = NewVm(out _, dialogs: new ScriptedDialogs(null, confirm: true));
            vm.Load(AppId, gameName, _tmp);

            await vm.BackupSavesCommand.ExecuteAsync(null);
            var row = Assert.Single(vm.Backups);
            Assert.True(vm.HasBackups);

            File.WriteAllText(slot, "level-9-corrupted");
            await vm.RestoreBackupCommand.ExecuteAsync(row);

            Assert.Equal("level-1", File.ReadAllText(slot));
        }
        finally { Directory.Delete(saveDir, recursive: true); }
    }

    [Fact]
    public async Task Restore_DeclinedByDialog_Leaves_Files_Touched()
    {
        var saveDir = NewConventionSaveDir();
        try
        {
            var slot = Path.Combine(saveDir, "slot1.sav");
            File.WriteAllText(slot, "level-1");

            var gameName = Path.GetFileName(saveDir);
            var vm = NewVm(out _, dialogs: new ScriptedDialogs(null, confirm: false));
            vm.Load(AppId, gameName, _tmp);
            await vm.BackupSavesCommand.ExecuteAsync(null);
            var row = Assert.Single(vm.Backups);

            File.WriteAllText(slot, "changed");
            await vm.RestoreBackupCommand.ExecuteAsync(row);

            Assert.Equal("changed", File.ReadAllText(slot));   // confirm=false → nothing restored
        }
        finally { Directory.Delete(saveDir, recursive: true); }
    }

    [Fact]
    public async Task Diff_PopulatesDetails_ThenSnapshotClearsThem()
    {
        var install = Path.Combine(_tmp, "game");
        Directory.CreateDirectory(install);
        File.WriteAllText(Path.Combine(install, "a.bin"), "one");
        File.WriteAllText(Path.Combine(install, "b.bin"), "two");

        var vm = NewVm(out _);
        vm.Load(AppId, "Spacewar", install);

        await vm.DiffCommand.ExecuteAsync(null);               // no snapshot → takes baseline
        Assert.False(vm.HasDiffDetails);
        Assert.False(string.IsNullOrEmpty(vm.Status));         // "snapshot taken" message (localized)

        File.WriteAllText(Path.Combine(install, "a.bin"), "ONE-MODIFIED-LONGER");  // modified (size differs — no mtime flake)
        File.WriteAllText(Path.Combine(install, "c.bin"), "new");  // added
        File.Delete(Path.Combine(install, "b.bin"));               // removed

        await vm.DiffCommand.ExecuteAsync(null);

        Assert.True(vm.HasDiffDetails);
        Assert.Contains(vm.DiffDetails, d => d.Contains("a.bin"));
        Assert.Contains(vm.DiffDetails, d => d.Contains("b.bin"));
        Assert.Contains(vm.DiffDetails, d => d.Contains("c.bin"));
        Assert.Equal(3, vm.DiffDetails.Count);   // one row per changed file, no "more" tail
    }
}
