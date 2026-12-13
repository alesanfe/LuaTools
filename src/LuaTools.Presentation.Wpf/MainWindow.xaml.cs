using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using LuaTools.Presentation.ViewModels;
using LuaTools.Presentation.Views;

namespace LuaTools.Presentation;

public sealed partial class MainWindow : Wpf.Ui.Controls.FluentWindow, LuaTools.Application.Abstractions.ITrayService, IDisposable
{
    private readonly SettingsService _settings;
    private readonly Services.ShortcutService _shortcuts;
    private readonly LuaTools.Application.Undo.UndoRedoService _undo;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private bool _reallyExiting; // true once the user picks tray "Exit". Lets the close go through

    public MainWindow(MainViewModel viewModel, IServiceProvider services, SettingsService settings,
        Services.ShortcutService shortcuts, LuaTools.Application.Undo.UndoRedoService undo)
    {
        _settings = settings;
        _shortcuts = shortcuts;
        _undo = undo;
        InitializeComponent();
        DataContext = viewModel;

        // NavigationView resolves page instances (AddView/SettingsView) from DI.
        RootNavigation.SetServiceProvider(services);

        RegisterGlobalCommands(viewModel);
        RootNavigation.Navigated += (_, _) => UpdateShortcutContext();
        PreviewKeyDown += OnWindowPreviewKeyDown;

        InitializeTrayIcon();
        Closing += OnWindowClosing;

        // A11Y-E2E: LUATOOLS_TEXT_ZOOM=N multiplies every FontSize in the visual tree,
        // emulating Windows "text size" scaling so the E2E clipping audit can exercise
        // 200%-style text zoom without a real high-DPI monitor. Env-gated — a no-op
        // when unset or unparseable. Re-applied on navigation and on a slow timer so
        // lazily-created content (flyouts, toasts) is covered too.
        if (Environment.GetEnvironmentVariable("LUATOOLS_TEXT_ZOOM") is { } zoomText
            && double.TryParse(zoomText, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var zoom)
            && zoom > 0)
        {
            var zoomed = new HashSet<DependencyObject>();
#pragma warning disable VSTHRD001 // posting to our own Dispatcher from the UI thread is
            // the canonical WPF deferral — JoinableTaskFactory isn't available in a plain WPF app.
            void ApplyZoom() => _ = Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Loaded,
                new Action(() => ZoomTextSizes(AppContent, zoom, zoomed)));
#pragma warning restore VSTHRD001
            Loaded += (_, _) => ApplyZoom();
            RootNavigation.Navigated += (_, _) => ApplyZoom();
            var timer = new System.Windows.Threading.DispatcherTimer(
                TimeSpan.FromMilliseconds(500),
                System.Windows.Threading.DispatcherPriority.Background,
                (_, _) => ZoomTextSizes(AppContent, zoom, zoomed),
                Dispatcher);
            timer.Start();
        }

        Loaded += (_, _) => _ = OnLoadedAsync(viewModel);
    }

    /// <summary>Clamp the startup size to the work area — on small/HiDPI screens the fixed
    /// 1080x720 default can be taller than the usable space (864px at 125% DPI ≈ 690 logical),
    /// leaving the window's bottom — nav footer, dialog buttons — off-screen and unreachable.
    /// Runs before first show so CenterScreen re-centers against the clamped size.</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var wa = SystemParameters.WorkArea;
        if (Width > wa.Width || Height > wa.Height)
        {
            Width = Math.Min(Width, wa.Width);
            Height = Math.Min(Height, wa.Height);
            Left = wa.Left + (wa.Width - Width) / 2;
            Top = wa.Top + (wa.Height - Height) / 2;
        }
    }

    /// <summary>Multiply <see cref="System.Windows.Controls.Control.FontSize"/> /
    /// <see cref="System.Windows.Controls.TextBlock.FontSize"/> once per element —
    /// the <paramref name="seen"/> set keeps the periodic re-walk idempotent.</summary>
    private static void ZoomTextSizes(DependencyObject? root, double factor, HashSet<DependencyObject> seen)
    {
        if (root is null) return;
        foreach (var d in VisualTree.Descendants(root).Prepend(root))
        {
            if (!seen.Add(d)) continue;
            switch (d)
            {
                case System.Windows.Controls.TextBlock tb: tb.FontSize *= factor; break;
                case System.Windows.Controls.Control c: c.FontSize *= factor; break;
                case System.Windows.Documents.TextElement te: te.FontSize *= factor; break;
            }
        }
    }

    // ── Keyboard command layer (UX-KEY) ─────────────────────────────

    /// <summary>Global shortcuts + Ctrl+&lt;digit&gt; page jumps. Page-scoped commands
    /// (F5 refresh, F2 rename…) are registered by each view against its own context —
    /// the context tag is the page type name, set on every navigation.</summary>
    private void RegisterGlobalCommands(MainViewModel viewModel)
    {
        static AppCommand Cmd(string id, string nameKey, Key key, ModifierKeys mods,
            CommandCategory cat, Func<Task> run, CommandRisk risk = CommandRisk.Safe) =>
            new(id, nameKey, key, mods, Category: cat, Risk: risk, Execute: run);

        var s = _shortcuts;
        s.Register(Cmd("app.palette", "Cmd_Palette", Key.P, ModifierKeys.Control | ModifierKeys.Shift,
            CommandCategory.App, () => { viewModel.Palette.Open(); return Task.CompletedTask; }));
        s.Register(Cmd("app.search", "Cmd_Search", Key.K, ModifierKeys.Control,
            CommandCategory.Search, () => { viewModel.Palette.Open(); return Task.CompletedTask; }));
        s.Register(Cmd("app.shortcuts", "Cmd_Shortcuts", Key.F1, ModifierKeys.None,
            CommandCategory.App, () => { viewModel.CheatSheet.Open(); return Task.CompletedTask; }));
        s.Register(Cmd("app.shortcuts2", "Cmd_Shortcuts", Key.OemQuestion, ModifierKeys.Control,
            CommandCategory.App, () => { viewModel.CheatSheet.Open(); return Task.CompletedTask; }));
        s.Register(Cmd("nav.settings", "Nav_Settings", Key.OemComma, ModifierKeys.Control,
            CommandCategory.Navigation,
            () => { NavigateToSettings(); return Task.CompletedTask; }));

        // UX-UNDO: global undo/redo — every pushable action (rename, …) lands here.
        s.Register(Cmd("app.undo", "Cmd_Undo", Key.Z, ModifierKeys.Control,
            CommandCategory.App, () => { _undo.TryUndo(); return Task.CompletedTask; }));
        s.Register(Cmd("app.redo", "Cmd_Redo", Key.Y, ModifierKeys.Control,
            CommandCategory.App, () => { _undo.TryRedo(); return Task.CompletedTask; }));
        s.Register(Cmd("app.redoredo", "Cmd_Redo", Key.Z, ModifierKeys.Control | ModifierKeys.Shift,
            CommandCategory.App, () => { _undo.TryRedo(); return Task.CompletedTask; }));

        // Ctrl+1..8 jump straight to the main pages (nav rail order).
        (Key key, Type page, string nameKey)[] pages =
        [
            (Key.D1, typeof(HomeView), "Nav_Home"),
            (Key.D2, typeof(AddView), "Nav_Add"),
            (Key.D3, typeof(ManageView), "Nav_Manage"),
            (Key.D4, typeof(BuildsView), "Nav_Builds"),
            (Key.D5, typeof(ModeView), "Nav_Mode"),
            (Key.D6, typeof(FixesView), "Nav_Fixes"),
            (Key.D7, typeof(PluginView), "Nav_Plugin"),
            (Key.D8, typeof(DownloadsView), "Nav_Downloads"),
        ];
        foreach (var (key, page, nameKey) in pages)
        {
            var target = page;
            s.Register(Cmd($"nav.{nameKey}", nameKey, key, ModifierKeys.Control,
                CommandCategory.Navigation,
                () => { RootNavigation.Navigate(target); return Task.CompletedTask; }));
        }
    }

    private void UpdateShortcutContext()
    {
        // Page-scoped shortcuts only fire while their page is active; the tag is the
        // view type name ("BuildsView") which views use as their Context. The active
        // page is the outermost Views-namespace UserControl under the NavigationView —
        // nested overlays (ConfirmOverlay etc.) are descendants, so the page wins.
        var page = VisualTree.Descendants(RootNavigation)
            .OfType<UserControl>()
            .FirstOrDefault(u => string.Equals(u.GetType().Namespace, typeof(Views.HomeView).Namespace, StringComparison.Ordinal));
        _shortcuts.SetActiveContext(page?.GetType().Name);
    }

    private void OnWindowPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        // Keyboard.Modifiers includes the key's own modifiers state; TryHandle matches
        // exact modifier sets so plain typing never triggers commands.
        if (_shortcuts.TryHandle(e.Key, System.Windows.Input.Keyboard.Modifiers))
            e.Handled = true;
    }

    private async Task OnLoadedAsync(MainViewModel viewModel)
    {
        RootNavigation.Navigate(typeof(HomeView));
        try { await viewModel.InitializeAsync(); }
        catch { /* auth restore failed (e.g. offline). UI still loads as guest */ }
    }

    // ── System tray ─────────────────────────────────────────────────
    private void InitializeTrayIcon()
    {
        _trayIcon?.Dispose();
        _trayIcon = new System.Windows.Forms.NotifyIcon { Text = "LuaTools", Visible = false };
        try
        {
#pragma warning disable S1075 // WPF pack URI — must be a literal pointing at the embedded resource
            using var stream = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/icon.ico"))?.Stream;
#pragma warning restore S1075
            if (stream is not null) _trayIcon.Icon = new System.Drawing.Icon(stream);
        }
        catch { /* fall back to no icon. Tray menu still works */ }

        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();

        var menu = new System.Windows.Forms.ContextMenuStrip();
#pragma warning disable IDISP004 // the strip owns its items — all are disposed with _trayIcon.
        menu.Items.Add(LuaTools.Presentation.Resources.Strings.Tray_Open, null, (_, _) => RestoreFromTray());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(LuaTools.Presentation.Resources.Strings.Tray_Exit, null, (_, _) => ExitApp());
#pragma warning restore IDISP004
        _trayIcon.ContextMenuStrip = menu;
    }

    /// <summary>Clicking the window's close (X) button hides to the tray instead of quitting, when the
    /// MinimizeToTray setting is on OR the app was launched with --tray-locked (the loader passes this to
    /// keep the backend alive. Session-only, doesn't touch the saved setting). Either way, only the tray
    /// "Exit" item (which sets _reallyExiting) actually closes the app.</summary>
    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_reallyExiting && (_settings.MinimizeToTray || Program.SessionTrayLock))
        {
            e.Cancel = true;
            Hide();
            if (_trayIcon is not null) _trayIcon.Visible = true;
            return;
        }
        _trayIcon?.Dispose();

        // ShutdownMode is OnExplicitShutdown (a silent/--minimized launch never shows a window, so
        // OnLastWindowClose would otherwise tear the app down before it does anything), so a real
        // window close has to ask for shutdown itself instead of relying on the window count.
        System.Windows.Application.Current.Shutdown();
    }

    /// <summary>Quit for real from the tray "Exit" item (bypasses close-to-tray).</summary>
    private void ExitApp()
    {
        _reallyExiting = true;
        if (_trayIcon is not null) _trayIcon.Visible = false;
        Close();
    }

    /// <summary>Bring the window back from the tray (tray double-click, "Open" menu, or Minimize-to-tray
    /// being turned off in Settings).</summary>
    public void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        if (_trayIcon is not null) _trayIcon.Visible = false;

        // Activate() alone often loses to Windows' foreground rules when the request comes from another
        // process (a relaunch). Bouncing Topmost reliably pulls the window to the front.
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    /// <summary>Launch tray-only for a headless install (luatools://install/silent/&lt;id&gt;): show the tray
    /// icon but never surface the window. The app sits in the background and reports via a balloon tip.</summary>
    public void StartSilent()
    {
        if (_trayIcon is not null) _trayIcon.Visible = true;
    }

    /// <summary>Pop a Windows balloon from the tray icon. Reports a silent install's outcome.</summary>
    public void ShowInstallNotification(string message, bool error)
    {
        if (_trayIcon is null) return;
        _trayIcon.Visible = true;
        _trayIcon.ShowBalloonTip(
            5000,
            "LuaTools",
            message,
            error ? System.Windows.Forms.ToolTipIcon.Error : System.Windows.Forms.ToolTipIcon.Info);
    }

    // ── ITrayService ────────────────────────────────────────────────
    void LuaTools.Application.Abstractions.ITrayService.Restore() => RestoreFromTray();
    void LuaTools.Application.Abstractions.ITrayService.ShowIcon() => StartSilent();
    void LuaTools.Application.Abstractions.ITrayService.Notify(string message, bool error) => ShowInstallNotification(message, error);

    /// <summary>Switch to the Add page (used by the Manage page's "Update" action).</summary>
    public void NavigateToAdd() => RootNavigation.Navigate(typeof(AddView));

    /// <summary>Switch to Downloads (used when an item needs the user to resolve something).</summary>
    public void NavigateToDownloads() => RootNavigation.Navigate(typeof(DownloadsView));

    /// <summary>Switch to Manage (used by Home's "recently added" cards). Caller opens the detail.</summary>
    public void NavigateToManage() => RootNavigation.Navigate(typeof(ManageView));

    /// <summary>Switch to Builds (used by the Manage flyout's "Manage Build"). Caller selects the game.</summary>
    public void NavigateToBuilds() => RootNavigation.Navigate(typeof(BuildsView));

    /// <summary>Switch to Settings (used when a guest hits a protected action).</summary>
    public void NavigateToSettings() => RootNavigation.Navigate(typeof(SettingsView));

    /// <summary>Switch to Fixes (used by the protocol handler to open a specific game's fixes).</summary>
    public void NavigateToFixes() => RootNavigation.Navigate(typeof(FixesView));

    /// <summary>Switch to Plugin (used by Home's "Plugin Status" tile).</summary>
    public void NavigateToPlugin() => RootNavigation.Navigate(typeof(PluginView));

    /// <summary>Switch to Mode (used by Home's mode status row).</summary>
    public void NavigateToMode() => RootNavigation.Navigate(typeof(ModeView));

    /// <summary>Switch to the retained notifications feed.</summary>
    public void NavigateToNotifications() => RootNavigation.Navigate(typeof(NotificationsView));

    // "Restart Steam" is an action, not a page: run the command, don't leave it selected.
    private void RestartSteam_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.RestartSteamCommand.Execute(null);
    }

    public void Dispose() => _trayIcon?.Dispose();
}
