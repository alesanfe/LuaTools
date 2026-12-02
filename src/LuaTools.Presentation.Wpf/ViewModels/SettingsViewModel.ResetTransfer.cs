using System.Globalization;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Domain.Health;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using Microsoft.Win32;

namespace LuaTools.Presentation.ViewModels;

public partial class SettingsViewModel : ObservableObject {
    // ── Reset preferences (SET-004) ─────────────────────────────────
    [ObservableProperty] private string? _resetPrefsStatus;

    /// <summary>Restore default preferences. Setup values (Steam path, mode, language, API keys)
    /// are intentionally kept — losing them would break the install, and the confirm text says so.</summary>
    [RelayCommand]
    private async Task ResetPreferencesAsync()
    {
        if (!await _dialogs.ConfirmAsync(
                Resources.Strings.Settings_ResetPrefs,
                Resources.Strings.Settings_ResetPrefs_Confirm,
                Resources.Strings.Dialog_Yes, Resources.Strings.Dialog_No,
                isDestructive: true))
            return;
        _settings.ResetPreferences();
        // Push the defaults through the property setters so side effects run: StartWithWindows=false
        // unregisters the Run key; MinimizeToTray=false restores a tray-hidden window.
        AutoUpdateApps = _settings.AutoUpdateApps;
        FastFetch = _settings.FastFetch;
        UseSteamKitDepots = _settings.UseSteamKitDepots;
        DonateKeys = _settings.DonateKeys;
        MinimizeToTray = _settings.MinimizeToTray;
        StartWithWindows = _settings.StartWithWindows;
        SelectedDnsMode = DnsModeOptions[0];
        ResetPrefsStatus = Resources.Strings.Settings_ResetPrefs_Done;
    }

    // ── SET-006: settings export / import (secrets never travel) ─────
    [ObservableProperty] private string? _transferStatus;

    [RelayCommand]
    private void ExportSettings()
    {
        var savePath = _dialogs.PickSaveFile(Resources.Strings.Settings_Export,
            "JSON (*.json)|*.json", $"luatools-settings-{_clock.Now:yyyyMMdd}.json");
        if (savePath is null) return;
        try
        {
            _fs.WriteAllText(savePath, _settings.ExportJson());
            TransferStatus = string.Format(Resources.Strings.Settings_Export_Done, savePath);
        }
        catch (Exception ex)
        {
            TransferStatus = ex.Message;
        }
    }

    [RelayCommand]
    private async Task ImportSettingsAsync()
    {
        var openPath = _dialogs.PickOpenFile(Resources.Strings.Settings_Import, "JSON (*.json)|*.json");
        if (openPath is null) return;
        string json;
        try { json = await _fs.ReadAllTextAsync(openPath); }
        catch (Exception ex) { TransferStatus = ex.Message; return; }
        if (!SettingsService.TryParseImport(json, out var parsed, out var applied, out _) || parsed is null)
        {
            TransferStatus = Resources.Strings.Settings_Import_Invalid;
            return;
        }
        // Preview before applying — the confirm text is explicit that keys are NOT imported.
        if (!await _dialogs.ConfirmAsync(
                Resources.Strings.Settings_Import,
                string.Format(CultureInfo.CurrentCulture, Resources.Strings.Settings_Import_Confirm, applied.Count),
                Resources.Strings.Dialog_Yes, Resources.Strings.Dialog_No,
                isDestructive: true))
            return;
        _settings.ApplyImport(parsed);
        // Push imported values through the property setters (same reason as ResetPreferences):
        // side effects like the Run-key registration and Steam-path refresh must see them.
        AutoUpdateApps = _settings.AutoUpdateApps;
        FastFetch = _settings.FastFetch;
        UseSteamKitDepots = _settings.UseSteamKitDepots;
        DonateKeys = _settings.DonateKeys;
        MinimizeToTray = _settings.MinimizeToTray;
        StartWithWindows = _settings.StartWithWindows;
        SelectedDnsMode = DnsModeOptions.FirstOrDefault(o => string.Equals(o.Tag, _settings.DnsMode)) ?? DnsModeOptions[0];
        RefreshSteam();
        TransferStatus = Resources.Strings.Settings_Import_Done;
    }

    /// <summary>"4/10 today". Appends "· expires yyyy-MM-dd" when the key has an expiry.</summary>
    private static string FormatHubcapStats(HubcapStats stats)
    {
        string usage = string.Format(CultureInfo.CurrentCulture, Resources.Strings.Settings_HubcapKeyOk, stats.DailyUsage, stats.DailyLimit);
        if (DateTimeOffset.TryParse(stats.ApiKeyExpiresAt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var expiry))
            return string.Format(CultureInfo.CurrentCulture, Resources.Strings.Settings_HubcapKeyOkExpiry, stats.DailyUsage, stats.DailyLimit,
                expiry.ToString("yyyy-MM-dd", CultureInfo.CurrentCulture));
        return usage;
    }
}
