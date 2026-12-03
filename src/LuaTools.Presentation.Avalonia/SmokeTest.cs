using System.Text;
using LuaTools.Domain.Linux;

namespace LuaTools.Linux;

/// <summary>
/// Headless end-to-end verification of the Linux integration logic against a FABRICATED Steam
/// tree — no real Steam, no display needed. This is how the port gets validated in WSL/CI: the
/// only step genuinely requiring real Steam is "does the client pick it up", everything before
/// that is filesystem semantics this exercises for real on a Linux filesystem.
/// </summary>
/// <remarks>
/// Usage: <c>LuaTools --smoke [fixture-root]</c>. Without a root, one is created under a temp
/// dir and cleaned up. Exit code 0 = every stage passed; 1 = a stage failed (details on stdout).
/// The stages mirror the ADR-0018 parity matrix rows that are filesystem-verifiable.
/// </remarks>
public static class SmokeTest
{
    private const string Key64 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    public static int Run(string? fixtureRoot)
    {
        bool own = fixtureRoot is null;
        string root = fixtureRoot ?? Path.Combine(Path.GetTempPath(), "luatools-smoke-" + Guid.NewGuid().ToString("N")[..8]);
        int failures = 0;
        try
        {
            string steam = StageFabricate(root);
            failures += Check("locator finds fabricated native root", LocatorFinds(steam));
            failures += Check("depot key sync preview then apply round-trips", KeySyncRoundTrips(steam));
            failures += Check("slssteam entries add/remove surgically", SlssteamRoundTrips(root));
            failures += Check("watchdog never restart-loops an unshimmable steam", WatchdogDecisions());
            failures += Check("journal validator protects user data", JournalGuards());
        }
        finally
        {
            if (own)
            {
                try { Directory.Delete(root, recursive: true); } catch { /* best effort cleanup */ }
            }
        }
        Console.WriteLine(failures == 0 ? "SMOKE OK — all stages passed" : $"SMOKE FAILED — {failures} stage(s)");
        return failures == 0 ? 0 : 1;
    }

    /// <summary>Builds the fake universe: native Steam layout markers, config.vdf with a depots
    /// block, one lua with a depot key, and an SLSsteam config tree.</summary>
    private static string StageFabricate(string root)
    {
        string steam = Path.Combine(root, ".local", "share", "Steam");
        Directory.CreateDirectory(Path.Combine(steam, "steamapps"));
        Directory.CreateDirectory(Path.Combine(steam, "config", "stplug-in"));
        File.WriteAllText(Path.Combine(steam, "config", "config.vdf"),
            "\"InstallConfigStore\"\n{\n\t\"Software\"\n\t{\n\t\t\"depots\"\n\t\t{\n\t\t}\n\t}\n}\n");
        File.WriteAllText(Path.Combine(steam, "config", "stplug-in", "480.lua"),
            $"addappid(480)\naddappid(123456, 1, \"{Key64}\")\n");

        string sls = Path.Combine(root, ".config", "SLSsteam");
        Directory.CreateDirectory(sls);
        File.WriteAllText(Path.Combine(sls, "config.yaml"), LinuxSlssteamConfig.BuildTemplate([]));
        Console.WriteLine($"fabricated fixture at {root}");
        return steam;
    }

    private static bool LocatorFinds(string steam)
    {
        // the locator probes candidates derived from HOME — point the seam at the fixture
        string home = Path.GetFullPath(Path.Combine(steam, "..", "..", "..")); // Steam is 3 deep: home/.local/share/Steam
        var result = LinuxSteamLocator.Locate(Directory.Exists, _ => null, home); // null env seam: host XDG vars must not leak into the fixture
        if (!result.Found || result.Root is null) return false;
        return Path.GetFullPath(result.Root) == Path.GetFullPath(steam)
            && result.Flavor == LinuxSteamFlavor.Native;
    }

    private static bool KeySyncRoundTrips(string steam)
    {
        string configPath = Path.Combine(steam, "config", "config.vdf");
        var keys = new Dictionary<string, string> { ["123456"] = Key64 };

        var preview = LinuxDepotKeySync.Plan(ReadLatin1(configPath), keys);
        if (!preview.Success || preview.Added != 1 || preview.ModifiedText is null) return false;

        // apply, then re-plan: the second plan must be a clean no-op — idempotence over real bytes
        File.WriteAllBytes(configPath, Encoding.Latin1.GetBytes(preview.ModifiedText));
        var after = LinuxDepotKeySync.Plan(ReadLatin1(configPath), keys);
        return after.Success && after.Added == 0 && after.AlreadyPresent == 1 && after.ModifiedText is null;
    }

    private static bool SlssteamRoundTrips(string root)
    {
        string path = Path.Combine(root, ".config", "SLSsteam", "config.yaml");
        string text = File.ReadAllText(path);

        string? added = LinuxSlssteamConfig.AddEntry(text, 480);
        if (added is null || !LinuxSlssteamConfig.HasApp(added, 480)) return false;

        File.WriteAllText(path, added);
        string reloaded = File.ReadAllText(path); // through real bytes, not the in-memory copy
        if (!LinuxSlssteamConfig.HasApp(reloaded, 480)) return false;

        string? removed = LinuxSlssteamConfig.RemoveEntry(reloaded, 480);
        return removed is not null && !LinuxSlssteamConfig.HasApp(removed, 480);
    }

    private static bool WatchdogDecisions()
    {
        // simulate two hours of unshimmable Steam in 4s ticks: restarts must be rare, never a loop
        var t = DateTimeOffset.UtcNow;
        DateTimeOffset? since = null, lastRestart = null;
        int restarts = 0;
        for (int tick = 0; tick < 1800; tick++) // 2h at 4s/tick
        {
            var (action, newSince) = LinuxShimWatchdog.Decide(t, steamRunning: true, shimLoaded: false, since, lastRestart);
            since = newSince;
            if (action == ShimWatchdogAction.RestartSteam) { restarts++; lastRestart = t; }
            t = t.AddSeconds(4);
        }
        // expected: first after 8s settle, then one per 2min cooldown ≈ 60/h → about 60-61 in 2h.
        // the anti-loop property being verified: bounded, NOT one-per-tick (1800).
        return restarts is > 0 and <= 62;
    }

    private static bool JournalGuards()
    {
        var journal = new Domain.FixJournal
        {
            AppId = 480,
            FixId = "smoke",
            AppliedAt = "2026-01-01T00:00:00Z",
            Files =
            [
                new Domain.FixJournalEntry
                {
                    RelativePath = "bin/game.dll", Action = "modified",
                    BackupPath = "smoke/bin/game.dll.bak",
                    HashBefore = "aa", HashAfter = "bb",
                },
            ],
        };
        // user changed the file after the fix — revert must refuse
        var (plan, _) = FixJournalValidator.PlanRevert(journal, _ => true, _ => "cc-useredit", _ => "aa");
        return plan is null;
    }

    private static string ReadLatin1(string path) => Encoding.Latin1.GetString(File.ReadAllBytes(path));

    private static int Check(string name, bool ok)
    {
        Console.WriteLine((ok ? "  PASS " : "  FAIL ") + name);
        return ok ? 0 : 1;
    }
}
