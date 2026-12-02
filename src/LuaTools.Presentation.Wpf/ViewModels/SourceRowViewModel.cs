using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Domain;
using LuaTools.Presentation.Services;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Sources;
using LuaTools.Application.Abstractions;

namespace LuaTools.Presentation.ViewModels;


public partial class SourceRowViewModel : ObservableObject
{
    private readonly AddViewModel _parent;

    public string Name { get; }
    public string DisplayName { get; }
    public string Status { get; }
    public string? DiscordUrl { get; }
    public bool NeedsKey { get; }

    /// <summary>True when the row's source came from a pack file — fetched straight from the url it
    /// declares, so it never touches lua.tools: no sign-in gate and no daily-usage badge apply.</summary>
    public bool IsPack { get; }

    /// <summary>True for the local-folder provider row — files read straight off disk, same
    /// no-account/no-quota semantics as a pack.</summary>
    public bool IsLocal { get; }

    public bool IsAvailable => string.Equals(Status, "available");
    public string StatusLabel => Status.ToUpperInvariant();

    /// <summary>Hide the status badge when availability is unknown (e.g. a Hubcap row with no key set.
    /// We can't check, so we don't show a misleading badge; the "needs key" hint covers it instead).</summary>
    public bool ShowStatus => !string.Equals(Status, "unknown");

    /// <summary>Hubcap key not configured. Show a hint instead of a download button.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownload))]
    private bool _isLocked;

    [ObservableProperty] private string? _statsText;
    [ObservableProperty] private bool _isSupporter;

    /// <summary>The queue item for this row's in-flight download, if any. The row's progress bar binds
    /// straight through to it, so the queue stays the only owner of download state.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownload))]
    private DownloadItem? _queueItem;

    // Guard against re-queuing from a double-click while the item is still live. The queue's DedupeKey
    // would collapse it anyway; this just keeps the button from looking clickable.
    public bool CanDownload => IsAvailable && !IsLocked && QueueItem?.IsActive != true;

    /// <param name="displayName">
    /// Overrides the source-meta table. A source declared by a pack is not in it and never will be —
    /// its label travels with the declaration.
    /// </param>
    public SourceRowViewModel(AddViewModel parent, string name, string status, string? displayName = null)
    {
        _parent = parent;
        Name = name;
        Status = status;
        var meta = SourceMeta.Get(name);
        DisplayName = displayName ?? meta.DisplayName ?? name;
        DiscordUrl = meta.DiscordUrl;
        NeedsKey = meta.RequiresUserKey;
    }

    public SourceRowViewModel(AddViewModel parent, SourceCandidate c) : this(parent, c.Name, c.Status, c.DisplayName)
    {
        IsLocked = c.Locked;
        IsPack = c.IsPack;
        IsLocal = c.IsLocal;
        StatsText = c.Badge;
    }

    [RelayCommand]
#pragma warning disable IDISP005 // returned DownloadItem is queue-owned and disposed by the queue
    private async Task DownloadAsync() => await _parent.DownloadFromSourceAsync(this);
#pragma warning restore IDISP005

    [RelayCommand]
    private void OpenDiscord()
    {
        if (DiscordUrl is not null)
            SteamService.OpenUrl(DiscordUrl);
    }
}
