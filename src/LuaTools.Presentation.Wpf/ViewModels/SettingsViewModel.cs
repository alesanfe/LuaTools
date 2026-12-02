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

public partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settings;
    private readonly AuthService _auth;
    private readonly SteamService _steam;
    private readonly HubcapService _hubcap;
    private readonly DiagnosticsService _diagnostics;
    private readonly LuaTools.Application.Abstractions.IVaultAdmin _vault;
    private readonly CacheRegistry _cacheRegistry;
    private readonly LuaTools.Application.Abstractions.IDialogService _dialogs;
    private readonly LuaTools.Application.Abstractions.IRegistryService _registry;
    private readonly LuaTools.Application.Abstractions.IFileSystem _fs;
    private readonly LuaTools.Application.Abstractions.IClock _clock;
    private readonly ConnectivityGate _net;
    private readonly SourcePackRegistry? _packs;
    private readonly Infrastructure.Network.ProviderRegistry? _providers;
    private readonly Infrastructure.Network.ProviderFeedMonitor? _feedMonitor;
    private readonly Infrastructure.Configuration.StoreHealthService? _storeHealth;

    [ObservableProperty] private string? _displayName;
    [ObservableProperty] private string? _email;
    [ObservableProperty] private string? _avatarUrl;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRealUser))]
    private bool _isGuest = true;

    public bool IsRealUser => !IsGuest;

}
