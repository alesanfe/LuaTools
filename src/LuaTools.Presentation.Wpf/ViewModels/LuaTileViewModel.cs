using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using System.Globalization;

namespace LuaTools.Presentation.ViewModels;


/// <summary>One installed lua file (a game added to Steam via config\stplug-in\&lt;appid&gt;.lua).</summary>
public partial class LuaTileViewModel : ObservableObject
{
    // S6444: bound the display-text rewrite.
    private static readonly System.Text.RegularExpressions.Regex YearRewriteRegex =
        new(@"\b(?:19|20)(?<yy>\d{2})\b", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(200));

    public long AppId { get; }
    public string FilePath { get; }
    public DateTime AddedAt { get; }
    // Current culture so the month abbreviation is the user's language ("dic" for es), same
    // compact pattern. Previously InvariantCulture, which forced English month names on everyone.
    public string AddedLabel => string.Format(Resources.Strings.Manage_AddedOn,
        AddedAt.ToString(@"MMM d, \'yy", System.Globalization.CultureInfo.CurrentCulture));

    /// <summary>Steam release date for the card (e.g. "Released Feb 24, 2022"), or "" until details
    /// are cached. Set by <see cref="UpdateReleaseLabel"/> once the appdetails blob is available.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddedReleaseLabel))]
    private string _releaseLabel = "";

    /// <summary>Single-line combined label for the card: "Added … • Released …" (just the Added part
    /// until the release date is known). Keeps both dates on one row so they don't clip the card.</summary>
    public string AddedReleaseLabel =>
        string.IsNullOrEmpty(ReleaseLabel) ? AddedLabel : $"{AddedLabel}  •  {ReleaseLabel}";

    private int _resolving; // 0/1 in-progress guard; retries on later views while Cover is still null
    private bool _nameIsPlaceholder; // cleared once a real name is resolved, so we stop re-fetching

    [ObservableProperty] private string _name;
    [ObservableProperty] private ImageSource? _cover;
    [ObservableProperty] private bool _isSelected;

    /// <summary>Which stored lua this game is currently running ("Default", "Build 18234567", …), shown
    /// on the Builds page's game list. Null on the Manage page, which doesn't display it.</summary>
    [ObservableProperty] private string? _variantBadge;

    /// <summary>Populate <see cref="ReleaseLabel"/> from cached app-details (no-op until they exist).
    /// Shows Steam's own date string ("Released 24 Feb, 2022"); blank for unreleased/unknown.</summary>
    public void UpdateReleaseLabel(SteamAppInfoCache appInfo)
    {
        var data = appInfo.GetFilterData(AppId);
        string? text = data?.ReleaseDateText;
        if (string.IsNullOrWhiteSpace(text)) { ReleaseLabel = ""; return; }

        // Shorten a 4-digit year to 2 digits ("May 26, 2025" → "May 26, '25") to keep the combined
        // line on one row. Leaves non-date wording ("Coming soon") untouched.
        text = YearRewriteRegex.Replace(text, "'${yy}");
        ReleaseLabel = string.Format(Resources.Strings.Manage_Released, text);
    }

    /// <summary>Raised when IsSelected changes so the page can update its selection count/bar.</summary>
    public Action? SelectionChanged { get; set; }
    partial void OnIsSelectedChanged(bool value) => SelectionChanged?.Invoke();

    public LuaTileViewModel(long appId, string filePath, DateTime addedAt, string name, bool nameIsPlaceholder)
    {
        AppId = appId;
        FilePath = filePath;
        AddedAt = addedAt;
        _name = name;
        _nameIsPlaceholder = nameIsPlaceholder;
        // Cover stays blank until resolved: avoids flashing Steam's "Header Capsule" placeholder.
    }

    /// <summary>
    /// For a VISIBLE tile: ensure the cover file (warming if needed), decode off-UI, show it.
    /// Retries on later views while Cover is still null (so transient failures self-heal).
    /// </summary>
    public async Task EnsureResolvedAsync(SteamAppInfoCache appInfo, CoverCache covers)
    {
        // Refresh the release label whenever a card is (re)shown. Its details may have backfilled
        // since the last ApplyFilter pass. Cheap (reads the memoized filter cache).
        if (string.IsNullOrEmpty(ReleaseLabel)) OnUi(() => UpdateReleaseLabel(appInfo));

        if (Cover is not null) return;
        if (Interlocked.Exchange(ref _resolving, 1) == 1) return;
        try
        {
            string? local = await ResolveCoverFileAsync(AppId, appInfo, covers,
                name => { if (_nameIsPlaceholder) SetName(name); });

            // If the cover came from the CDN guess (fast path), the name was never resolved.
            // For a still-placeholder name, fetch appdetails once (throttled, saved to /details).
            if (_nameIsPlaceholder)
            {
                var info = appInfo.GetCached(AppId) ?? await appInfo.ResolveAsync(AppId);
                if (!string.IsNullOrWhiteSpace(info?.Name)) SetName(info.Name);
            }

            if (local is null) return;
            var image = await Task.Run(() => LoadFrozen(local));
            if (image is not null) OnUi(() => Cover = image);
        }
        finally
        {
            Interlocked.Exchange(ref _resolving, 0);
        }
    }

    /// <summary>MAN-001: forget the shown image so EnsureResolvedAsync re-resolves (manual refresh).</summary>
    public void ResetCover() => Cover = null;

    /// <summary>
    /// Ensure the cover image FILE exists on disk (no decode, no UI). Used by the background prefetch
    /// so the visible page can decode instantly. Order: disk → CDN guess → appdetails header_image.
    /// Only flags "no cover" when Steam definitively has none, never on a transient rate-limit.
    /// </summary>
    public static async Task<string?> ResolveCoverFileAsync(
        long appId, SteamAppInfoCache appInfo, CoverCache covers, Action<string>? onName = null)
    {
        string? local = CoverCache.GetLocalPath(appId);
        if (local is not null) return local;
        if (covers.IsKnownMissing(appId)) return null;

        // Fast path: predictable CDN URL. The grey "Header Capsule" placeholder it can serve for newer
        // apps is fingerprinted + rejected by CoverCache, so this falls through to header_image below.
        local = await covers.EnsureAsync(appId, SteamAppInfoCache.GuessHeaderImageUrl(appId));
        if (local is not null) return local;

        // Slow path: appdetails header_image (throttled) + optional name backfill.
        var info = appInfo.GetCached(appId) ?? await appInfo.ResolveAsync(appId);
        if (onName is not null && !string.IsNullOrWhiteSpace(info?.Name)) onName(info.Name);
        if (!string.IsNullOrWhiteSpace(info?.HeaderImage))
            local = await covers.EnsureAsync(appId, info.HeaderImage);

        // info != null means appdetails answered (so an empty header = genuinely no cover).
        // info == null means we couldn't reach it (rate-limited/offline). Don't give up, retry later.
        if (local is null && info is not null) covers.MarkMissing(appId);
        return local;
    }

    /// <summary>Decode a local image file into a frozen, thumbnail-sized bitmap (off-UI, lock-free).</summary>
    private static ImageSource? LoadFrozen(string path)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad; // load fully, release the file handle
            bmp.DecodePixelWidth = 248;                 // tile width. Faster decode, less memory
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null; // unreadable file → leave blank
        }
    }

    private void SetName(string name)
    {
        _nameIsPlaceholder = false; // got a real name. Don't re-resolve
        OnUi(() => Name = name);
    }

    /// <summary>UI-thread seam (B-01): tiles are created with `new` inside VM loops, so constructor
    /// injection is impractical — the marshaller is a static with the WPF default and tests substitute
    /// <see cref="LuaTools.Application.Abstractions.InlineUiMarshaller"/> or a recording fake.</summary>
    public static LuaTools.Application.Abstractions.IUiMarshaller UiMarshaller { get; set; } =
        new Services.Platform.WpfUiMarshaller();

    private static void OnUi(Action action)
    {
        if (UiMarshaller.CheckAccess) action();
        else UiMarshaller.Post(action); // posted, not blocking — callers only fire UI updates
    }

    public bool Matches(string q) =>
        Name.Contains(q, StringComparison.OrdinalIgnoreCase) || AppId.ToString(CultureInfo.InvariantCulture).Contains(q);
}
