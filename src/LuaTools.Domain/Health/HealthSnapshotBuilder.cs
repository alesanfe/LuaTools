using System.Globalization;

namespace LuaTools.Domain.Health;

/// <summary>
/// DEBT-001: the one decision table that reduces raw facts to subsystem health, update rows,
/// and the next recommended action. Every state transition is deterministic and unit-testable;
/// no probe, probe ordering, or UI concern lives here.
/// </summary>
public static class HealthSnapshotBuilder
{
    private const string AppNotChecked = "update.app-not-checked";
    private const string PluginNotInstalled = "update.plugin-not-installed";
    private const string ModeNone = "update.mode-none";
    private const string ModeCustom = "update.mode-custom";

    public static AppHealthSnapshot Build(HealthFacts facts, DateTimeOffset capturedAt)
    {
        var operations = facts.Operations
            .OrderByDescending(o => o.Interrupted)
            .ThenBy(o => o.StartedAt)
            .Take(10)
            .ToList();
        var errors = facts.RecentErrors
            .OrderByDescending(e => e.At)
            .Take(5)
            .ToList();
        var updates = BuildUpdates(facts);
        SubsystemHealth[] subsystems =
        [
            Steam(facts),
            Network(facts),
            Account(facts),
            Mode(facts),
            Plugin(facts),
            Downloads(facts),
            Operations(operations),
            Stores(facts),
            Updates(updates),
        ];
        var overall = subsystems
            .OrderByDescending(s => Rank(s.Severity))
            .Select(s => s.Severity)
            .FirstOrDefault(HealthSeverity.Unknown);
        var recommendation = Recommend(facts, operations);
        return new AppHealthSnapshot(capturedAt, subsystems, operations, errors, updates, recommendation, overall);
    }

    private static SubsystemHealth Steam(HealthFacts facts) => facts.SteamValid
        ? new(HealthSubsystem.Steam, HealthSeverity.Ok, "steam.detected", Fact(("path", facts.SteamPath)))
        : new(HealthSubsystem.Steam, HealthSeverity.Error, "steam.not-found");

    private static SubsystemHealth Network(HealthFacts facts) => facts.Network switch
    {
        HealthNetworkState.Online => new(HealthSubsystem.Network, HealthSeverity.Ok, "network.online"),
        HealthNetworkState.BackendUnavailable => new(HealthSubsystem.Network, HealthSeverity.Warning, "network.backend-unavailable"),
        HealthNetworkState.Offline => new(HealthSubsystem.Network, HealthSeverity.Warning, "network.offline"),
        _ => new(HealthSubsystem.Network, HealthSeverity.Unknown, "network.unknown"),
    };

    private static SubsystemHealth Account(HealthFacts facts) => facts.SignedIn
        ? new(HealthSubsystem.Account, HealthSeverity.Ok, "account.signed-in", Fact(("name", facts.AccountDisplayName)))
        : new(HealthSubsystem.Account, HealthSeverity.Info, "account.guest");

    private static SubsystemHealth Mode(HealthFacts facts)
    {
        var factValues = Fact(("name", facts.SelectedModeName), ("latest", facts.ModeLatestVersion));
        if (facts.SelectedMode is null)
            return new(HealthSubsystem.UnlockerMode, HealthSeverity.Warning, "mode.none", factValues);
        if (facts.SelectedMode is UnlockerMode.Custom || facts.ModeStatus is ModeStatus.UserManaged)
            return new(HealthSubsystem.UnlockerMode, HealthSeverity.Ok, "mode.custom", factValues);
        return facts.ModeStatus switch
        {
            ModeStatus.UpToDate => new(HealthSubsystem.UnlockerMode, HealthSeverity.Ok, "mode.up-to-date", factValues),
            ModeStatus.UpdateAvailable => new(HealthSubsystem.UnlockerMode, HealthSeverity.Warning, "mode.update-available", factValues),
            ModeStatus.NotInstalled => new(HealthSubsystem.UnlockerMode, HealthSeverity.Error, "mode.not-installed", factValues),
            ModeStatus.Incompatible => new(HealthSubsystem.UnlockerMode, HealthSeverity.Warning, "mode.incompatible", factValues),
            _ => new(HealthSubsystem.UnlockerMode, HealthSeverity.Unknown, "mode.unknown", factValues),
        };
    }

    private static SubsystemHealth Plugin(HealthFacts facts)
    {
        if (facts.Plugin is not { } plugin)
            return new(HealthSubsystem.Plugin, HealthSeverity.Unknown, "plugin.unknown");
        var factValues = Fact(("installed", plugin.InstalledTag), ("latest", plugin.LatestTag));
        if (!plugin.FrontendInstalled && !plugin.DllInstalled)
            return new(HealthSubsystem.Plugin, HealthSeverity.Warning, "plugin.not-installed", factValues);
        if (!plugin.FrontendInstalled || !plugin.DllInstalled)
            return new(HealthSubsystem.Plugin, HealthSeverity.Error, "plugin.partial", factValues);
        if (plugin.Port8080Busy)
            return new(HealthSubsystem.Plugin, HealthSeverity.Warning, "plugin.port-busy", factValues);
        if (plugin.UpdateAvailable)
            return new(HealthSubsystem.Plugin, HealthSeverity.Warning, "plugin.update-available", factValues);
        if (plugin.Offline)
            return new(HealthSubsystem.Plugin, HealthSeverity.Info, "plugin.installed-offline", factValues);
        return new(HealthSubsystem.Plugin, HealthSeverity.Ok, "plugin.installed", factValues);
    }

    private static SubsystemHealth Downloads(HealthFacts facts)
    {
        var factValues = Fact(
            ("active", Count(facts.ActiveDownloads)),
            ("actionRequired", Count(facts.ActionRequiredDownloads)),
            ("failed", Count(facts.RecentFailedDownloads)));
        if (facts.ActionRequiredDownloads > 0)
            return new(HealthSubsystem.Downloads, HealthSeverity.Warning, "downloads.action-required", factValues);
        if (facts.RecentFailedDownloads > 0)
            return new(HealthSubsystem.Downloads, HealthSeverity.Warning, "downloads.failed-recently", factValues);
        if (facts.ActiveDownloads > 0)
            return new(HealthSubsystem.Downloads, HealthSeverity.Info, "downloads.active", factValues);
        return new(HealthSubsystem.Downloads, HealthSeverity.Ok, "downloads.idle", factValues);
    }

    private static SubsystemHealth Operations(IReadOnlyList<HealthOperation> operations)
    {
        int interrupted = operations.Count(o => o.Interrupted);
        int running = operations.Count(o => o.Family is HealthOperationFamily.Journal && !o.Interrupted);
        var factValues = Fact(("interrupted", Count(interrupted)), ("active", Count(running)));
        if (interrupted > 0)
            return new(HealthSubsystem.Operations, HealthSeverity.Error, "operations.interrupted", factValues);
        if (running > 0)
            return new(HealthSubsystem.Operations, HealthSeverity.Info, "operations.running", factValues);
        return new(HealthSubsystem.Operations, HealthSeverity.Ok, "operations.idle", factValues);
    }

    private static SubsystemHealth Stores(HealthFacts facts)
    {
        var factValues = Fact(
            ("corrupt", Count(facts.CorruptStores)),
            ("tooNew", Count(facts.TooNewStores)),
            ("legacy", Count(facts.LegacyStores)));
        if (facts.CorruptStores > 0)
            return new(HealthSubsystem.DataStores, HealthSeverity.Error, "stores.corrupt", factValues);
        if (facts.TooNewStores > 0)
            return new(HealthSubsystem.DataStores, HealthSeverity.Warning, "stores.too-new", factValues);
        if (facts.LegacyStores > 0)
            return new(HealthSubsystem.DataStores, HealthSeverity.Info, "stores.legacy", factValues);
        return new(HealthSubsystem.DataStores, HealthSeverity.Ok, "stores.ok", factValues);
    }

    private static SubsystemHealth Updates(IReadOnlyList<HealthUpdate> rows)
    {
        int available = rows.Count(r => r.Code is "update.app-staged" or "update.plugin-available"
            or "update.mode-available" or "update.mode-incompatible");
        var factValues = Fact(("count", Count(available)));
        var relevant = rows.Where(r => r.Code is not AppNotChecked and not "update.app-unmanaged"
            and not PluginNotInstalled and not ModeNone and not ModeCustom).ToList();
        if (available > 0)
            return new(HealthSubsystem.Updates, HealthSeverity.Warning, "updates.available", factValues);
        if (relevant.Count > 0 && relevant.All(r => r.Severity is HealthSeverity.Ok))
            return new(HealthSubsystem.Updates, HealthSeverity.Ok, "updates.none", factValues);
        return new(HealthSubsystem.Updates, HealthSeverity.Unknown, "updates.unknown", factValues);
    }

    private static IReadOnlyList<HealthUpdate> BuildUpdates(HealthFacts facts)
    {
        var rows = new List<HealthUpdate>
        {
            facts.AppUpdateState switch
            {
                HealthUpdateCheckState.Staged => new("app", HealthSeverity.Info, "update.app-staged", null, facts.AppUpdateVersion),
                HealthUpdateCheckState.UpToDate => new("app", HealthSeverity.Ok, "update.app-up-to-date", null, null),
                HealthUpdateCheckState.Unmanaged => new("app", HealthSeverity.Unknown, "update.app-unmanaged", null, null),
                HealthUpdateCheckState.Failed => new("app", HealthSeverity.Unknown, "update.app-check-failed", null, null),
                _ => new("app", HealthSeverity.Unknown, AppNotChecked, null, null),
            },
        };

        if (facts.Plugin is not { } plugin)
        {
            rows.Add(new("plugin", HealthSeverity.Unknown, "update.plugin-unknown", null, null));
        }
        else if (!plugin.FrontendInstalled && !plugin.DllInstalled)
        {
            rows.Add(new("plugin", HealthSeverity.Info, PluginNotInstalled, plugin.InstalledTag, plugin.LatestTag));
        }
        else if (plugin.UpdateAvailable)
        {
            rows.Add(new("plugin", HealthSeverity.Warning, "update.plugin-available", plugin.InstalledTag, plugin.LatestTag));
        }
        else if (plugin.Offline)
        {
            rows.Add(new("plugin", HealthSeverity.Unknown, "update.plugin-unknown", plugin.InstalledTag, plugin.LatestTag));
        }
        else
        {
            rows.Add(new("plugin", HealthSeverity.Ok, "update.plugin-up-to-date", plugin.InstalledTag, plugin.LatestTag));
        }

        if (facts.SelectedMode is null)
        {
            rows.Add(new("mode", HealthSeverity.Info, ModeNone, null, null));
        }
        else if (facts.SelectedMode is UnlockerMode.Custom || facts.ModeStatus is ModeStatus.UserManaged)
        {
            rows.Add(new("mode", HealthSeverity.Ok, ModeCustom, null, null));
        }
        else
        {
            rows.Add(facts.ModeStatus switch
            {
                ModeStatus.UpdateAvailable => new("mode", HealthSeverity.Warning, "update.mode-available", facts.SelectedModeName, facts.ModeLatestVersion),
                ModeStatus.Incompatible => new("mode", HealthSeverity.Warning, "update.mode-incompatible", facts.SelectedModeName, facts.ModeLatestVersion),
                ModeStatus.UpToDate => new("mode", HealthSeverity.Ok, "update.mode-up-to-date", facts.SelectedModeName, facts.ModeLatestVersion),
                ModeStatus.NotInstalled => new("mode", HealthSeverity.Error, "update.mode-not-installed", facts.SelectedModeName, facts.ModeLatestVersion),
                _ => new("mode", HealthSeverity.Unknown, "update.mode-unknown", facts.SelectedModeName, facts.ModeLatestVersion),
            });
        }
        return rows;
    }

    private static HealthRecommendation Recommend(HealthFacts facts, IReadOnlyList<HealthOperation> operations)
    {
        int interrupted = operations.Count(o => o.Interrupted);
        if (interrupted > 0)
            return new("recommendation.recover-operations", HealthSubsystem.Operations, HealthSeverity.Error,
                "open-mode-recovery", Fact(("count", Count(interrupted))));
        if (!facts.SteamValid)
            return new("recommendation.configure-steam", HealthSubsystem.Steam, HealthSeverity.Error, "open-steam-settings");
        if (facts.CorruptStores > 0)
            return new("recommendation.repair-stores", HealthSubsystem.DataStores, HealthSeverity.Error,
                "open-store-settings", Fact(("count", Count(facts.CorruptStores))));
        if (facts.ActionRequiredDownloads > 0)
            return new("recommendation.resolve-downloads", HealthSubsystem.Downloads, HealthSeverity.Warning,
                "open-downloads-action", Fact(("count", Count(facts.ActionRequiredDownloads))));
        if (facts.RecentFailedDownloads > 0)
            return new("recommendation.review-downloads", HealthSubsystem.Downloads, HealthSeverity.Warning,
                "open-downloads-failed", Fact(("count", Count(facts.RecentFailedDownloads))));
        if (facts.Network is HealthNetworkState.Offline or HealthNetworkState.BackendUnavailable)
            return new("recommendation.restore-network", HealthSubsystem.Network, HealthSeverity.Warning, "none");
        if (facts.ModeStatus is ModeStatus.NotInstalled)
            return new("recommendation.repair-mode", HealthSubsystem.UnlockerMode, HealthSeverity.Error, "open-mode");
        if (facts.SelectedMode is null)
            return new("recommendation.choose-mode", HealthSubsystem.UnlockerMode, HealthSeverity.Warning, "open-mode");
        if (facts.Plugin is { FrontendInstalled: false, DllInstalled: true } or { FrontendInstalled: true, DllInstalled: false })
            return new("recommendation.repair-plugin", HealthSubsystem.Plugin, HealthSeverity.Error, "open-plugin");
        if (facts.Plugin is { FrontendInstalled: false, DllInstalled: false })
            return new("recommendation.install-plugin", HealthSubsystem.Plugin, HealthSeverity.Warning, "open-plugin");
        if (facts.Plugin is { Port8080Busy: true })
            return new("recommendation.review-plugin-port", HealthSubsystem.Plugin, HealthSeverity.Warning, "open-plugin");
        if (facts.Plugin is { UpdateAvailable: true })
            return new("recommendation.update-plugin", HealthSubsystem.Plugin, HealthSeverity.Warning, "open-plugin");
        if (facts.ModeStatus is ModeStatus.UpdateAvailable or ModeStatus.Incompatible)
            return new("recommendation.update-mode", HealthSubsystem.UnlockerMode, HealthSeverity.Warning, "open-mode");
        if (facts.AppUpdateState is HealthUpdateCheckState.Staged)
            return new("recommendation.apply-app-update", HealthSubsystem.Updates, HealthSeverity.Info, "none",
                Fact(("version", facts.AppUpdateVersion)));
        if (operations.Count > 0)
            return new("recommendation.watch-operations", HealthSubsystem.Operations, HealthSeverity.Info, "open-downloads-active",
                Fact(("count", Count(operations.Count))));
        return new("recommendation.browse-add", HealthSubsystem.Updates, HealthSeverity.Info, "open-add");
    }

    private static int Rank(HealthSeverity severity) => severity switch
    {
        HealthSeverity.Ok => 0,
        HealthSeverity.Info => 1,
        HealthSeverity.Unknown => 2,
        HealthSeverity.Warning => 3,
        HealthSeverity.Error => 4,
        _ => 2,
    };

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static IReadOnlyDictionary<string, string>? Fact(params (string Key, string? Value)[] entries)
    {
        var map = entries
            .Where(e => !string.IsNullOrWhiteSpace(e.Value))
            .ToDictionary(e => e.Key, e => e.Value!, StringComparer.Ordinal);
        return map.Count == 0 ? null : map;
    }
}
