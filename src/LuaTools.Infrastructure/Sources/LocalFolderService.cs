using System.Globalization;
using System.IO;
using LuaTools.Application.Abstractions;
using LuaTools.Application.Sources;
using LuaTools.Domain;
using LuaTools.Domain.Downloads;

namespace LuaTools.Infrastructure.Sources;

/// <summary>
/// The permanent local-folder provider: <c>DataDir\sources\local\{appid}\</c> holds files the user
/// dropped in — <c>{appid}.zip</c> (bundle: lua + key.vdf + manifests), <c>{appid}.lua</c>,
/// <c>key.vdf</c>, and <c>{depotid}_{manifestid}.manifest</c> per depot.
/// </summary>
/// <remarks>
/// Unlike manual import (a one-shot "open this file" gesture) this is an indexable provider: the
/// folder is scanned on every resolution, so a file copied in is picked up without a restart. It
/// sits at the very top of the preference order — local bytes beat any network source — and it is
/// code, not a pack: a downloaded pack file must never gain filesystem reach.
/// </remarks>
public sealed class LocalFolderService(IPlatformPaths? paths = null, IFileSystem? fs = null)
    : ILocalFolderSource
{
    /// <summary>The picker row / job-dispatch name — reserved in <see cref="SourceMeta"/>.</summary>
    public const string SourceName = "local-files";

    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;

    /// <summary>Convention root — <c>DataDir\sources\local</c>.</summary>
    public string Root { get; } = Path.Combine(
        (paths ?? new PlatformPaths()).DataDir, "sources", "local");

    /// <inheritdoc/>
    public bool HasGame(long appId) => FindZip(appId) is not null || FindLua(appId) is not null;

    /// <summary><c>local\{appid}\{appid}.zip</c>, or the folder's only .zip.</summary>
    public string? FindZip(long appId)
    {
        var dir = GameDir(appId);
        if (!_fs.DirectoryExists(dir)) return null;
        var exact = Path.Combine(dir, $"{appId}.zip");
        if (_fs.FileExists(exact)) return exact;
        return _fs.EnumerateFiles(dir, "*.zip").FirstOrDefault();
    }

    /// <summary><c>local\{appid}\{appid}.lua</c>, or the folder's only .lua.</summary>
    public string? FindLua(long appId)
    {
        var dir = GameDir(appId);
        if (!_fs.DirectoryExists(dir)) return null;
        var exact = Path.Combine(dir, $"{appId}.lua");
        if (_fs.FileExists(exact)) return exact;
        return _fs.EnumerateFiles(dir, "*.lua").FirstOrDefault();
    }

    /// <summary><c>local\{appid}\{depotid}_{manifestid}.manifest</c> — appid may be null when the
    /// caller resolved none; the flat scan then walks every game folder (bounded by their count).
    /// A {depot}_{manifest} name check is enforced — arbitrary files are never served.</summary>
    public string? FindDepotManifest(long? appId, long depotId, string manifestId)
    {
        string wanted = $"{depotId.ToString(CultureInfo.InvariantCulture)}_{manifestId}.manifest";
        if (appId is { } id)
        {
            var hit = Path.Combine(GameDir(id), wanted);
            return _fs.FileExists(hit) ? hit : null;
        }
        if (!_fs.DirectoryExists(Root)) return null;
        foreach (var dir in _fs.EnumerateDirectories(Root))
        {
            var hit = Path.Combine(dir, wanted);
            if (_fs.FileExists(hit)) return hit;
        }
        return null;
    }

    /// <summary>Stage the game's local content to a temp file for the install pipeline: zip bundle
    /// first (it can carry key.vdf + depot manifests), bare lua otherwise. Throws
    /// <see cref="DownloadAbortedException"/> when the folder has neither — matching the contract
    /// other sources use for "row offered, fetch failed".</summary>
    public Task<DownloadedFile> FetchAsync(long appId, CancellationToken ct = default)
    {
        (string, string)? found = FindZip(appId) is { } zip ? (zip, "zip") : null;
        found ??= FindLua(appId) is { } lua ? (lua, "lua") : null;
        if (found is null)
            throw new DownloadAbortedException($"No local files for appid {appId} under {Root}");

        string staged = Path.Combine(Path.GetTempPath(),
            $"local-files-{appId}-{Guid.NewGuid():N}.{found.Value.Item2}");
        _fs.CopyFile(found.Value.Item1, staged, overwrite: true);
        return Task.FromResult(new DownloadedFile(staged, Path.GetFileName(found.Value.Item1)));
    }

    private string GameDir(long appId) =>
        Path.Combine(Root, appId.ToString(CultureInfo.InvariantCulture));
}
