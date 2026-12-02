using System.Reflection;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;

namespace LuaTools.Presentation.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly AuthService _auth;
    private readonly SteamService _steam;
    private readonly ConnectivityService _connectivity;
    private readonly LuaTools.Application.Abstractions.IUiMarshaller _ui;
    private readonly LuaTools.Application.Abstractions.IDialogService _dialogs;

    /// <summary>The first-run welcome overlay VM (hosted at the window root, shown via its IsOpen).</summary>
    public OnboardingViewModel Onboarding { get; }

    /// <summary>Command palette overlay VM (Ctrl+Shift+P / Ctrl+K).</summary>
    public CommandPaletteViewModel Palette { get; }

    /// <summary>Shortcut cheat-sheet overlay VM (F1 / Ctrl+/).</summary>
    public ShortcutCheatSheetViewModel CheatSheet { get; }

    /// <summary>App version shown in the nav pane footer, e.g. "v1.0.1". Read from the assembly.</summary>
    public string VersionLabel { get; } = $"v{ReadVersion()}";

    private static string ReadVersion()
    {
        // InformationalVersion carries the csproj <Version> (may have a "+commit" suffix. Trim it).
        var info = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var ver = info ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "?";
        int plus = ver.IndexOf('+');
        return plus >= 0 ? ver[..plus] : ver;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRealUser))]
    [NotifyPropertyChangedFor(nameof(FooterStatus))]
    private bool _isGuest = true;

    public bool IsRealUser => !IsGuest;

    /// <summary>Bottom-of-pane line: version plus auth state (plus connectivity when it's not
    /// just "online" — RES-004). No username shown (privacy).</summary>
    public string FooterStatus =>
        $"{VersionLabel} · {(IsGuest ? Resources.Strings.Nav_Footer_Guest : Resources.Strings.Nav_Footer_LoggedIn)}" +
        (_connectivity.Status == ConnectivityStatus.Online ? "" : $" · {ConnectivityLabel}");

    /// <summary>Localized tag for the current connectivity state; null when online (nothing to flag).</summary>
    public string? ConnectivityLabel => _connectivity.Status switch
    {
        ConnectivityStatus.BackendUnavailable => Resources.Strings.Nav_Conn_BackendDown,
        ConnectivityStatus.Offline => Resources.Strings.Nav_Conn_Offline,
        _ => null,
    };

    [ObservableProperty] private bool _isSigningIn;
    [ObservableProperty] private string? _signInError;

    /// <summary>LT-UI-002: the nav badge binds to this — shared singleton feed.</summary>
    public Services.NotificationCenter Center { get; }

    public MainViewModel(AuthService auth, SteamService steam, OnboardingViewModel onboarding,
        ConnectivityService connectivity, Services.NotificationCenter center,
        CommandPaletteViewModel palette, ShortcutCheatSheetViewModel cheatSheet,
        LuaTools.Application.Abstractions.IUiMarshaller? ui = null,
        LuaTools.Application.Abstractions.IDialogService? dialogs = null)
    {
        _auth = auth;
        _steam = steam;
        _connectivity = connectivity;
        Center = center;
        _ui = ui ?? new Services.Platform.WpfUiMarshaller();
        _dialogs = dialogs ?? LuaTools.Application.Abstractions.NullDialogService.Instance;
        Onboarding = onboarding;
        Palette = palette;
        CheatSheet = cheatSheet;
        _auth.AuthStateChanged += (_, _) => IsGuest = _auth.IsGuest;
        // The timer fires off-thread; marshal to the UI dispatcher like DownloadQueue does.
        _connectivity.StatusChanged += (_, _) =>
            _ui.Post(() => OnPropertyChanged(nameof(FooterStatus)));
    }

    public async Task InitializeAsync()
    {
        await _auth.InitializeAsync();
        IsGuest = _auth.IsGuest;
    }

    [RelayCommand]
    private async Task SignInAsync()
    {
        if (IsSigningIn) return;
        IsSigningIn = true;
        SignInError = null;
        try
        {
            await _auth.SignInAsync();
        }
        catch (Exception ex)
        {
            SignInError = ex.Message;
        }
        finally
        {
            IsSigningIn = false;
        }
    }

    /// <summary>Confirm, then kill + relaunch Steam so newly added/removed luas take effect.</summary>
    [RelayCommand]
    private async Task RestartSteamAsync()
    {
        if (!await _dialogs.ConfirmAsync(
                Resources.Strings.Manage_RestartSteam_Title,
                Resources.Strings.Main_RestartSteam_Ask,
                Resources.Strings.Dialog_Yes, Resources.Strings.Dialog_No))
            return;

        if (!_steam.RestartSteam())
            await _dialogs.ShowWarningAsync(
                Resources.Strings.Manage_RestartSteam_Title,
                Resources.Strings.Manage_RestartSteam_Failed);
    }
}
