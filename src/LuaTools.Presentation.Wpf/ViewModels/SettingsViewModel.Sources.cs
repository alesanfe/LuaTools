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
    // ── Discord bot code sign-in ────────────────────────────────────

    /// <summary>The 6-char code the user typed from the Discord <c>/login</c> DM.</summary>
    [ObservableProperty] private string _codeInput = "";

    /// <summary>True while redeeming. Disables the Redeem button via <see cref="CanRedeemCode"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRedeemCode))]
    private bool _isRedeemingCode;

    /// <summary>Error shown under the code box (expired/invalid/server). Null = hidden.</summary>
    [ObservableProperty] private string? _codeError;

    public bool CanRedeemCode => !IsRedeemingCode;

    /// <summary>Redeem the Discord bot code for a session (no browser needed).</summary>
    [RelayCommand(CanExecute = nameof(IsNetworkAvailable))]
    private async Task SignInWithCodeAsync()
    {
        string code = CodeInput.Trim();
        if (code.Length != 6) return;

        IsRedeemingCode = true;
        CodeError = null;
        try
        {
            await _auth.SignInWithCodeAsync(code);
            CodeInput = "";
        }
        catch (Exception ex)
        {
            CodeError = ex.Message;
        }
        finally
        {
            IsRedeemingCode = false;
        }
    }

    [RelayCommand]
    private void OverrideSteamFolder()
    {
        var folder = _dialogs.PickFolder(Resources.Strings.Settings_ChooseSteamFolder,
            _steam.EffectivePath ?? "");
        if (folder is not null)
        {
            _settings.SteamPathOverride = folder;
            RefreshSteam();
        }
    }

    [RelayCommand]
    private void ClearSteamOverride()
    {
        _settings.SteamPathOverride = null;
        RefreshSteam();
    }

    [RelayCommand]
    private void OpenSteamFolder()
    {
        string? path = _steam.EffectivePath;
        if (path is not null && _fs.DirectoryExists(path))
            SteamService.ShowInExplorer(path);
    }

    [RelayCommand]
    private void OpenWebsite() =>
        SteamService.OpenUrl(AppConfig.ApiBaseUrl);

    [RelayCommand]
    private void OpenHubcap() =>
        SteamService.OpenUrl(AppConfig.HubcapBaseUrl);

    [RelayCommand]
    private void SignOut() => _auth.SignOut();

    // ── Manifest source packs ────────────────────────────────────────
    /// <summary>One pack with its on/off switch. Off removes every source the pack declares from
    /// the fetch chain without touching the JSON — the built-in pack has no file to switch off,
    /// so its switch renders disabled.</summary>
    public sealed class SourcePackRow : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
    {
        private readonly Action<string, bool> _changed;
        private bool _isEnabled;

        public SourcePackRow(string fileName, string displayName, string detail,
            bool canToggle, bool isEnabled, Action<string, bool> changed)
        {
            FileName = fileName;
            DisplayName = displayName;
            Detail = detail;
            CanToggle = canToggle;
            _isEnabled = isEnabled;
            _changed = changed;
        }

        public string FileName { get; }
        public string DisplayName { get; }
        public string Detail { get; }
        /// <summary>Pack + detail for the row label: "SteamTools Hub mirrors — 6 sources".</summary>
        public string Label => $"{DisplayName} — {Detail}";
        /// <summary>False for the built-in pack: there is no file to delete, so it cannot be off.</summary>
        public bool CanToggle { get; }

        public bool IsEnabled
        {
            get => _isEnabled;
            set { if (SetProperty(ref _isEnabled, value)) _changed(FileName, value); }
        }
    }

    /// <summary>One API-key slot a loaded source pack declares via its auth.keyId block —
    /// the UI write path for <see cref="SettingsService.SetProviderKey"/> that keyed packs
    /// never had (the read side already worked through IProviderSecrets.KeyFor).</summary>
    public sealed partial class ProviderKeyRow : ObservableObject
    {
        private readonly Action<string?> _persist;
        private readonly Func<bool> _isSet;

        public ProviderKeyRow(string keyId, Action<string?> persist, Func<bool> isSet)
        {
            KeyId = keyId;
            _persist = persist;
            _isSet = isSet;
        }

        /// <summary>The credential slot name the pack's auth block declares ("depotbox", …).</summary>
        public string KeyId { get; }

        [ObservableProperty] private string _keyInput = "";
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(StateText))]
        private bool _isConfigured;
        [ObservableProperty] private string? _status;

        /// <summary>Configured/missing caption shown next to the slot name.</summary>
        public string StateText => IsConfigured
            ? Resources.Strings.Settings_ProviderKey_Configured
            : Resources.Strings.Settings_ProviderKey_NotSet;

        public void RefreshConfigured() => IsConfigured = _isSet();

        [RelayCommand]
        private void SaveProviderKey()
        {
            string v = KeyInput.Trim();
            _persist(v.Length == 0 ? null : v);
            KeyInput = "";
            RefreshConfigured();
            Status = IsConfigured
                ? Resources.Strings.Settings_ProviderKey_Saved
                : Resources.Strings.Settings_ProviderKey_Cleared;
        }

        [RelayCommand]
        private void ClearProviderKey()
        {
            _persist(null);
            KeyInput = "";
            RefreshConfigured();
            Status = Resources.Strings.Settings_ProviderKey_Cleared;
        }

        [RelayCommand]
        private void PasteProviderKey()
        {
            try
            {
                if (Services.Platform.ClipboardHelper.TryGetText(out var clip))
                    KeyInput = clip.Trim();
            }
            catch { /* clipboard can be transiently unavailable */ }
        }
    }

    /// <summary>One dedicated provider API key (Ryuu, ManifestDeX, SteamGridDB, Steam Web API) —
    /// the four verbatim-store sections collapsed into rows of a shared card template. Hubcap
    /// stays custom: it validates the key and shows quota stats, which these providers lack.</summary>
    public sealed partial class ApiKeySlot : ObservableObject
    {
        private readonly Action<string?> _persist;
        private readonly Func<bool> _isSet;
        private readonly Action _openKeyPage;
        private readonly string _savedText;

        public ApiKeySlot(string title, string hint, string placeholder,
            string saveLabel, string clearLabel, string savedText,
            string getKeyDisplay, string getKeyPrefix,
            Action<string?> persist, Func<bool> isSet, Action openKeyPage)
        {
            Title = title;
            Hint = hint;
            Placeholder = placeholder;
            SaveLabel = saveLabel;
            ClearLabel = clearLabel;
            _savedText = savedText;
            GetKeyDisplay = getKeyDisplay;
            GetKeyPrefix = getKeyPrefix;
            _persist = persist;
            _isSet = isSet;
            _openKeyPage = openKeyPage;
            IsConfigured = isSet();
        }

        public string Title { get; }
        public string Hint { get; }
        public string Placeholder { get; }
        public string SaveLabel { get; }
        public string ClearLabel { get; }
        public string GetKeyDisplay { get; }
        public string GetKeyPrefix { get; }

        [ObservableProperty] private string _keyInput = "";
        [ObservableProperty] private bool _isConfigured;
        [ObservableProperty] private string? _status;

        public void RefreshConfigured() => IsConfigured = _isSet();

        [RelayCommand]
        private void SaveApiKey()
        {
            string v = KeyInput.Trim();
            if (v.Length == 0) return;
            _persist(v);
            KeyInput = "";
            RefreshConfigured();
            Status = _savedText;
        }

        [RelayCommand]
        private void ClearApiKey()
        {
            _persist(null);
            KeyInput = "";
            RefreshConfigured();
            Status = null;
        }

        [RelayCommand]
        private void PasteApiKey()
        {
            try
            {
                if (Services.Platform.ClipboardHelper.TryGetText(out var clip))
                    KeyInput = clip.Trim();
            }
            catch { /* clipboard can be transiently unavailable */ }
        }

        [RelayCommand]
        private void OpenGetKey() => _openKeyPage();
    }

    public ApiKeySlot RyuuKeySlot { get; private set; } = null!; // assigned in InitApiKeySlots
    public ApiKeySlot ManifestDexKeySlot { get; private set; } = null!; // assigned in InitApiKeySlots
    public ApiKeySlot SteamGridDbKeySlot { get; private set; } = null!; // assigned in InitApiKeySlots
    public ApiKeySlot SteamWebApiKeySlot { get; private set; } = null!; // assigned in InitApiKeySlots

    private void InitApiKeySlots()
    {
        RyuuKeySlot = NewApiKeySlot(
            Resources.Strings.Settings_RyuuKey, Resources.Strings.Settings_RyuuKey_Hint,
            Resources.Strings.Settings_RyuuPlaceholder, Resources.Strings.Settings_RyuuSave,
            Resources.Strings.Settings_RyuuClear, Resources.Strings.Settings_RyuuKeySaved,
            "generator.ryuu.lol", AppConfig.RyuuBaseUrl,
            v => _settings.RyuuApiKey = v,
            () => !string.IsNullOrEmpty(_settings.RyuuApiKey));
        ManifestDexKeySlot = NewApiKeySlot(
            Resources.Strings.Settings_ManifestDexKey, Resources.Strings.Settings_ManifestDexKey_Hint,
            Resources.Strings.Settings_ManifestDexPlaceholder, Resources.Strings.Settings_ManifestDexSave,
            Resources.Strings.Settings_ManifestDexClear, Resources.Strings.Settings_ManifestDexKeySaved,
            "manifestdex.com", AppConfig.ManifestDexSiteUrl,
            v => _settings.ManifestDexApiKey = v,
            () => !string.IsNullOrEmpty(_settings.ManifestDexApiKey));
        SteamGridDbKeySlot = NewApiKeySlot(
            Resources.Strings.Settings_SteamGridDbKey, Resources.Strings.Settings_SteamGridDbKey_Hint,
            Resources.Strings.Settings_SteamGridDbPlaceholder, Resources.Strings.Settings_SteamGridDbSave,
            Resources.Strings.Settings_SteamGridDbClear, Resources.Strings.Settings_SteamGridDbKeySaved,
            "steamgriddb.com", AppConfig.SteamGridDbKeyPageUrl,
            v => _settings.SteamGridDbApiKey = v,
            () => !string.IsNullOrEmpty(_settings.SteamGridDbApiKey));
        SteamWebApiKeySlot = NewApiKeySlot(
            Resources.Strings.Settings_SteamWebApiKey, Resources.Strings.Settings_SteamWebApiKey_Hint,
            Resources.Strings.Settings_SteamWebApiPlaceholder, Resources.Strings.Settings_SteamWebApiSave,
            Resources.Strings.Settings_SteamWebApiClear, Resources.Strings.Settings_SteamWebApiKeySaved,
            "steamcommunity.com/dev/apikey", AppConfig.SteamWebApiKeyPageUrl,
            v => _settings.SteamWebApiKey = v,
            () => !string.IsNullOrEmpty(_settings.SteamWebApiKey));
    }

    private static ApiKeySlot NewApiKeySlot(string title, string hint, string placeholder,
        string saveLabel, string clearLabel, string savedText,
        string getKeyDisplay, string keyPageUrl,
        Action<string?> persist, Func<bool> isSet) =>
        new(title, hint, placeholder, saveLabel, clearLabel, savedText,
            getKeyDisplay, Resources.Strings.Settings_HubcapGetKey,
            persist, isSet, () => SteamService.OpenUrl(keyPageUrl));

    public System.Collections.ObjectModel.ObservableCollection<SourcePackRow> SourcePacks { get; } = [];
    public System.Collections.ObjectModel.ObservableCollection<ProviderKeyRow> ProviderKeys { get; } = [];

    public bool HasSourcePacks => SourcePacks.Count > 0;
    public bool HasProviderKeys => ProviderKeys.Count > 0;

    /// <summary>Rebuild the key rows from the auth.keyId slots the loaded packs declare —
    /// runs inside <see cref="RefreshSourcePacks"/> so toggling a pack updates both lists.</summary>
    public void RefreshProviderKeys()
    {
        ProviderKeys.Clear();
        if (_packs is not null)
        {
            foreach (string keyId in _packs.Sources
                .Select(s => s.Auth?.KeyId)
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => k!)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(k => k, StringComparer.Ordinal))
            {
                string id = keyId;
                var row = new ProviderKeyRow(id,
                    persist: v => _settings.SetProviderKey(id, v),
                    isSet: () => _settings.ConfiguredKeyNames.Contains(id, StringComparer.Ordinal));
                row.RefreshConfigured();
                ProviderKeys.Add(row);
            }
        }
        OnPropertyChanged(nameof(HasProviderKeys));
    }

    /// <summary>Re-read the source-pack folder. Called when the page is shown, so dropping a file in and
    /// coming back here is enough to see whether it was accepted — no restart, since a pack is only ever
    /// data.</summary>
    public void RefreshSourcePacks()
    {
        if (_packs is null) return;
        _packs.Reload(SourceMeta.All.Keys.ToList());
        SourcePacks.Clear();
        foreach (var pack in _packs.Packs)
        {
            string detail = pack.Error is not null
                ? pack.Error
                : string.Format(CultureInfo.CurrentCulture,
                    Resources.Strings.Settings_SourcePacks_Count, pack.Sources.Count);
            bool canToggle = !string.Equals(pack.FileName, SourcePackRegistry.BuiltinPackFileName,
                StringComparison.OrdinalIgnoreCase);
            SourcePacks.Add(new SourcePackRow(pack.FileName, pack.DisplayName, detail, canToggle,
                !_packs.IsDisabled(pack.FileName),
                (file, enabled) => _packs.SetDisabled(file, !enabled)));
        }
        RefreshProviderKeys();
        OnPropertyChanged(nameof(HasSourcePacks));
    }

    [RelayCommand]
    private void OpenSourcesFolder()
    {
        if (_packs is null) return;
        _fs.CreateDirectory(_packs.Root);
        SteamService.ShowInExplorer(_packs.Root);
    }
}
