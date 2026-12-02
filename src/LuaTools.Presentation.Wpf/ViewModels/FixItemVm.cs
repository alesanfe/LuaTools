using System.Globalization;
using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Presentation.Services;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Domain.Downloads;

namespace LuaTools.Presentation.ViewModels;


/// <summary>One fix (release) in the per-game flyout.</summary>
/// <param name="source">Where the payload lives: null/"lua.tools" for the backend R2, "ryuu" or
/// "manifestdex" for a keyed external provider (Href then carries its catalog href / pseudo-href).</param>
/// <param name="href">The provider's catalog href for keyed sources.</param>
/// <param name="keyAvailable">Whether the credential the keyed source needs is configured. Locked
/// rows render disabled with a needs-key hint.</param>
public partial class FixItemVm(DenuvoFix f, string? source = null, string? href = null,
    bool keyAvailable = true) : ObservableObject
{
    public string Id { get; } = f.Id;
    public string Title { get; } = f.Title;
    public string? Description { get; } = f.Description;
    public IReadOnlyList<DenuvoTag> Tags { get; } = f.Tags;
    public bool HasManifest { get; } = f.HasManifest;
    public bool HasFix { get; } = f.HasFix;
    public string? ManifestFilename { get; } = f.ManifestFilename;
    public string? FixFilename { get; } = f.FixFilename;
    public string DateLabel { get; } = FormatDate(f.CreatedAt);

    /// <summary>Provider the download dispatches to: null → lua.tools, "ryuu"/"manifestdex" → the
    /// matching keyed service in ManifestJobFactory.</summary>
    public string? Source { get; } = source;
    public string? Href { get; } = href;

    /// <summary>Keyed source without its credential configured — the row shows but can't run.</summary>
    public bool Locked { get; } = source is not null && !keyAvailable;

    /// <summary>In-flight queue items for this fix's two slots. The buttons and their progress bars bind
    /// straight through, so the shared queue stays the only owner of download state.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownloadManifest))]
    private DownloadItem? _manifestItem;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownloadFix))]
    private DownloadItem? _fixItem;

    /// <summary>
    /// Whether the game is installed on disk. Only the FIX slot cares: it extracts a zip into the game
    /// folder, so with no folder there is nothing to apply. The MANIFEST slot installs a lua and works
    /// whether or not the game is installed.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownloadFix), nameof(FixHint))]

    private bool _gameInstalled;

    /// <summary>True when the fix has been applied (its revert record exists on disk). Drives the Revert button.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasApplied), nameof(CanDownloadFix), nameof(FixHint))]
    private bool _isApplied;

    public bool HasApplied => IsApplied;

    public bool CanDownloadManifest => HasManifest && ManifestItem?.IsActive != true;
    public bool CanDownloadFix => HasFix && !Locked && GameInstalled && !IsApplied && FixItem?.IsActive != true;

    /// <summary>Why the Fix button is greyed out, or null when it isn't. A null ToolTip shows nothing,
    /// so this doubles as the "should there be a tooltip at all" test.</summary>
    public string? FixHint
    {
        get
        {
            if (Locked) return Resources.Strings.Fixes_Locked_Hint;
            if (IsApplied) return Resources.Strings.Fixes_Applied_Hint;
            return GameInstalled ? null : Resources.Strings.Fixes_NotInstalled_Hint;
        }
    }

    private static string FormatDate(string? iso) =>
        DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.UtcDateTime.ToString("d MMM yyyy", CultureInfo.InvariantCulture) : "";
}
