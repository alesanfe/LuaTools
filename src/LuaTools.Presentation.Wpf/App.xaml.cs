using System.Windows;
using System.Windows.Threading;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using LuaTools.Presentation.Services;
using LuaTools.Presentation.ViewModels;
using LuaTools.Presentation.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using LuaTools.Presentation.Services.Platform;

using System.Globalization;
namespace LuaTools.Presentation;

public sealed partial class App : System.Windows.Application, IDisposable
{
    private readonly IHost _host;

    // True when the app was cold-started solely to run a silent install AND MinimizeToTray is off,
    // which means we auto-exit after the balloon so we don't leave a ghost tray icon behind.
    private bool _exitAfterSilentInstall;

    public App()
    {
        _host = Host.CreateDefaultBuilder()
            .ConfigureLogging(logging =>
            {
                // OBS-001: structured JSON-lines file logging under %AppData%\LuaToolsGui\logs.
                // Keeps the default Debug/console providers from CreateDefaultBuilder.
#pragma warning disable IDISP004 // the logger factory owns and disposes its providers.
                logging.AddProvider(new FileLoggerProvider());
#pragma warning restore IDISP004
            })
            .ConfigureServices(services =>
            {
                // ARCH-001: registration grouped by subsystem in ServiceCollectionExtensions.
                services.AddCoreServices()
                    .AddObservability()
                    .AddCaching()
                    .AddUiThreading()
                    .AddManifestSources()
                    .AddGoldbergSchema()
                    .AddAuthentication()
                    .AddSteamIntegration()
                    .AddDownloadPipeline()
                    .AddViewModels()
                    .AddViews();
            })
            // ARCH-001: fail at startup (not at first navigation) on a missing registration.
            // Dev builds only: ValidateOnBuild eagerly instantiates every registered service —
            // catching wiring mistakes fast without paying the WPF view-instantiation cost (or its
            // risk) in production.
            .UseDefaultServiceProvider((ctx, o) =>
            {
                o.ValidateScopes = true;
                o.ValidateOnBuild = ctx.HostingEnvironment.IsDevelopment();
            })
            .Build();
    }

    private UpdateService Updates => _host.Services.GetRequiredService<UpdateService>();
    private LuaTools.Application.Abstractions.IUiMarshaller Ui =>
        _host.Services.GetRequiredService<LuaTools.Application.Abstractions.IUiMarshaller>();

    // Guards RunUpdateFlowAsync so overlapping triggers (startup + the re-poke a DLL/Steam restart causes)
    // never run it concurrently. A second caller drops out immediately.
    private readonly System.Threading.SemaphoreSlim _updateFlowGate = new(1, 1);

    /// <summary>
    /// Warn when Steam has overwritten launch options we'd applied, and offer to put them back.
    ///
    /// <para>
    /// Steam rebuilds appinfo.vdf from PICS on login, app updates and store browsing. It did so twice
    /// while this feature was being written, so an applied edit is not permanent. Re-applying is offered
    /// but never automatic: it closes Steam, which is not something to do behind the user's back at
    /// startup. Costs nothing when no launch options have been edited (the store short-circuits on empty).
    /// </para>
    /// </summary>
    private async Task CheckLaunchOptionDriftAsync()
    {
        try
        {
            var launch = _host.Services.GetRequiredService<LuaTools.Infrastructure.Platform.LaunchOptionsService>();
            if (launch.Store.IsEmpty) return;

            // Indexing the ~373 MB cache takes a couple of seconds, never on the UI thread.
            var drifted = await Task.Run(launch.FindDrifted);
            if (drifted.Count == 0) return;

            var toast = _host.Services.GetRequiredService<ToastService>();
            await Ui.PostAsync(() => toast.ShowAction(
                LuaTools.Presentation.Resources.Strings.Launch_Drift_Title,
                string.Format(CultureInfo.CurrentCulture, LuaTools.Presentation.Resources.Strings.Launch_Drift_Body, drifted.Count),
                LuaTools.Presentation.Resources.Strings.Launch_Drift_Action,
                () => _ = ReapplyDriftedAsync(launch, drifted, toast)));
        }
        catch
        {
            // Cache locked/unreadable: nothing actionable, and this must never block startup.
        }
    }

    /// <summary>
    /// The drift notice's "Re-apply" button: confirm, then write the staged edits back into appinfo.
    ///
    /// <para>
    /// The write runs OFF the UI thread. Unlike the launch-options dialog (which is modal, so its own
    /// synchronous apply merely blocks a window that's already blocking), this fires with the main window
    /// live, and <c>Apply</c> indexes a ~373 MB file, copies a backup and rewrites it. On the UI thread
    /// that's a multi-second freeze of the whole app.
    /// </para>
    /// </summary>
    private static async Task ReapplyDriftedAsync(
        LuaTools.Infrastructure.Platform.LaunchOptionsService launch, IReadOnlyList<int> drifted, ToastService toast)
    {
        // Same wording as the dialog's own prompt: closing Steam should never read as a different
        // decision depending on where it was triggered from.
        if (MessageBox.Show(
                LuaTools.Presentation.Resources.Strings.Launch_ApplyNow_Body,
                LuaTools.Presentation.Resources.Strings.Launch_ApplyNow_Title,
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;

        var result = await Task.Run(() => launch.Reapply(drifted));

        if (result.Ok)
            toast.Show(LuaTools.Presentation.Resources.Strings.Launch_Title,
                result.SteamWasRunning
                    ? LuaTools.Presentation.Resources.Strings.Launch_Applied_Restarted
                    : LuaTools.Presentation.Resources.Strings.Launch_Applied);
        else
            toast.Show(LuaTools.Presentation.Resources.Strings.Launch_Title,
                string.Format(LuaTools.Presentation.Resources.Strings.Launch_ApplyFailed, result.Error), error: true);
    }

    /// <summary>
    /// UI-0101: retint WPF-UI's OWN theme accent to the app violet. The SystemAccent*/
    /// AccentFill* keys redeclared in App.xaml only win for lookups that reach the app
    /// dictionary — WPF-UI 4.x templates resolve inside <see cref="Wpf.Ui.UiApplication"/>
    /// resources (a DIFFERENT dictionary than <see cref="Application.Resources"/>), so
    /// selection, primary buttons, progress and the nav pill stayed stock blue.
    /// Apply() rewrites those theme entries (dark theme uses Light1/2/3 as the
    /// primary/secondary/tertiary accent variants).
    /// <para>
    /// The accent ramp stays dark enough for white on-accent text (WPF-UI's
    /// primary-button recipe pairs the fill with regular text-fill brushes):
    /// rest = violet-700 (8:1 with white), hover = violet-600, press = violet-800.
    /// </para>
    /// </summary>
    internal static void ApplyVioletAccent()
    {
        Wpf.Ui.Appearance.ApplicationAccentColorManager.Apply(
            System.Windows.Media.Color.FromRgb(0x8b, 0x5c, 0xf6), // SystemAccent — violet-500
            System.Windows.Media.Color.FromRgb(0x7c, 0x3a, 0xed), // primary  — hover fill (Light1, 6.9:1 w/ white)
            System.Windows.Media.Color.FromRgb(0x6d, 0x28, 0xd9), // secondary — rest fill (Light2)
            System.Windows.Media.Color.FromRgb(0x5b, 0x21, 0xb6)); // tertiary — press fill (Light3)

        // Apply() also maps the accent TEXT brushes to the same ramp — too dark for text
        // on mica. Re-lighten them in the same dictionary the theme resolves through.
        var uiRes = Wpf.Ui.UiApplication.Current.Resources;
        uiRes["AccentTextFillColorPrimaryBrush"] =
            new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xa7, 0x8b, 0xfa));
        uiRes["AccentTextFillColorSecondaryBrush"] =
            new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0xE6, 0xc4, 0xb5, 0xfd));
        uiRes["AccentTextFillColorTertiaryBrush"] =
            new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xa7, 0x8b, 0xfa));
    }

    /// <summary>Set by OnStartup to <see cref="RunUpdateFlowAsync"/> so non-UI callers (e.g. the
    /// /check-updates HTTP handler) can run the exact same update flow instead of a divergent one.</summary>
    /// <remarks>Mutable by design — assigned once on startup (S2223 justified).</remarks>
#pragma warning disable S2223
    internal static Func<Task>? RunUpdateFlow;
#pragma warning restore S2223

    /// <summary>Static write isolated to a static method — the field is process-wide by design.</summary>
    private static void InstallUpdateFlow(Func<Task> flow) => RunUpdateFlow = flow;

    private static void EnableSessionTrayLock() => Program.SessionTrayLock = true;

    /// <summary>The Steam-open update flow (fully silent): update the APP first, unconditionally, before
    /// ever touching the plugin. Then, once the running app is guaranteed current, check/apply a plugin
    /// update against it. Called on a loader (--tray-locked) launch and on the Steam-open re-check poke;
    /// safe to call repeatedly.
    /// <para>
    /// App-before-plugin is load-bearing, not just tidy ordering: the app and plugin are NOT independently
    /// safe to update out of order whenever a plugin release changes something the app's own compiled code
    /// depends on (e.g. <see cref="Services.CefInjectorService"/>'s CDP port is a compile-time constant.
    /// An old app build talking to a freshly-updated plugin that moved the port simply can't connect, and
    /// won't self-heal until the app itself happens to update, which is not guaranteed to land in the same
    /// pass: the app and plugin ship from separate repos on separate cadences, so one can succeed while the
    /// other fails/lags). Restarting into the latest app FIRST, before it goes anywhere near a plugin
    /// update, means whatever the plugin changes is always applied by a process that already understands
    /// it.
    /// </para></summary>
    private async Task RunUpdateFlowAsync()
    {
        if (!await _updateFlowGate.WaitAsync(0)) return; // another run already in progress
        try
        {
            // 1) Stage + immediately apply any app update, before touching the plugin at all.
            //    ApplyAndRestart() terminates this process; the relaunched instance (launched with
            //    --tray-locked) re-enters this same flow via OnStartup once it's already current, so this
            //    run's job ends here. There is nothing safe left for THIS process to do.
            try { await Updates.CheckAndStageAsync(); } catch { /* offline / not installed */ }
            if (Updates.HasStagedUpdate)
            {
                await Ui.PostAsync(() => Updates.ApplyAndRestart(new[] { "--minimized", "--tray-locked" }));
                return;
            }

            // 2) No app update pending: safe to check/apply a plugin update against this (already-current) app.
            try
            {
                var installer = _host.Services.GetRequiredService<PluginInstallerService>();
                var st = await installer.GetStatusAsync(force: true);
                if (st.UpdateAvailable)
                {
                    if (!st.DllMatches)
                    {
                        var t = _host.Services.GetRequiredService<ToastService>();
                        await Ui.PostAsync(() => t.Show("LuaTools", "Updating plugin. Steam will restart."));
                    }
                    await installer.InstallAsync(progress: null);
                }
            }
            catch { /* offline / install error. Retry next Steam-open */ }
        }
        finally { _updateFlowGate.Release(); }
    }

    // VSTHRD100: WPF forces void on this override. Alternatives are worse — fire-and-forget hides a
    // half-initialized app, blocking the dispatcher deadlocks. Bodies already contain their own guards.
#pragma warning disable VSTHRD100
    protected override async void OnStartup(StartupEventArgs e)
#pragma warning restore VSTHRD100
    {
        base.OnStartup(e);
        WireBindingAudit();

        ApplyVioletAccent();

        // Point the shared HTTP handler at the DNS setting before anything makes a request. It calls
        // this per connection rather than reading it now, so the order is not load-bearing — but doing
        // it first means the very first call of the session already honours the user's choice.
        var dnsSettings = _host.Services.GetRequiredService<SettingsService>();
        AppHttp.ModeProvider = () => dnsSettings.DnsMode;

        SweepStaleStagingFolders();

        await _host.StartAsync();

        WireSingletonsAndPreflight();

        var main = _host.Services.GetRequiredService<MainViewModel>();
        var settingsVm = _host.Services.GetRequiredService<SettingsViewModel>();
        var window = _host.Services.GetRequiredService<MainWindow>();
        LuaTools.Application.Abstractions.ITrayService tray = window;

        // UX-THEME-005: apply the saved theme before the window is ever shown — the
        // dark-seed dictionary swap happens here so a light/system user never sees a
        // dark flash on startup. Live OS changes are handled by SystemThemeWatcher.
        var themeService = _host.Services.GetRequiredService<Services.Platform.ThemeModeService>();
        themeService.Attach(window);

        // Changing the language needs a relaunch (x:Static resources resolve at parse time).
        settingsVm.RequestRestart = RelaunchApp;
        // Theme picker → live re-apply (no relaunch; XAML already uses DynamicResource).
        settingsVm.RequestThemeApply = themeService.SetMode;
        // Turning off "Minimize to tray" while hidden in the tray → bring the window back.
        settingsVm.RequestShowWindow = () => Ui.Post(tray.Restore);

        RegisterRelaunchSignals(tray);
        WirePagesAndEvents(window, main, settingsVm);
        RunCompatibilityPreflight();
        SurfaceInterruptedOperations(window);
        await HandleStartupVisibilityAsync(window, main, tray);
        StartBackgroundWork();
    }

    /// <summary>C-01: when LUATOOLS_BINDING_LOG is set (E2E binding audit), route
    /// PresentationTraceSources.DataBindingSource errors+warnings to that file. WPF reports
    /// broken bindings only through trace output — an empty log file after a full navigation
    /// pass proves every bound path resolved. Inert when the variable is unset.</summary>
    private static void WireBindingAudit()
    {
        var logPath = Environment.GetEnvironmentVariable("LUATOOLS_BINDING_LOG");
        if (string.IsNullOrEmpty(logPath)) return;
        try
        {
            System.Diagnostics.PresentationTraceSources.DataBindingSource.Switch.Level =
                System.Diagnostics.SourceLevels.Warning;
            System.Diagnostics.PresentationTraceSources.DataBindingSource.Listeners.Add(
                new System.Diagnostics.TextWriterTraceListener(logPath) { Name = "BindingAudit" });
            System.Diagnostics.PresentationTraceSources.DataBindingSource.Flush();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"binding audit failed to start: {ex.Message}");
        }
    }

    // Legacy cleanup: older builds staged downloads in ~/Downloads/LuaTools (they now stage in
    // %TEMP% and self-delete). Remove any leftovers from that user-visible folder, best-effort.
    // Also sweep the current %TEMP% staging folder: a crash mid-download, or an overwrite confirm
    // the user never answered, leaves a staged zip nobody will ever delete.
    private static void SweepStaleStagingFolders()
    {
        _ = Task.Run(() =>
        {
            try
            {
                string legacy = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "LuaTools");
                if (LuaTools.Infrastructure.FileSystem.PhysicalFileSystem.Instance.DirectoryExists(legacy))
                    LuaTools.Infrastructure.FileSystem.PhysicalFileSystem.Instance.DeleteDirectory(legacy, recursive: true);
            }
            catch { /* best effort, never block startup on cleanup */ }

            HttpFileDownloader.SweepStale();
        });
    }

    // Singleton wiring + PORT-003 preflight + CACHE-002 vault groom + mode migration + lua path.
    private void WireSingletonsAndPreflight()
    {
        // OBS-003: wire the static metrics sink to the DI singleton.
        Metrics.Current = _host.Services.GetRequiredService<MetricsService>();
        // RES-003: wire the circuit breaker into every AppHttp client.
        CircuitBreakers.Current = _host.Services.GetRequiredService<CircuitBreakerService>();
        // RES-004: first connectivity probe (repeats every 60 s on its own timer).
        _host.Services.GetRequiredService<ConnectivityService>().Start();
        // Anonymous Steam capability snapshot — refreshes weekly, quiet on failure.
        _ = _host.Services.GetRequiredService<LuaTools.Infrastructure.Network.SteamCapabilityService>()
            .EnsureFreshAsync();

        // CACHE-002: bound the LuaVault — clean orphans/corrupt + LRU on a background pass
        // each launch. Never touches live/pinned/preset content; a failure can't break startup.
        var vault = _host.Services.GetRequiredService<LuaVault>();
        var vaultLimit = _host.Services.GetRequiredService<SettingsService>().LuaVaultMaxBytes;
        _ = Task.Run(() =>
        {
            try { vault.Groom(vaultLimit); }
            catch (Exception ex) { PluginLog.Log($"LuaVault.Groom failed (non-fatal): {ex.GetType().Name}: {ex.Message}"); }
        });

        // Rewrite any pre-3-mode SelectedMode BEFORE anything reads it. UnlockerService.SelectedMode
        // would otherwise parse a legacy value to null and quietly present an unconfigured app. Users
        // whose mode was retired outright (SteamTools, the CloudRedirect fix) have no mode now, so
        // onboarding is forced back open: OnboardingComplete is a permanent flag that every existing
        // user already has set, and clearing SelectedMode alone would leave them with no mode AND no
        // overlay explaining why.
        var startupSettings = _host.Services.GetRequiredService<SettingsService>();
        var startupCache = _host.Services.GetRequiredService<CacheService>();
        bool wasOst = string.Equals(startupSettings.SelectedMode, "Ost", StringComparison.Ordinal);
        if (ModeMigration.Apply(startupSettings))
            startupCache.OnboardingComplete = false;
        // The mode now says Bst but OST's files are still in the Steam root; MigrateLegacyOstAsync swaps them.
        if (wasOst) startupCache.OstMigrationPending = true;

        // Point BST at config\stplug-in so lua writes hot-reload. Must run AFTER the migration
        // above, which is what makes SelectedMode parse. The app no longer tells anyone to restart
        // Steam for a lua change, so this registration is what makes that promise true — and it
        // previously only ever ran during a mode install through this app.
        _host.Services.GetRequiredService<UnlockerService>().EnsureLuaPathRegistered();
    }

    // PORT-003: preflight against compatibility.json. This runs only after ToastService has a
    // presenter: warnings must never crash startup by touching a SnackbarPresenter that does not
    // exist yet. Blocking findings still stop the user before the main window is shown.
    private void RunCompatibilityPreflight()
    {
        var findings = _host.Services.GetRequiredService<CompatibilityService>().Preflight();
        if (findings.Any(f => f.Severity == CompatSeverity.Blocking))
        {
            MessageBox.Show(
                string.Join("\n", findings.Select(CompatFindingLocalizer.Localize)),
                LuaTools.Presentation.Resources.Strings.Preflight_Title,
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        else if (findings.Count > 0)
        {
            _host.Services.GetRequiredService<ToastService>().Show(
                LuaTools.Presentation.Resources.Strings.Preflight_Title,
                string.Join(" ", findings.Select(CompatFindingLocalizer.Localize)));
        }
    }

    // Relaunching the app (single-instance) signals these named events → restore the window / enable
    // tray lock / re-run updates. All three keep firing for every relaunch (executeOnlyOnce:false).
    private void RegisterRelaunchSignals(LuaTools.Application.Abstractions.ITrayService tray)
    {
        if (Program.ShowWindowSignal is not null)
#pragma warning disable VSTHRD001 // watching a named cross-process EventWaitHandle — RegisterWaitForSingleObject
            // is the canonical API here; JoinableTaskFactory isn't available in a plain WPF app.
            System.Threading.ThreadPool.RegisterWaitForSingleObject(
#pragma warning restore VSTHRD001
            Program.ShowWindowSignal,
            (_, _) => Ui.Post(() =>
            {
                // A silent install relaunch stays headless: don't surface the window for it.
                string? pending = ProtocolService.TryReadPending();
                bool silent = pending is not null && ProtocolService.Parse(pending).Silent;
                if (!silent)
                    tray.Restore();
                if (pending is not null)
                    HandleProtocolUrl(pending);
            }),
            null, System.Threading.Timeout.Infinite, executeOnlyOnce: false);

        // A --tray-locked relaunch (the loader) signals this → enable close-to-tray for the session even if
        // this instance was started without the flag. Idempotent; keeps firing for every relaunch.
        if (Program.EnableTrayLockSignal is not null)
#pragma warning disable VSTHRD001 // watching a named cross-process EventWaitHandle — RegisterWaitForSingleObject
            // is the canonical API here; JoinableTaskFactory isn't available in a plain WPF app.
            System.Threading.ThreadPool.RegisterWaitForSingleObject(
#pragma warning restore VSTHRD001
            Program.EnableTrayLockSignal,
            (_, _) => EnableSessionTrayLock(),
            null, System.Threading.Timeout.Infinite, executeOnlyOnce: false);

        // A --tray-locked relaunch (the loader on Steam-open) signals this → re-run the update flow so an
        // already-running app still updates when the user opens Steam. Guarded internally against overlap.
        if (Program.RecheckUpdatesSignal is not null)
#pragma warning disable VSTHRD001 // watching a named cross-process EventWaitHandle — RegisterWaitForSingleObject
            // is the canonical API here; JoinableTaskFactory isn't available in a plain WPF app.
            System.Threading.ThreadPool.RegisterWaitForSingleObject(
#pragma warning restore VSTHRD001
            Program.RecheckUpdatesSignal,
            (_, _) => _ = RunUpdateFlowAsync(),
            null, System.Threading.Timeout.Infinite, executeOnlyOnce: false);

        // Expose the same flow to non-UI callers (the /check-updates HTTP handler).
        InstallUpdateFlow(RunUpdateFlowAsync);
    }

    // Sign-in redirects + toast presenter + every cross-page navigation callback.
    private void WirePagesAndEvents(MainWindow window, MainViewModel main, SettingsViewModel settingsVm)
    {
        // Settings' own "Sign in with Discord" button → browser OAuth (unchanged).
        settingsVm.RequestSignIn = () => main.SignInCommand.ExecuteAsync(null);

        // Guests hitting a protected action on other pages → navigate to Settings with context banner.
        Func<Task> navigateToSignIn = () =>
            Ui.PostAsync(() =>
            {
                settingsVm.LoginRequiredMessage = LuaTools.Presentation.Resources.Strings.Settings_LoginRequired;
                window.NavigateToSettings();
            });
        _host.Services.GetRequiredService<AddViewModel>().RequestSignIn = navigateToSignIn;
        _host.Services.GetRequiredService<FixesViewModel>().RequestSignIn = navigateToSignIn;
        var toast = _host.Services.GetRequiredService<ToastService>();
        toast.Attach(window.RootSnackbar); // wire the presenter before anything can raise a toast

        // Language changed → persistent toast offering an immediate relaunch.
        settingsVm.RequestRestartPrompt = () => Ui.Post(() =>
            toast.ShowAction(
                LuaTools.Presentation.Resources.Strings.Lang_Changed_Title,
                LuaTools.Presentation.Resources.Strings.Lang_Changed_Body,
                LuaTools.Presentation.Resources.Strings.Lang_Changed_Restart,
                () => settingsVm.RequestRestart?.Invoke()));

        WireNavigation(window);
        WireLibraryRefresh();
    }

    // Every cross-page navigation callback: Manage↔Add↔Builds↔Downloads↔Home↔Settings.
    private void WireNavigation(MainWindow window)
    {
        WireManageDownloadsAndBuilds(window);
        WireHome(window);
    }

    // Manage ↔ Add/Builds/Downloads wiring + launch-options dialog + appinfo drift check.
    private void WireManageDownloadsAndBuilds(MainWindow window)
    {
        var download = _host.Services.GetRequiredService<AddViewModel>();
        var manage = _host.Services.GetRequiredService<ManageViewModel>();
        var builds = _host.Services.GetRequiredService<BuildsViewModel>();
        var home = _host.Services.GetRequiredService<HomeViewModel>();

        // Manage page "Update" → go to the Add page pre-seeded with that appid.
        manage.NavigateToAdd = appId =>
            Ui.Post(() => { window.NavigateToAdd(); download.SeedSearch(appId); });

        // Manage flyout "Manage Build" → go to the Builds page with that game selected.
        manage.NavigateToBuilds = appId =>
            Ui.Post(() => { window.NavigateToBuilds(); _ = builds.SelectAppAsync(appId); });

        // Manage flyout "Launch options…" and Game tools' Launch options tab → modal editor over Steam's
        // appinfo cache. Owned by whichever window is active, so it stacks over the All overrides list too.
        Action<long, string> openLaunch = (appId, name) => Ui.Post(() =>
        {
            var dialog = new LaunchOptionsDialog(
                _host.Services.GetRequiredService<LaunchOptionsViewModel>(), appId, name)
            { Owner = System.Windows.Application.Current.Windows.OfType<System.Windows.Window>().FirstOrDefault(w => w.IsActive) ?? window };
            dialog.ShowDialog();
        });
        manage.OpenLaunchOptions = openLaunch;

        var tools = _host.Services.GetRequiredService<GameToolsViewModel>();
        tools.OpenLaunchOptions = openLaunch;
        tools.OpenAllLaunchOverrides = () => Ui.Post(() =>
            new LaunchOverridesDialog(
                _host.Services.GetRequiredService<LuaTools.Infrastructure.Platform.LaunchOptionsService>(),
                _host.Services.GetRequiredService<SteamAppListCache>(),
                _host.Services.GetRequiredService<ToastService>(),
                openLaunch)
            { Owner = window }.ShowDialog());

        // Steam regenerates appinfo.vdf from PICS, wiping launch edits. Check once at startup and
        // OFFER to re-apply, never silently, since applying closes Steam.
        _ = CheckLaunchOptionDriftAsync();

        // Home "recently added" + Add install banner "Reveal" → go to Manage and open that game's detail.
        Action<long> openInManage = appId =>
            Ui.Post(() => { window.NavigateToManage(); _ = manage.OpenDetailForAppIdAsync(appId); });
        home.NavigateToGame = openInManage;
        download.NavigateToGame = openInManage;
        // Add page fix banner → open the game in Fixes (same route as luatools://fix/).
        download.OpenFixesForGame = fixAppId => Ui.Post(() =>
        { window.NavigateToFixes(); _ = _host.Services.GetRequiredService<FixesViewModel>().OpenForAppIdAsync(fixAppId); });
        builds.NavigateToManage = openInManage; // Builds "Manage" button: the reverse of "Manage Build"
        builds.NavigateToManagePage = () => Ui.Post(window.NavigateToManage);
        // Depot download queues one item covering the whole selection; show the user where it went.
        builds.RequestShowDownloads = () => Ui.Post(window.NavigateToDownloads);

        // Deliberately NO queue-wide completion toast here. Every entry point already reports its own
        // outcome: Fixes toasts from ManifestJobFactory, the Add page shows its InstallStatus banner, the
        // store plugin has its popup, and a silent install pops a tray balloon. A global toast on top of
        // those double-notified every one of them.

        WireDownloadsReviewAndDrop(window, home, download);
    }

    // Downloads "Review" → Add page overlay + drag&drop install for SteamDB/Steam links.
    private void WireDownloadsReviewAndDrop(MainWindow window, HomeViewModel home, AddViewModel download)
    {
        // The Downloads tab's "Review" button on an item waiting for an overwrite confirmation: the
        // overlay lives on the Add page, so send the user there.
        var downloadsVm = _host.Services.GetRequiredService<DownloadsViewModel>();
        downloadsVm.RevealItem = _ => window.NavigateToAdd();
        downloadsVm.NavigateToAdd = () => Ui.Post(window.NavigateToAdd);

        // Dragging a SteamDB / Steam store link onto either drop box installs that appid. Routed through
        // HandleProtocolUrl rather than calling ProtocolInstall directly, so a dropped link and
        // luatools://install/<id> are literally the same path and can't drift apart later.
        // DropInstallViewModel is transient, so Home and Add each hold their own instance.
        Func<long, Task> installByAppId = appId =>
            Ui.PostAsync(() => HandleProtocolUrl($"luatools://install/{appId}"));
        home.Drop.InstallByAppId = installByAppId;
        download.Drop.InstallByAppId = installByAppId;
    }
    // Home dashboard cells and the onboarding→home refresh.
    private void WireHome(MainWindow window)
    {
        var home = _host.Services.GetRequiredService<HomeViewModel>();
        var downloadsVm = _host.Services.GetRequiredService<DownloadsViewModel>();
        home.NavigateToPlugin = () => Ui.Post(window.NavigateToPlugin);
        home.NavigateToManage = () => Ui.Post(window.NavigateToManage);
        // HOME-001: status rows land on the exact Settings section for the thing they report.
        home.NavigateToSettings = section => Ui.Post(() =>
        {
            _host.Services.GetRequiredService<SettingsViewModel>().PendingSection = section;
            window.NavigateToSettings();
        });
        home.NavigateToMode = () => Ui.Post(window.NavigateToMode);
        home.NavigateToDownloads = filterIndex =>
            Ui.Post(() => { downloadsVm.StatusFilterIndex = filterIndex; window.NavigateToDownloads(); });
        home.NavigateToAdd = () => Ui.Post(window.NavigateToAdd);
        home.NavigateToNotifications = () => Ui.Post(window.NavigateToNotifications);

        // Onboarding finished applying its actions → refresh the Home dashboard tiles (mode + plugin status).
        _host.Services.GetRequiredService<MainViewModel>().Onboarding.RefreshHome =
            () => Ui.InvokeAsync(() => home.LoadAsync()).Unwrap();
    }

    // Any game added (plugin store-page button, drag-drop, Add page, Fixes) → refresh the library views
    // live. LuaInstaller.Installed can fire on a background thread (plugin install), so marshal to UI.
    private void WireLibraryRefresh()
    {
        var luaInstaller = _host.Services.GetRequiredService<LuaInstaller>();
        var appInfo = _host.Services.GetRequiredService<SteamAppInfoCache>();
        var manage = _host.Services.GetRequiredService<ManageViewModel>();
        var builds = _host.Services.GetRequiredService<BuildsViewModel>();
        var home = _host.Services.GetRequiredService<HomeViewModel>();
        luaInstaller.Installed += (_, e) => Ui.Post(async () =>
        {
            _ = manage.LoadAsync();            // re-scan so Manage updates too if it's the visible page
            _ = builds.LoadAsync();            // a newly installed lua is a new variant in the vault
            await home.RefreshLibraryAsync();  // game appears (its cover may lag for newer titles)

            // Newer titles have no guessable header URL: the classic CDN path 404s and the real header is
            // a content-hashed store_item_assets URL that only comes from appdetails. Warm that game's
            // details at interactive priority (retries past throttling), then refresh again so its cover
            // fills in instead of staying blank until an app restart.
            if (await appInfo.EnsureFullDetailsAsync(e.AppId))
                await home.RefreshLibraryAsync();
        });
    }

    /// <summary>DEBT-004 startup surfacing: an interrupted multi-file mutation is not a transient
    /// error toast — it is a persistent recovery prompt whose action lands directly in the guided
    /// Mode-page flow. Scanning stays inert for journal IO failures so recovery can never block boot.</summary>
    private void SurfaceInterruptedOperations(MainWindow window)
    {
        try
        {
            var mode = _host.Services.GetRequiredService<ModeViewModel>();
            mode.RefreshInterruptedOperations();
            if (!mode.HasInterruptedOperations) return;

            var toast = _host.Services.GetRequiredService<ToastService>();
            toast.ShowAction(
                LuaTools.Presentation.Resources.Strings.Recovery_Title,
                string.Format(CultureInfo.CurrentCulture,
                    LuaTools.Presentation.Resources.Strings.Recovery_Startup_Body, mode.InterruptedOperationsCount),
                LuaTools.Presentation.Resources.Strings.Recovery_Review,
                () => Ui.Post(() =>
                {
                    window.NavigateToMode();
                    mode.OpenRecoveryOverlay();
                }));
        }
        catch { /* journal surfacing is advisory; startup must continue */ }
    }

    // Silent-install launch stays headless in the tray; normal launch shows the window and gates
    // first-run onboarding. Also consumes the pending protocol URL.
    private async Task HandleStartupVisibilityAsync(MainWindow window, MainViewModel main, LuaTools.Application.Abstractions.ITrayService tray)
    {
        // Handle a protocol URL from the command line (first launch) or from a temp file left by a
        // second instance that exited before the signal listener was wired up.
        string? url = Program.StartupUrl ?? ProtocolService.TryReadPending();

        // A silent install launch (luatools://install/silent/<id>) runs headless: stay in the tray and
        // never surface the window. The window's Loaded handler (which restores auth) won't fire when we
        // skip Show(), so restore the session explicitly before the install runs.
        bool silentStartup = (url is not null && ProtocolService.Parse(url).Silent) || Program.StartMinimized;

        // Auto-exit after a silent install only when this was a COLD launch for it (StartupUrl came on the
        // command line, not from an already-running second instance) AND the user doesn't keep a tray app
        // around. Otherwise the app was already living somewhere and must stay.
        _exitAfterSilentInstall = silentStartup
            && Program.StartupUrl is not null
            && !_host.Services.GetRequiredService<SettingsViewModel>().MinimizeToTray;

        if (silentStartup)
        {
            tray.ShowIcon();
            try { await main.InitializeAsync(); } catch { /* offline → install proceeds as guest */ }
        }
        else
        {
            window.Show();
            ShowOnboardingIfUnconfigured(main);
        }

        if (url is not null)
            HandleProtocolUrl(url);
    }

    // First-run onboarding: show the welcome overlay on a fresh install. Skip it (and mark done)
    // when the user is already set up (a managed mode selected AND the plugin installed), so
    // existing users / dev machines aren't nagged. Marking done here is permanent, so switching
    // mode later never re-triggers onboarding (only ModeMigration ever clears it again).
    private void ShowOnboardingIfUnconfigured(MainViewModel main)
    {
        var cache = _host.Services.GetRequiredService<CacheService>();
        if (cache.OnboardingComplete)
            return;
        var unlocker = _host.Services.GetRequiredService<UnlockerService>();
        var installer = _host.Services.GetRequiredService<PluginInstallerService>();
        // Custom deliberately doesn't count: a first-run user can't meaningfully choose "I'll
        // manage it myself" before they've been shown what the options are.
        bool configured =
            unlocker.SelectedMode is UnlockerMode.Bst
            && installer.IsInstalledLocally();
        if (configured) cache.OnboardingComplete = true;
        else main.Onboarding.IsOpen = true;
    }

    /// <summary>Move an upstream CloudRedirect install onto the fork (see
    /// <see cref="LuaTools.Infrastructure.Platform.UnlockerService.MigrateLegacyCloudRedirectAsync"/>). Silent, off the UI thread, and must
    /// never block startup; a failure is retried next launch.</summary>
    private async Task MigrateCloudRedirectAsync()
    {
        try
        {
            var unlocker = _host.Services.GetRequiredService<LuaTools.Infrastructure.Platform.UnlockerService>();
            await Task.Run(() => unlocker.MigrateLegacyCloudRedirectAsync());
            await Task.Run(() => unlocker.MigrateLegacyOstAsync());
        }
        catch
        {
            // Offline / GitHub unreachable / Steam path missing: nothing to do until next startup.
        }
    }

    // Fire-and-forget background work after the UI is up: Steam-open updates, key donation,
    // analytics ping, hardware-appid blacklist warm, depotcache rescue, CloudRedirect migration.
    private void StartBackgroundWork()
    {
        // Background, non-blocking Steam-open update flow (app + plugin), but ONLY in the loader context
        // (--tray-locked). A manual / protocol / silent-install launch skips it, so the app never
        // auto-updates or restarts mid-manual-use. It only happens when Steam launches us. (Velopack only
        // updates to a STRICTLY HIGHER version, so every release must bump --packVersion.)
        if (Program.SessionTrayLock)
            _ = RunUpdateFlowAsync();

        // Background, non-blocking key donation (runs only when the setting is on; silent + deduped).
        _ = _host.Services.GetRequiredService<DonateKeysService>().SendPendingKeysIfEnabledAsync();

        // Anonymous app-launch ping (Umami). Fire-and-forget; never blocks.
        _ = _host.Services.GetRequiredService<AnalyticsService>().TrackAppLaunchAsync();

        // Warm the hardware-appid blacklist (refreshes from GitHub if the cache is stale). Fire-and-forget.
        _ = _host.Services.GetRequiredService<HardwareAppIdService>().EnsureFreshAsync();

        // Warm the bulk appid→name list at launch so page loads don't stall on the ~10 MB download
        // when the 14-day disk cache is stale. Pages build tiles with whatever is already cached
        // and let LuaTileViewModel resolve names lazily via appdetails.
        _ = _host.Services.GetRequiredService<SteamAppListCache>().EnsureLoadedAsync();

        // Rescue manifests this app used to write into config\depotcache, which Steam never reads. Silent,
        // idempotent, and costs nothing once the folder is gone. See DepotCacheMigrationService.
        _ = _host.Services.GetRequiredService<DepotCacheMigrationService>().RunAsync();

        // OST is dead, and upstream CloudRedirect builds only update from upstream, which doesn't sync on current Steam.
        _ = MigrateCloudRedirectAsync();

        // LT-ACF-004: watch for Steam-side manifest drift (updates landing, installs/removals)
        // while LuaTools runs. A viewer instance skips this: its scans can't move the baseline,
        // so every tick would re-report the owner's last diff forever.
        if (!ReadOnlySession.Enabled)
            _ = WatchSteamManifestsAsync();
    }

    private static readonly TimeSpan ManifestWatchInterval = TimeSpan.FromMinutes(15);

    // LT-ACF-004: scan once at startup (reports drift since the last run — the first-ever scan
    // only records the baseline and stays silent by design), then re-scan periodically. Each
    // observed batch becomes ONE notification; a corrupt library skips the tick, never the watcher.
    private async Task WatchSteamManifestsAsync()
    {
        try
        {
            var reconciler = _host.Services.GetRequiredService<ManifestReconciler>();
            var center = _host.Services.GetRequiredService<NotificationCenter>();
            var strings = _host.Services.GetRequiredService<IAppStrings>();

            await ScanAndNotifyAsync(reconciler, center, strings).ConfigureAwait(false);
            using var timer = new PeriodicTimer(ManifestWatchInterval);
            while (await timer.WaitForNextTickAsync().ConfigureAwait(false))
                await ScanAndNotifyAsync(reconciler, center, strings).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort background work — never take the app down over a watcher.
        }

        static async Task ScanAndNotifyAsync(
            ManifestReconciler reconciler, NotificationCenter center, IAppStrings strings)
        {
            IReadOnlyList<ExternalManifestChange> changes;
            try
            {
                changes = await reconciler.ScanAsync().ConfigureAwait(false);
            }
            catch
            {
                return;
            }
            if (changes.Count == 0) return;
            center.Push(
                strings.Get(StringKey.ManifestWatch_Title),
                ManifestChangeText.Summarize(changes, strings));
        }
    }


#pragma warning disable VSTHRD100 // WPF-mandated void signature (see OnStartup)
    protected override async void OnExit(ExitEventArgs e)
#pragma warning restore VSTHRD100
    {
        // If an update was downloaded but not yet applied, stage it for after exit.
        if (Updates.HasStagedUpdate)
            Updates.ApplyOnExit();

        await _host.StopAsync();
        Dispose();
        base.OnExit(e);
    }

    public void Dispose()
    {
        _updateFlowGate.Dispose();
        _host.Dispose();
    }

    /// <summary>Relaunch the app (used after a language change). The single-instance mutex is released
    /// only when THIS process exits, so we start the new instance via a short delayed shell command. By
    /// the time it launches the exe, our mutex is free and the new instance won't bow out.</summary>
    private void RelaunchApp()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (exe is not null)
            {
                // cmd: wait ~1.2s for this process's mutex to release, then start the exe detached.
                var psi = new System.Diagnostics.ProcessStartInfo(SystemTools.CmdExe,
                    $"/c timeout /t 2 /nobreak >nul & start \"\" \"{exe}\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                };
                using var relaunch = System.Diagnostics.Process.Start(psi);
            }
        }
        catch { /* if relaunch fails, the user can reopen manually */ }
        finally
        {
            Shutdown();
        }
    }

    /// <summary>Route a luatools:// protocol URL to the appropriate page and action.</summary>
    private void HandleProtocolUrl(string url)
    {
        var (action, appId, silent) = ProtocolService.Parse(url);
        if (action is null || appId is null) return;

        var window = _host.Services.GetRequiredService<MainWindow>();
        var download = _host.Services.GetRequiredService<AddViewModel>();
        var manage = _host.Services.GetRequiredService<ManageViewModel>();
        var fixes = _host.Services.GetRequiredService<FixesViewModel>();
        ITrayService tray = window;

        switch (action)
        {
            case "game":
                window.NavigateToAdd();
                download.SeedSearch(appId.Value);
                break;
            case "install":
                if (silent)
                {
                    // Headless: don't navigate or surface; install in the background, then a tray balloon.
                    _ = download.ProtocolInstallAsync(appId.Value,
                        (msg, error) => Ui.Post(() =>
                        {
                            tray.Notify(msg, error);
                            // Cold launch + no tray app wanted → exit once the balloon has had time to show.
                            // ProtocolInstall already awaited this item's completion, but the user (or the
                            // store plugin) may have queued more; exiting now would cancel them mid-flight.
                            var queue = _host.Services.GetRequiredService<LuaTools.Infrastructure.Downloads.DownloadQueue>();
                            if (_exitAfterSilentInstall && queue.ActiveCount == 0)
                                _ = Task.Delay(6000).ContinueWith(
                                    delay => { Ui.Post(Shutdown); }, TaskScheduler.Default);
                        }));
                }
                else
                {
                    window.NavigateToAdd();
                    _ = download.ProtocolInstallAsync(appId.Value);
                }
                break;
            case "manage":
                window.NavigateToManage();
                _ = manage.OpenDetailForAppIdAsync(appId.Value);
                break;
            case "fix":
                window.NavigateToFixes();
                _ = fixes.OpenForAppIdAsync(appId.Value);
                break;
        }
    }
}
