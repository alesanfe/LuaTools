using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Domain.Linux;

namespace LuaTools.Linux;

/// <summary>
/// Functional shell of the Linux host — drives the platform-neutral logic ported in ADR-0018
/// slices 1-3 with real filesystem IO. Deliberately thin: when the full UI lands, these operations
/// move behind the Application layer unchanged, because the pure cores already carry the risk.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private static readonly Regex KeyLine = new(
        """^\s*addappid\s*\(\s*(?<id>\d+)\s*,\s*1\s*,\s*"(?<key>[0-9a-fA-F]{64})"\s*\)""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCandidates))]
    private string _steamStatus = "Not scanned yet.";

    [ObservableProperty]
    private string _keySyncStatus = "Run a preview to see what would change.";

    [ObservableProperty]
    private string _slsStatus = "Not scanned yet.";

    [ObservableProperty]
    private bool _canApplyKeySync;

    public ObservableCollection<string> SteamCandidates { get; } = [];

    public bool ShowCandidates => SteamCandidates.Count > 0;

    private LinuxSteamLocation? _location;
    private DepotKeySyncPlan? _preview;

    public MainViewModel()
    {
        DetectSteam();
        ScanSlssteam();
    }

    [RelayCommand]
    private void DetectSteam()
    {
        _location = LinuxSteamLocator.Locate(
            Directory.Exists,
            Environment.GetEnvironmentVariable,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

        SteamCandidates.Clear();
        foreach (var tried in _location.CandidatesTried)
            SteamCandidates.Add(tried);

        SteamStatus = _location.Found
            ? $"Found ({_location.Flavor}): {_location.Root}"
            : "Steam not found in the standard locations. Candidates tried:";
    }

    [RelayCommand]
    private void PreviewKeySync()
    {
        _preview = ComputePlan(out string? error);
        if (_preview is null)
        {
            KeySyncStatus = error ?? "Unknown error.";
            CanApplyKeySync = false;
            return;
        }
        if (_preview.Error is not null)
        {
            KeySyncStatus = _preview.Error;
            CanApplyKeySync = false;
            return;
        }
        KeySyncStatus = _preview.Added == 0
            ? $"Nothing to add — {_preview.AlreadyPresent} key(s) already present."
            : $"Would add {_preview.Added} key(s); {_preview.AlreadyPresent} already present. Review with Apply.";
        CanApplyKeySync = _preview.Added > 0;
    }

    [RelayCommand]
    private void ApplyKeySync()
    {
        var plan = ComputePlan(out string? error);
        if (plan is null || plan.Error is not null)
        {
            KeySyncStatus = plan?.Error ?? error ?? "Unknown error.";
            return;
        }
        if (plan.ModifiedText is null || _location?.Root is not { } root)
        {
            KeySyncStatus = "Nothing to apply.";
            return;
        }
        if (IsSteamRunning())
        {
            // Steam rewrites config.vdf on exit — writing under it loses the merge silently.
            KeySyncStatus = "Close Steam before updating config.vdf, or Steam will overwrite the change.";
            return;
        }

        string configPath = Path.Combine(root, "config", "config.vdf");
        try
        {
            // byte-preserving timestamped backup, then write — same contract as the reference port
            string backup = configPath + ".luatools-backup-"
                + DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N")[..8];
            File.Copy(configPath, backup, overwrite: false);
            File.WriteAllBytes(configPath, Encoding.Latin1.GetBytes(plan.ModifiedText));
            KeySyncStatus = $"Added {plan.Added} key(s). Backup: {backup}";
            CanApplyKeySync = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            KeySyncStatus = "Write failed: " + ex.Message;
        }
    }

    private DepotKeySyncPlan? ComputePlan(out string? error)
    {
        error = null;
        if (_location?.Root is not { } root)
        {
            error = "Steam not found — run detection first.";
            return null;
        }
        try
        {
            var keys = ReadLuaKeys(root);
            if (keys.Count == 0)
            {
                error = "No depot keys found in config/stplug-in lua files.";
                return null;
            }
            string configPath = Path.Combine(root, "config", "config.vdf");
            if (!File.Exists(configPath))
            {
                error = "config/config.vdf was not found.";
                return null;
            }
            byte[] raw = File.ReadAllBytes(configPath);
            if (raw.Length > LinuxDepotKeySync.MaxConfigBytes)
            {
                error = "config.vdf exceeds the safe size limit.";
                return null;
            }
            return LinuxDepotKeySync.Plan(Encoding.Latin1.GetString(raw), keys);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            error = ex.Message;
            return null;
        }
    }

    /// <summary>Reads addappid(id, 1, "hexkey") entries from imported lua files — same extraction
    /// semantics as the reference implementation, including cross-file conflict detection.</summary>
    private static Dictionary<string, string> ReadLuaKeys(string steamRoot)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var folder = Path.Combine(steamRoot, "config", "stplug-in");
        if (!Directory.Exists(folder)) return result;
        foreach (var file in Directory.EnumerateFiles(folder, "*.lua"))
        {
            foreach (var line in File.ReadLines(file))
            {
                var found = KeyLine.Match(line);
                if (!found.Success) continue;
                string id = found.Groups["id"].Value;
                string key = found.Groups["key"].Value.ToLowerInvariant();
                if (result.TryGetValue(id, out var existing) && existing != key)
                    throw new InvalidDataException("Conflicting keys in lua files for depot " + id);
                result[id] = key;
            }
        }
        return result;
    }

    private static bool IsSteamRunning()
    {
        try
        {
            return Process.GetProcessesByName("steam").Length > 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false; // can't probe — don't block the user on a probe failure
        }
    }

    private void ScanSlssteam()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string xdgData = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } d
            ? d : Path.Combine(home, ".local", "share");
        string xdgConfig = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } c
            ? c : Path.Combine(home, ".config");

        bool soPresent = File.Exists(Path.Combine(xdgData, "SLSsteam", "SLSsteam.so"));
        string configPath = Path.Combine(xdgConfig, "SLSsteam", "config.yaml");
        bool configPresent = File.Exists(configPath);

        if (!soPresent)
        {
            SlsStatus = "SLSsteam library not found — install SLSsteam or slsteam-moon first.";
            return;
        }
        if (!configPresent)
        {
            SlsStatus = "SLSsteam installed but no config.yaml yet.";
            return;
        }
        try
        {
            var entries = LinuxSlssteamConfig.Entries(File.ReadAllText(configPath));
            SlsStatus = $"SLSsteam present — {entries.Count} app(s) licensed via AdditionalApps.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SlsStatus = "Config unreadable: " + ex.Message;
        }
    }
}
