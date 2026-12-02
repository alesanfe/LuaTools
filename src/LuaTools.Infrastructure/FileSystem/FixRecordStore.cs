using System.IO;
using System.Text.Json;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.FileSystem;

/// <summary>
/// On-disk layout of a fix's revert record (<c>&lt;installDir&gt;/.luatools-fix/&lt;key&gt;.json</c>).
/// Shared by the apply/revert job code (GUI) and the applied-fix index (here) so both agree on the
/// path scheme — the record format itself is <see cref="DenuvoFixRecord"/> in Domain.
/// </summary>
public static class FixRecordStore
{
    public const string DirName = ".luatools-fix";

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// A fix id can carry `/`, `:`, and other characters that are illegal in a Windows path segment
    /// (e.g. "online-fix:5e01e852-..."). Sanitise it for use as a folder/file name while keeping the
    /// raw id in the record itself.
    /// </summary>
    public static string SafeFixKey(string fixId) =>
        string.Concat(fixId.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));

    /// <summary>Resolve the revert-record path for a given fix inside a game's install folder.</summary>
    public static string GetRecordPath(string installDir, string fixId) =>
        Path.Combine(installDir, DirName, $"{SafeFixKey(fixId)}.json");

    /// <summary>Read a fix's revert record from disk, or null if it doesn't exist.</summary>
    public static DenuvoFixRecord? TryRead(string recordPath, IFileSystem? fs = null)
    {
        fs ??= PhysicalFileSystem.Instance;
        try
        {
            if (!fs.FileExists(recordPath)) return null;
            string json = fs.ReadAllText(recordPath);
            return JsonSerializer.Deserialize<DenuvoFixRecord>(json, JsonOpts);
        }
        catch { return null; }
    }
}
