using LuaTools.Domain.Health;
using Xunit;

namespace LuaTools.Tests;

/// <summary>DEBT-001: the pure decision table behind the health dashboard.</summary>
public sealed class HealthSnapshotBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 2, 12, 0, 0, TimeSpan.Zero);

    private static HealthFacts Healthy() => new()
    {
        SteamValid = true,
        SteamPath = @"C:\Steam",
        SignedIn = false,
        Network = HealthNetworkState.Online,
        SelectedMode = UnlockerMode.Bst,
        SelectedModeName = "BST",
        ModeStatus = ModeStatus.UpToDate,
        ModeLatestVersion = "1.2.3",
        AppUpdateState = HealthUpdateCheckState.UpToDate,
        Plugin = new PluginStatus(true, true, true, "2.0.0", "2.0.0",
            UpdateAvailable: false, MillenniumPresent: true, Offline: false, Port8080Busy: false),
    };

    private static AppHealthSnapshot Build(HealthFacts facts) => HealthSnapshotBuilder.Build(facts, Now);

    [Fact]
    public void Healthy_System_Has_No_Attention_And_Suggests_Browsing()
    {
        var snapshot = Build(Healthy());

        Assert.Equal(HealthSeverity.Info, snapshot.OverallSeverity); // guest account is informational
        Assert.Equal(0, snapshot.AttentionCount);
        Assert.Equal("updates.none", snapshot.For(HealthSubsystem.Updates)?.Code);
        Assert.Equal("recommendation.browse-add", snapshot.Recommendation.Code);
        Assert.Equal("open-add", snapshot.Recommendation.ActionId);
    }

    [Fact]
    public void Missing_Steam_Is_Error_And_Wins_First_Setup_Recommendation()
    {
        var facts = Healthy() with { SteamValid = false, SteamPath = null };
        var snapshot = Build(facts);

        Assert.Equal(HealthSeverity.Error, snapshot.For(HealthSubsystem.Steam)?.Severity);
        Assert.Equal(HealthSeverity.Error, snapshot.OverallSeverity);
        Assert.Equal("recommendation.configure-steam", snapshot.Recommendation.Code);
        Assert.Equal("open-steam-settings", snapshot.Recommendation.ActionId);
    }

    [Fact]
    public void Partial_Plugin_Is_Error_But_Missing_Plugin_Is_Warning()
    {
        var missing = Build(Healthy() with
        {
            Plugin = new PluginStatus(false, false, false, null, null, false, false, false, false),
        });
        Assert.Equal(HealthSeverity.Warning, missing.For(HealthSubsystem.Plugin)?.Severity);
        Assert.Equal("plugin.not-installed", missing.For(HealthSubsystem.Plugin)?.Code);

        var partial = Build(Healthy() with
        {
            Plugin = new PluginStatus(true, false, false, "2.0.0", null, false, false, false, false),
        });
        Assert.Equal(HealthSeverity.Error, partial.For(HealthSubsystem.Plugin)?.Severity);
        Assert.Equal("plugin.partial", partial.For(HealthSubsystem.Plugin)?.Code);
        Assert.Equal("recommendation.repair-plugin", partial.Recommendation.Code);
    }

    [Fact]
    public void Mode_Update_Produces_Update_Row_And_Update_Recommendation()
    {
        var facts = Healthy() with
        {
            ModeStatus = ModeStatus.UpdateAvailable,
            ModeLatestVersion = "1.3.0",
        };
        var snapshot = Build(facts);

        Assert.Equal("mode.update-available", snapshot.For(HealthSubsystem.UnlockerMode)?.Code);
        Assert.Equal("updates.available", snapshot.For(HealthSubsystem.Updates)?.Code);
        Assert.Contains(snapshot.Updates, u => u.Component == "mode" && u.Code == "update.mode-available" && u.LatestVersion == "1.3.0");
        Assert.Equal("recommendation.update-mode", snapshot.Recommendation.Code);
    }

    [Fact]
    public void ActionRequired_Downloads_Beat_Recent_Failures()
    {
        var facts = Healthy() with
        {
            ActiveDownloads = 2,
            ActionRequiredDownloads = 1,
            RecentFailedDownloads = 3,
        };
        var snapshot = Build(facts);

        Assert.Equal("downloads.action-required", snapshot.For(HealthSubsystem.Downloads)?.Code);
        Assert.Equal("recommendation.resolve-downloads", snapshot.Recommendation.Code);
        Assert.Equal("open-downloads-action", snapshot.Recommendation.ActionId);
    }

    [Fact]
    public void Interrupted_Operations_Are_Errors_And_Outrank_Everything()
    {
        var operation = new HealthOperation(
            "op-1", HealthOperationFamily.Journal, "mode-install", "Install BST",
            "interrupted", 40, Now.AddMinutes(-10), Interrupted: true);
        var facts = Healthy() with
        {
            SteamValid = false,
            CorruptStores = 2,
            Operations = [operation],
        };
        var snapshot = Build(facts);

        Assert.Equal("operations.interrupted", snapshot.For(HealthSubsystem.Operations)?.Code);
        Assert.Equal(HealthSeverity.Error, snapshot.For(HealthSubsystem.Operations)?.Severity);
        Assert.Equal("recommendation.recover-operations", snapshot.Recommendation.Code);
        Assert.Equal("open-mode-recovery", snapshot.Recommendation.ActionId);
    }

    [Fact]
    public void Running_Journal_Operations_Are_Info_Not_Interrupted()
    {
        var operation = new HealthOperation(
            "op-live", HealthOperationFamily.Journal, "fix-apply", "Apply fix",
            "in-progress", 50, Now.AddMinutes(-1), Interrupted: false);
        var snapshot = Build(Healthy() with { Operations = [operation] });

        Assert.Equal("operations.running", snapshot.For(HealthSubsystem.Operations)?.Code);
        Assert.Equal(HealthSeverity.Info, snapshot.For(HealthSubsystem.Operations)?.Severity);
        Assert.Equal("recommendation.watch-operations", snapshot.Recommendation.Code);
    }

    [Fact]
    public void Store_Corruption_Is_Error_Legacy_Is_Only_Info()
    {
        var corrupt = Build(Healthy() with { CorruptStores = 1 });
        Assert.Equal(HealthSeverity.Error, corrupt.For(HealthSubsystem.DataStores)?.Severity);
        Assert.Equal("recommendation.repair-stores", corrupt.Recommendation.Code);

        var legacy = Build(Healthy() with { LegacyStores = 2 });
        Assert.Equal(HealthSeverity.Info, legacy.For(HealthSubsystem.DataStores)?.Severity);
        Assert.Equal("stores.legacy", legacy.For(HealthSubsystem.DataStores)?.Code);
    }

    [Fact]
    public void Staged_App_Update_Is_An_Available_Update_And_Restart_Recommendation()
    {
        var snapshot = Build(Healthy() with
        {
            AppUpdateState = HealthUpdateCheckState.Staged,
            AppUpdateVersion = "3.1.0",
        });

        Assert.Equal("updates.available", snapshot.For(HealthSubsystem.Updates)?.Code);
        Assert.Contains(snapshot.Updates, u => u.Component == "app" && u.Code == "update.app-staged" && u.LatestVersion == "3.1.0");
        Assert.Equal("recommendation.apply-app-update", snapshot.Recommendation.Code);
    }

    [Fact]
    public void Offline_Network_Is_Warning_And_Recommends_Restoring_Connectivity()
    {
        var snapshot = Build(Healthy() with { Network = HealthNetworkState.Offline });

        Assert.Equal(HealthSeverity.Warning, snapshot.For(HealthSubsystem.Network)?.Severity);
        Assert.Equal("recommendation.restore-network", snapshot.Recommendation.Code);
        Assert.Equal("none", snapshot.Recommendation.ActionId);
    }

    [Fact]
    public void Recent_Errors_Are_Newest_First_And_Capped()
    {
        var errors = Enumerable.Range(0, 8)
            .Select(i => new HealthEvent("test", $"e{i}", "m", Now.AddMinutes(i)))
            .ToList();
        var snapshot = Build(Healthy() with { RecentErrors = errors });

        Assert.Equal(5, snapshot.RecentErrors.Count);
        Assert.Equal("e7", snapshot.RecentErrors[0].Title);
        Assert.Equal("e3", snapshot.RecentErrors[^1].Title);
    }
}
