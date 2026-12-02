using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.FileSystem;

namespace LuaTools.Infrastructure.Goldberg;

/// <summary>
/// UI-facing half of <see cref="ManualSchemaProvider"/>: validates a user-picked JSON with the
/// same <see cref="GoldbergSchemaValidator"/> the provider applies on read, then drops it at
/// <c>{DataDir}\goldberg-schemas\manual\{appid}.json</c>. Import never hits the network — the
/// file IS the schema (bare or raw GetSchemaForGame response).
/// </summary>
public sealed class GoldbergSchemaImporter(IPlatformPaths paths, IFileSystem? fs = null)
{
    private readonly IPlatformPaths _paths = paths;
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;

    public SchemaImportStatus Import(long appId, string sourcePath)
    {
        string json;
        try { json = _fs.ReadAllText(sourcePath); }
        catch { return SchemaImportStatus.SourceUnreadable; }

        if (!GoldbergSchemaValidator.IsCompleteSchema(json))
            return SchemaImportStatus.InvalidSchema;

        string dir = GoldbergSchemaCache.ManualDir(GoldbergSchemaCache.DefaultDir(_paths));
        _fs.CreateDirectory(dir);
        _fs.WriteAllText(Path.Combine(dir, $"{appId}.json"), json);
        return SchemaImportStatus.Imported;
    }
}
