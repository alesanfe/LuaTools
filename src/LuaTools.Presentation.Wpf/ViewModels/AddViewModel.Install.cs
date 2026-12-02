using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Domain;
using LuaTools.Presentation.Services;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Infrastructure.FileSystem;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Sources;
using LuaTools.Application.Abstractions;

using System.Globalization;
namespace LuaTools.Presentation.ViewModels;

public sealed partial class AddViewModel : ObservableObject, IDisposable {
    // ── Install + overwrite confirm ─────────────────────────────────

    /// <summary>
    /// The queue's confirmation gate for a manifest whose lua is already installed: show the
    /// before/after diff overlay and block until the user answers. True installs, false discards.
    /// </summary>
    /// <remarks>
    /// <para>Called by <see cref="DownloadQueue"/> from a background thread, so everything here marshals
    /// to the dispatcher. While this is awaited the item has already released its concurrency slot, so
    /// an overlay the user ignores delays only its own install.</para>
    ///
    /// <para><paramref name="appId"/> and <paramref name="gameName"/> are passed in rather than read
    /// from <c>Details</c>: the user can load a different game while this download is in flight, and the
    /// overlay must describe the game that was actually downloaded.</para>
    ///
    /// <para>Only one overlay can be open at a time (there is a single set of overlay properties), so
    /// concurrent confirmations queue behind <c>_confirmGate</c>.</para>
    /// </remarks>
    private async Task<bool> ConfirmOverwriteAsync(
        DownloadedFile file, long appId, string gameName, CancellationToken ct)
    {
        // No existing lua → nothing to confirm against, install straight away.
        string? existing = _installer.ReadInstalledLua(appId);
        if (existing is null) return true;

        await _confirmGate.WaitAsync(ct);
        try
        {
            var oldLua = LuaFileParser.Parse(existing, appId);
            var newLua = ExtractLuaFromZip(_fs, file.FilePath, appId);
            if (newLua is null) return true; // can't diff (bare lua / unreadable zip) → just install

            var diff = LuaFileParser.Diff(oldLua, newLua);
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            await _ui.PostAsync(() => PresentOverwriteOverlayAsync(diff, appId, gameName, tcs));

            // Cancelling the download while the overlay is open closes it and declines.
            await using var reg = ct.Register(() => tcs.TrySetResult(false));
            bool answer = await tcs.Task;

            await _ui.PostAsync(() =>
            {
                if (ReferenceEquals(_pendingConfirm, tcs))
                {
                    _pendingConfirm = null;
                    IsConfirmingOverwrite = false;
                }
            });
            return answer;
        }
        finally
        {
            _confirmGate.Release();
        }
    }

    [RelayCommand]
    private void ConfirmOverwrite()
    {
        IsConfirmingOverwrite = false;
        _pendingConfirm?.TrySetResult(true);
    }

    // Populate the overlay on the UI thread: diff rows, caption, then lazily resolve any DLC rows
    // still showing a bare id via appdetails and rebuild the rows once names arrive.
    private async Task PresentOverwriteOverlayAsync(
        LuaDiff diff, long appId, string gameName, TaskCompletionSource<bool> tcs)
    {
        // Names from caches + one steamcmd call (cached per app) → real names, sizes, OS, language.
        await _appList.EnsureLoadedAsync();
        _depotsById = await BuildDepotLookupAsync(appId);
        DiffAdded = diff.Added.Select(ToDiffRow).ToList();
        DiffRemoved = diff.Removed.Select(ToDiffRow).ToList();
        ConfirmTitle = string.Format(Resources.Strings.Add_Confirm_Replace, gameName);
        ConfirmNoChanges = diff.HasChanges ? null : Resources.Strings.Add_Confirm_NoChanges;
        _pendingConfirm = tcs;
        IsConfirmingOverwrite = true;

        var unnamed = diff.Added.Concat(diff.Removed)
            .Where(e => DiffDisplayName(e) is null)
            .Select(e => e.Id).Distinct().ToList();
        if (unnamed.Count > 0)
        {
            await Parallel.ForEachAsync(unnamed, new ParallelOptions { MaxDegreeOfParallelism = 4 },
                async (id, _) => await _appInfo.ResolveAsync(id, CancellationToken.None));
            if (IsConfirmingOverwrite && ReferenceEquals(_pendingConfirm, tcs))
            {
                DiffAdded = diff.Added.Select(ToDiffRow).ToList();
                DiffRemoved = diff.Removed.Select(ToDiffRow).ToList();
            }
        }
    }

    [RelayCommand]
    private void CancelOverwrite()
    {
        IsConfirmingOverwrite = false;
        _pendingConfirm?.TrySetResult(false);
    }

    /// <summary>Fetch the app's depots from steamcmd (cached) and index by depot id + dlcappid.</summary>
    private async Task<IReadOnlyDictionary<long, ContentDepot>> BuildDepotLookupAsync(long appId)
    {
        var map = new Dictionary<long, ContentDepot>();
        var info = await _depotInfo.GetAsync(appId, CancellationToken.None);
        if (info is null) return map;
        foreach (var d in info.Depots)
        {
            map[d.Id] = d;
            if (d.DlcAppId is { } dlc) map[dlc] = d;
        }
        return map;
    }

    /// <summary>Real Steam name for a lua entry (DLC name from caches, or lua comment); null if unknown.</summary>
    private string? DiffDisplayName(LuaEntry e)
    {
        var d = _depotsById.GetValueOrDefault(e.Id);
        if (d?.DlcAppId is { } dlc)
        {
            string? steamName = _appList.GetName(dlc) ?? _appInfo.GetCached(dlc)?.Name;
            if (steamName is not null) return steamName;
        }
        return _appList.GetName(e.Id) ?? _appInfo.GetCached(e.Id)?.Name ?? e.Comment;
    }

    /// <summary>Enriched diff row: real name + "id · size · OS · lang" + DLC/SHARED chip + SteamDB link.</summary>
    private DiffRow ToDiffRow(LuaEntry e)
    {
        var d = _depotsById.GetValueOrDefault(e.Id);
        bool isDlc = d?.IsDlc ?? false;
        bool isShared = d?.IsShared ?? false;

        string fallback;
        if (isDlc)
            fallback = string.Format(Resources.Strings.Manage_DlcName, d!.DlcAppId);
        else if (isShared)
            fallback = Resources.Strings.Manage_SharedDepot;
        else
            fallback = e.HasKey
                ? Resources.Strings.Manage_Depot
                : string.Format(CultureInfo.CurrentCulture, Resources.Strings.Manage_DlcName, e.Id);
        string title = DiffDisplayName(e) ?? fallback;

        var meta = new List<string> { e.Id.ToString(CultureInfo.InvariantCulture) };
        if (d is { Size: > 0 }) meta.Add(FormatSize(d.Size));
        if (!string.IsNullOrWhiteSpace(d?.Os)) meta.Add(PrettyOs(d.Os));
        if (!string.IsNullOrWhiteSpace(d?.Language)) meta.Add(d.Language);

        string url = d?.DlcAppId is { } dlcId
            ? $"https://steamdb.info/app/{dlcId}/"
            : $"https://steamdb.info/depot/{e.Id}/";

        return new DiffRow(title, string.Join("  ·  ", meta), isDlc, isShared, url);
    }

    [RelayCommand]
    private static void OpenSteamDb(DiffRow row) => SteamService.OpenUrl(row.SteamDbUrl);

    private static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "";
        double gb = bytes / 1024d / 1024d / 1024d;
        if (gb >= 1) return $"{gb:0.##} GB";
        return $"{bytes / 1024d / 1024d:0.#} MB";
    }

    private static string PrettyOs(string os) => os switch
    {
        "windows" => "Windows",
        "macos" or "macosx" => "macOS",
        "linux" => "Linux",
        _ => os
    };

    /// <summary>Extract the .lua from a manifest archive and parse it (without installing).
    /// A bare-lua download (no archive wrapper) is parsed directly so the overwrite-diff still
    /// works for those sources. Content-sniffed via ArchiveReader — .zip and .7z both work.</summary>
    private static LuaContents? ExtractLuaFromZip(IFileSystem fs, string filePath, long appId)
    {
        try
        {
            using var reader = ArchiveReader.Open(filePath);
            var luaEntry = reader.Entries.FirstOrDefault(e =>
                !e.IsDirectory && e.LeafName.EndsWith(".lua", StringComparison.OrdinalIgnoreCase));
            if (luaEntry is null) return null;

            string tmp = Path.Combine(Path.GetTempPath(), $"luatools_diff_{appId}_{Guid.NewGuid():N}.lua");
            try
            {
                using var dst = fs.CreateFile(tmp);
                ArchiveEntryIO.CopyBounded(luaEntry, dst, maxBytes: 32L * 1024 * 1024);
                return LuaFileParser.Parse(tmp, appId);
            }
            finally { try { fs.DeleteFile(tmp); } catch { /* temp cleanup best-effort */ } }
        }
        catch (ExtractionException)
        {
            // Not a readable archive — could be a bare .lua download; try parsing it directly.
            try { return LuaFileParser.Parse(filePath, appId); }
            catch { return null; }
        }
        catch { return null; }
    }

    /// <summary>The install banner's "Reveal" → open this game in the Manage detail view.</summary>
    [RelayCommand]
    private void RevealInstalled()
    {
        if ((_installedAppId ?? Details?.AppId) is { } appId) NavigateToGame?.Invoke(appId);
    }
}
