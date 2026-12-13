using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Presentation.Services.Platform;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using LuaTools.Presentation.ViewModels;
using LuaTools.Presentation.Views;
using Microsoft.Extensions.DependencyInjection;

namespace LuaTools.Presentation;

// ── ARCH-001: grouped service registration ──────────────────────────────────
// App.xaml.cs had ~80 flat AddSingleton calls; grouped here by subsystem so the
// boot sequence reads as composition, not a wall of registrations.

public static class ServiceCollectionExtensions
{
    /// <summary>Foundation services everything else depends on.</summary>
    public static IServiceCollection AddCoreServices(this IServiceCollection services) => services
        .AddSingleton<SettingsService>()
        .AddSingleton<IProviderSecrets>(sp => sp.GetRequiredService<SettingsService>())
        .AddSingleton<NotificationCenter>()   // LT-UI-002: before ToastService injects it
        .AddSingleton<IHealthEventSource>(sp => sp.GetRequiredService<NotificationCenter>())
        .AddSingleton<ToastService>()
        .AddSingleton<IToastService>(sp => sp.GetRequiredService<ToastService>())
        .AddSingleton<ThemeModeService>()
        .AddSingleton<LuaTools.Application.Undo.UndoRedoService>()
        .AddSingleton<IAppStrings, Services.Platform.ResourcesAppStrings>()
        .AddSingleton<IAtomicFileWriter, AtomicFileWriter>()
        // LT-ACF-002: per-resource locks + the transactional ACF store built on the atomic writer.
        .AddSingleton<ResourceLockService>()
        .AddSingleton<AppManifestStore>();

    /// <summary>OBS-001/002/003 + RES-003/004: logging, metrics, diagnostics, resilience.</summary>
    public static IServiceCollection AddObservability(this IServiceCollection services) => services
        .AddSingleton<MetricsService>()
        .AddSingleton<CircuitBreakerService>()
        .AddSingleton<ConnectivityService>()
        .AddSingleton<NegativeCacheService>()
        .AddSingleton<DiagnosticsService>();

    /// <summary>CACHE-001: disk/RAM caches + the admin registry that manages them uniformly.</summary>
    public static IServiceCollection AddCaching(this IServiceCollection services) => services
        .AddSingleton<CacheService>()
        // SUP-003: approved tool-version pins (tools-versions.json) — Empty when no file ships.
        .AddSingleton(LuaTools.Infrastructure.Security.ToolVersionPins.Load())
        .AddSingleton<SteamAppListCache>()
        .AddSingleton<SteamAppInfoCache>()
        .AddSingleton<LuaTools.Infrastructure.Network.SteamGridDbService>()
        // SGDB cover fallback: with no user key the resolver cheap-exits before any request.
        .AddSingleton(sp =>
        {
            var sgdb = sp.GetService<LuaTools.Infrastructure.Network.SteamGridDbService>();
            return new CoverCache(
                sp.GetService<LuaTools.Application.Abstractions.IFileSystem>(),
                sgdb is null ? null : sgdb.GetGridUrlAsync);
        })
        .AddSingleton<ThumbnailCache>()
        .AddSingleton<LuaVault>()
        .AddSingleton<IVaultAdmin>(sp => sp.GetRequiredService<LuaVault>())
        .AddSingleton<DepotCacheMigrationService>()
        .AddSingleton<CacheRegistry>();

    /// <summary>RES-001 adjacent: every remote source the app pulls manifests/metadata from.</summary>
    public static IServiceCollection AddManifestSources(this IServiceCollection services) => services
        .AddSingleton<GithubEtagCache>()
        .AddSingleton<GithubProxy>()
        .AddSingleton<LuaToolsApiClient>()
        .AddSingleton<LuaTools.Application.Sources.ISourceStatusApi>(sp => sp.GetRequiredService<LuaToolsApiClient>())
        .AddSingleton<HubcapService>()
        .AddSingleton<LuaTools.Application.Sources.IHubcapApi>(sp => sp.GetRequiredService<HubcapService>())
        .AddSingleton<ManiLuaHubService>()
        .AddSingleton<LuaTools.Application.Sources.IManiLuaHubApi>(sp => sp.GetRequiredService<ManiLuaHubService>())
        .AddSingleton<LuaTools.Infrastructure.Network.SteamToolsService>()
        .AddSingleton<LuaTools.Application.Sources.IKeylessRegistryApi>(sp => sp.GetRequiredService<LuaTools.Infrastructure.Network.SteamToolsService>())
        .AddSingleton<LuaTools.Infrastructure.Sources.RyuuService>()
        .AddSingleton<LuaTools.Application.Sources.IRyuuStatusApi>(sp => sp.GetRequiredService<LuaTools.Infrastructure.Sources.RyuuService>())
        .AddSingleton<LuaTools.Infrastructure.Sources.ManifestDexService>()
        .AddSingleton<LuaTools.Infrastructure.Network.SteamPublicApi>()
        .AddSingleton<LuaTools.Infrastructure.Network.SteamCapabilityService>()
        .AddSingleton<LuaTools.Infrastructure.Network.PcGamingWikiService>()
        .AddSingleton<LuaTools.Infrastructure.Network.ProviderRegistry>()
        .AddSingleton<LuaTools.Infrastructure.Network.SyndicationFeedService>()
        .AddSingleton<LuaTools.Infrastructure.Network.ProviderFeedMonitor>()
        .AddSingleton<LuaTools.Infrastructure.Local.SaveGameManager>()
        .AddSingleton<LuaTools.Infrastructure.Local.LocalIntegrityService>()
        .AddSingleton<LuaTools.Infrastructure.Local.LaunchOptionManager>()
        .AddSingleton<GameInfoVm>()
        .AddSingleton<LuaTools.Infrastructure.Caching.LocalUsageService>()
        .AddSingleton(sp => new LuaTools.Infrastructure.Network.DenuvoCatalogService(
            sp.GetRequiredService<LuaToolsApiClient>(),
            sp.GetService<LuaTools.Application.Abstractions.IPlatformPaths>(),
            sp.GetService<LuaTools.Application.Abstractions.IFileSystem>(),
            sp.GetRequiredService<LuaTools.Infrastructure.Sources.RyuuService>().GetFixesCatalogJsonAsync))
        .AddSingleton<LuaTools.Infrastructure.Sources.SourcePackRegistry>()
        .AddSingleton<LuaTools.Application.Sources.IPackCatalog>(sp => sp.GetRequiredService<LuaTools.Infrastructure.Sources.SourcePackRegistry>())
        .AddSingleton<LuaTools.Infrastructure.Sources.PackSourceService>()
        .AddSingleton<LuaTools.Application.Sources.IPackProber>(sp => sp.GetRequiredService<LuaTools.Infrastructure.Sources.PackSourceService>())
        .AddSingleton<LuaTools.Application.Sources.ManifestSourceSelector>() // ARCH-002: source selection rules
                                                                             // RES-001: manifest fetch strategies, tried in Priority order by ManifestFetchChain.
        .AddSingleton<LuaTools.Infrastructure.Sources.LocalFolderService>()
        .AddSingleton<LuaTools.Application.Sources.ILocalFolderSource>(sp => sp.GetRequiredService<LuaTools.Infrastructure.Sources.LocalFolderService>())
        .AddSingleton<LuaTools.Application.Sources.IManifestSource, LuaTools.Infrastructure.Sources.DepotCacheManifestSource>()
        .AddSingleton<LuaTools.Application.Sources.IManifestSource, LuaTools.Infrastructure.Sources.LocalFolderDepotSource>()
        .AddSingleton<LuaTools.Infrastructure.Sources.DepotAppIndex>()
        .AddSingleton<LuaTools.Application.Sources.IManifestSource, LuaTools.Infrastructure.Sources.PackDepotManifestSource>()
        .AddSingleton<LuaTools.Application.Sources.IManifestSource, LuaTools.Infrastructure.Sources.SteamRunManifestSource>()
        .AddSingleton<LuaTools.Application.Sources.IManifestSource, LuaTools.Infrastructure.Sources.ApiManifestSource>()
        .AddSingleton<LuaTools.Infrastructure.Sources.ManifestFetchChain>()
        .AddSingleton<DonateKeysService>()
        .AddSingleton<HardwareAppIdService>()
        // LT-KEYS-002: depot-key chain — providers in priority order (lua 10, config.vdf 20),
        // first value wins per depot id. Keys never leave the local machine.
        .AddSingleton<LuaTools.Application.Abstractions.IDepotKeyProvider,
            LuaTools.Infrastructure.Downloads.DepotKeys.LuaDepotKeyProvider>()
        .AddSingleton<LuaTools.Application.Abstractions.IDepotKeyProvider,
            LuaTools.Infrastructure.Downloads.DepotKeys.ConfigVdfDepotKeyProvider>()
        .AddSingleton<LuaTools.Infrastructure.Downloads.DepotKeys.DepotKeyResolver>()
        .AddSingleton<DepotDownloaderService>()
        // Native depot engine: one shared anonymous CM session for the process lifetime —
        // concurrent depot jobs ride it instead of colliding like separate tool processes did.
        .AddSingleton<LuaTools.Infrastructure.Downloads.ISteamKitGateway,
            LuaTools.Infrastructure.Network.SteamKitSession>()
        .AddSingleton<AppliedFixIndexService>()
        .AddSingleton<UpdateService>();

    /// <summary>Épica K: Goldberg achievement/stat schema chain — cache → backend → webapi →
    /// manual. Every provider reports a typed <c>GoldbergSchemaStatus</c>; the composite takes
    /// the first complete answer and never merges partial sources into a fake "complete"
    /// schema. See adr/ADR-0016 for the honest external-dependency contract.</summary>
    public static IServiceCollection AddGoldbergSchema(this IServiceCollection services) => services
        .AddSingleton<LuaTools.Infrastructure.Goldberg.LocalSchemaCacheProvider>()
        .AddSingleton<LuaTools.Infrastructure.Goldberg.BackendSchemaProvider>()
        .AddSingleton<LuaTools.Infrastructure.Goldberg.SteamWebApiSchemaProvider>()
        .AddSingleton<LuaTools.Infrastructure.Goldberg.ManualSchemaProvider>()
        .AddSingleton<LuaTools.Application.Abstractions.IGoldbergSchemaProvider>(sp => sp.GetRequiredService<LuaTools.Infrastructure.Goldberg.LocalSchemaCacheProvider>())
        .AddSingleton<LuaTools.Application.Abstractions.IGoldbergSchemaProvider>(sp => sp.GetRequiredService<LuaTools.Infrastructure.Goldberg.BackendSchemaProvider>())
        .AddSingleton<LuaTools.Application.Abstractions.IGoldbergSchemaProvider>(sp => sp.GetRequiredService<LuaTools.Infrastructure.Goldberg.SteamWebApiSchemaProvider>())
        .AddSingleton<LuaTools.Application.Abstractions.IGoldbergSchemaProvider>(sp => sp.GetRequiredService<LuaTools.Infrastructure.Goldberg.ManualSchemaProvider>())
        .AddSingleton<LuaTools.Application.Goldberg.GoldbergSchemaService>()
        // Inventory defs ride the same "steam-webapi" credential — single keyed source, no chain.
        .AddSingleton<LuaTools.Infrastructure.Goldberg.SteamWebApiInventoryProvider>()
        .AddSingleton<LuaTools.Application.Abstractions.IGoldbergInventoryProvider>(sp => sp.GetRequiredService<LuaTools.Infrastructure.Goldberg.SteamWebApiInventoryProvider>())
        // Manual import path: file-picker → validated drop into goldberg-schemas\manual\.
        .AddSingleton<LuaTools.Infrastructure.Goldberg.GoldbergSchemaImporter>();

    /// <summary>Auth, identity and secrets.</summary>
    public static IServiceCollection AddAuthentication(this IServiceCollection services) => services
        .AddSingleton<AuthService>()
        // PORT-001: platform seams first — every service below resolves paths/credentials/registry
        // through these instead of hardcoding %AppData%, DPAPI or RegistryKey.
        .AddSingleton<IPlatformPaths, PlatformPaths>()
        .AddSingleton<IRegistryService>(sp => WindowsRegistryService.Instance)
        .AddSingleton<SecureCredentialStore>() // DPAPI store for provider API keys — SEC-005
        .AddSingleton<ISecureCredentialStore>(sp => sp.GetRequiredService<SecureCredentialStore>())
        .AddSingleton<AnalyticsService>();

    /// <summary>Steam install detection, lua application, unlocker/mode machinery.</summary>
    public static IServiceCollection AddSteamIntegration(this IServiceCollection services)
    {
        services
            // DEBT-004: ONE process-wide journal store. Its live-operation ownership set is what
            // prevents an in-flight install/revert/fix/repair from being misread as a crash; handing
            // each service its own store would make cross-service operations look interrupted.
            .AddSingleton(sp => new LuaTools.Infrastructure.Operations.OperationJournalStore(
                System.IO.Path.Combine(sp.GetRequiredService<IPlatformPaths>().DataDir, "journal")))
            .AddSingleton<SteamService>()
            .AddSingleton<SteamDepotInfo>()
            .AddSingleton<LuaInstaller>()
            .AddSingleton<SteamLibraryService>()
            .AddSingleton<InstallStateRepairService>()
            .AddSingleton<LuaTools.Infrastructure.FileSystem.LaunchOptionEditStore>()
            .AddSingleton<LuaTools.Infrastructure.Platform.LaunchOptionsService>()
            .AddSingleton<UnlockerService>()
            .AddSingleton<SteamlessService>()
            .AddSingleton<SteamAutoCrackService>()
            .AddSingleton<LuaTools.Infrastructure.Processes.EmulatorService>()
            .AddSingleton<LuaTools.Infrastructure.GameData.StatsHelperClient>()
            .AddSingleton<LuaTools.Infrastructure.GameData.GameStatsService>()
            .AddSingleton<LuaTools.Infrastructure.GameData.PlaytimeService>()
            .AddSingleton<LuaTools.Infrastructure.GameData.AchievementIconCache>()
            .AddSingleton<CloudRedirectService>()
            .AddSingleton<PluginInstallerService>()
            .AddSingleton<PluginAddService>()
            .AddSingleton<CompatibilityService>() // PORT-003: preflight vs compatibility.json
            .AddSingleton<LuaTools.Infrastructure.Platform.ManifestReconciler>() // LT-ACF-004
            .AddSingleton<LuaTools.Infrastructure.Configuration.StoreHealthService>() // LT-DATA-002
            .AddSingleton<LuaTools.Infrastructure.Health.HealthService>() // DEBT-001
            .AddSingleton<HttpServerService>()
            .AddSingleton<CefInjectorService>();

        // Hook-loader infrastructure: singleton + hosted service, resolvable both ways.
        services.AddHostedService(sp => sp.GetRequiredService<HttpServerService>());
        services.AddHostedService(sp => sp.GetRequiredService<CefInjectorService>());
        return services;
    }

    /// <summary>CLI-001: single UI-thread marshaller shared by every service that posts to the UI.</summary>
    public static IServiceCollection AddUiThreading(this IServiceCollection services)
    {
        services.AddSingleton<LuaTools.Application.Abstractions.IUiMarshaller, Services.Platform.WpfUiMarshaller>();
        // PORT-001: remaining Windows seams — process exec, URL-scheme registration.
        // (ITrayService is implemented BY MainWindow; it resolves with the window, not here.)
        services.AddSingleton<IProcessRunner, ProcessRunnerService>();
        services.AddSingleton<LuaTools.Application.Abstractions.IProtocolRegistrationService, LuaTools.Infrastructure.Platform.WindowsProtocolRegistrationService>();
        // PORT-001: OS file/folder pickers — ViewModels keep the decision, never construct dialogs.
        services.AddSingleton<LuaTools.Application.Abstractions.IDialogService, Services.Platform.WpfDialogService>();
        // PORT-001: clock + filesystem — small-write/read seams (post-dialog saves, TTL stamps).
        // Full File/Process migration in Services is the Infrastructure split; new code must
        // never touch File/DateTime directly again.
        services.AddSingleton<LuaTools.Application.Abstractions.IClock>(LuaTools.Infrastructure.Time.SystemClock.Instance);
        services.AddSingleton<LuaTools.Application.Abstractions.IFileSystem>(LuaTools.Infrastructure.FileSystem.PhysicalFileSystem.Instance);
        return services;
    }

    /// <summary>The central download queue + its persistence/state machinery (REL-001/002).</summary>
    public static IServiceCollection AddDownloadPipeline(this IServiceCollection services)
    {
        // Central download queue. Singleton + hosted service (same pattern as HttpServerService):
        // the hosted lifetime runs the scheduler pump, and view models resolve the same instance.
        services.AddSingleton<LuaTools.Infrastructure.Downloads.DownloadQueue>(sp => new LuaTools.Infrastructure.Downloads.DownloadQueue(
            sp.GetRequiredService<CacheService>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<LuaTools.Infrastructure.Downloads.DownloadQueue>>(),
            sp.GetRequiredService<LuaTools.Infrastructure.Downloads.QueuePersistence>(),
            sp.GetRequiredService<LuaTools.Application.Abstractions.IUiMarshaller>(),
            jobRebuilder: spec => sp.GetRequiredService<LuaTools.Infrastructure.Downloads.ManifestJobFactory>().RebuildJob(spec),
            strings: sp.GetRequiredService<LuaTools.Application.Abstractions.IAppStrings>(),
            // LT-QUEUE-001: parallelism caps, re-read every pump cycle so settings apply live.
            policySource: () => LuaTools.Infrastructure.Downloads.QueueConcurrencyPolicy.FromSettings(
                sp.GetRequiredService<SettingsService>())));
        services.AddHostedService(sp => sp.GetRequiredService<LuaTools.Infrastructure.Downloads.DownloadQueue>());
        services.AddSingleton<LuaTools.Infrastructure.Downloads.ManifestJobFactory>();
        services.AddSingleton<LuaTools.Infrastructure.Downloads.QueuePersistence>();
        return services;
    }

    /// <summary>View models resolved by pages.</summary>
    public static IServiceCollection AddViewModels(this IServiceCollection services)
    {
        services
            .AddSingleton<AddViewModel>()
            .AddSingleton<SettingsViewModel>()
            .AddSingleton<ManageViewModel>()
            .AddSingleton<GameToolsViewModel>()
            .AddSingleton<BuildsViewModel>()
            .AddTransient<LaunchOptionsViewModel>() // one per dialog
            .AddTransient<DropInstallViewModel>()   // one per page (Home, Add)
            .AddSingleton<HomeViewModel>()
            .AddSingleton<ModeViewModel>()
            .AddSingleton<FixesViewModel>()
            .AddSingleton<DownloadsViewModel>()
            .AddSingleton<PluginViewModel>()
            .AddSingleton<OnboardingViewModel>()
            .AddSingleton<NotificationsViewModel>()
            .AddSingleton<Services.ShortcutService>()
            .AddSingleton<CommandPaletteViewModel>()
            .AddSingleton<ShortcutCheatSheetViewModel>()
            .AddSingleton<MainViewModel>();
        return services;
    }

    /// <summary>Pages resolved by NavigationView via the DI service provider.</summary>
    public static IServiceCollection AddViews(this IServiceCollection services)
    {
        services
            .AddSingleton<HomeView>()
            .AddSingleton<AddView>()
            .AddSingleton<DownloadsView>()
            .AddSingleton<ManageView>()
            .AddSingleton<BuildsView>()
            .AddSingleton<ModeView>()
            .AddSingleton<FixesView>()
            .AddSingleton<PluginView>()
            .AddSingleton<SettingsView>()
            .AddSingleton<NotificationsView>()
            .AddSingleton<MainWindow>();
        return services;
    }
}
