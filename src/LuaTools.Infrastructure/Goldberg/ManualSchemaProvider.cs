using System.Text.Json;
using LuaTools.Application.Abstractions;
using LuaTools.Domain;
using LuaTools.Infrastructure.FileSystem;
using LuaTools.Infrastructure.Time;

namespace LuaTools.Infrastructure.Goldberg;

/// <summary>
/// Last link: a schema the user imported by hand. Reads
/// <c>{DataDir}\goldberg-schemas\manual\{appid}.json</c> — drop the file (bare schema JSON or
/// a raw GetSchemaForGame response; both pass <see cref="GoldbergSchemaValidator"/>) and the
/// next lookup picks it up with zero network.
/// </summary>
public sealed class ManualSchemaProvider : IGoldbergSchemaProvider
{
    private readonly string _dir;
    private readonly IFileSystem _fs;
    private readonly IClock _clock;

    public ManualSchemaProvider(IPlatformPaths paths, IFileSystem? fs = null, IClock? clock = null)
    {
        _dir = GoldbergSchemaCache.ManualDir(GoldbergSchemaCache.DefaultDir(paths));
        _fs = fs ?? PhysicalFileSystem.Instance;
        _clock = clock ?? SystemClock.Instance;
    }

    internal ManualSchemaProvider(string manualDir, IFileSystem? fs = null, IClock? clock = null)
    {
        _dir = manualDir;
        _fs = fs ?? PhysicalFileSystem.Instance;
        _clock = clock ?? SystemClock.Instance;
    }

    public string Source => "manual";
    public bool RequiresCredentials => false;

    public async Task<GoldbergSchemaResult> GetSchemaAsync(long appId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string path = Path.Combine(_dir, $"{appId}.json");
        if (!_fs.FileExists(path))
            return GoldbergSchemaResult.Missing(GoldbergSchemaStatus.UnavailableNotFound, Source);

        string json;
        try { json = await _fs.ReadAllTextAsync(path, ct).ConfigureAwait(false); }
        catch { return Missing(GoldbergSchemaStatus.UnavailableNotFound); }

        if (!GoldbergSchemaValidator.IsCompleteSchema(json))
            return Missing(GoldbergSchemaStatus.InvalidSchema);

        // The file's own write time is the honest "when obtained" — there is no fetch event.
        DateTimeOffset fetched;
        try { fetched = new DateTimeOffset(_fs.GetLastWriteTimeUtc(path), TimeSpan.Zero); }
        catch { fetched = _clock.UtcNow; }
        return GoldbergSchemaResult.Hit(
            GoldbergSchemaStatus.AvailableManualImport, json, Source, fetched);
    }

    private GoldbergSchemaResult Missing(GoldbergSchemaStatus status) =>
        GoldbergSchemaResult.Missing(status, Source);
}
