using System.IO;
using LuaTools.Domain.Downloads;

namespace LuaTools.Infrastructure.Downloads;

/// <summary>
/// LT-QUEUE-001: how many items the pump may hold in <see cref="DownloadStatus.Downloading"/>
/// at once — a global cap, a per-<see cref="DownloadKind"/> cap (the provider axis: Steam depots
/// vs API manifests vs tool fetches), a per-drive cap (two depot runs on the same disk only
/// fight each other), and a per-source cap (the host axis: each <see cref="DownloadJob.Source"/>
/// names one backend family — "lua.tools", "hubcap", "depot" — so a source cap is a host cap
/// without the queue needing to know URLs).
/// </summary>
/// <remarks>
/// A cap of 0 means unlimited on that axis. The defaults preserve the historical behavior —
/// unbounded downloads — except <see cref="DownloadKind.Depot"/>, which defaults to 1 because
/// <see cref="DepotDownloaderService"/> serializes depot runs internally anyway: a second depot
/// item claiming "Downloading" while parked on that gate was a lie the UI now tells correctly
/// as Queued. The policy is re-read every pump cycle, so a settings change applies live.
/// </remarks>
public sealed record QueueConcurrencyPolicy(
    int GlobalMax,
    int DepotMax,
    int PerDriveMax,
    int PerHostMax = 0)
{
    /// <summary>Everything admits — the pre-LT-QUEUE-001 behavior, used when no policy is wired.</summary>
    public static QueueConcurrencyPolicy Unlimited { get; } = new(0, 0, 0, 0);

    public static QueueConcurrencyPolicy FromSettings(SettingsService s) => new(
        GlobalMax: Math.Max(0, s.MaxConcurrentDownloads),
        DepotMax: Math.Max(0, s.MaxConcurrentDepotDownloads),
        PerDriveMax: Math.Max(0, s.MaxConcurrentPerDrive),
        PerHostMax: Math.Max(0, s.MaxConcurrentPerHost));

    /// <summary>
    /// May <paramref name="candidate"/> start given the items already downloading? Dispatcher's
    /// snapshot — callers append each admitted item to <paramref name="inFlight"/> so starts
    /// decided in the same pump cycle count against each other.
    /// </summary>
    public bool Admits(DownloadItem candidate, IReadOnlyList<DownloadItem> inFlight)
    {
        if (GlobalMax > 0 && inFlight.Count >= GlobalMax) return false;

        if (DepotMax > 0 && candidate.Job.Kind == DownloadKind.Depot
            && inFlight.Count(i => i.Job.Kind == DownloadKind.Depot) >= DepotMax)
            return false;

        if (PerDriveMax > 0 && DriveOf(candidate.Job.OutputPath) is { } drive
            && inFlight.Count(i => string.Equals(DriveOf(i.Job.OutputPath), drive,
                StringComparison.OrdinalIgnoreCase)) >= PerDriveMax)
            return false;

        if (PerHostMax > 0 && !string.IsNullOrEmpty(candidate.Job.Source)
            && inFlight.Count(i => string.Equals(i.Job.Source, candidate.Job.Source,
                StringComparison.OrdinalIgnoreCase)) >= PerHostMax)
            return false;

        return true;
    }

    private static string? DriveOf(string? path)
    {
        if (path is null) return null;
        try { return Path.GetPathRoot(Path.GetFullPath(path)); }
        catch { return null; } // a bogus path just doesn't participate in the drive axis
    }
}
