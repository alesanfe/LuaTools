using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace LuaTools.Domain.Lua;

/// <summary>
/// Appid/buildid parsing from lua file names. <c>&lt;appid&gt;.lua</c> tracks latest;
/// <c>&lt;appid&gt;_&lt;buildid&gt;.lua</c> pins a specific build — the file name is the ONLY
/// place build identity comes from, whether it's a staged download (which keeps the server's
/// Content-Disposition name) or an entry inside a zip.
/// </summary>
public static partial class LuaFileNames
{
    private static readonly Regex StemNumberRegex = new(@"^\s*(?<num>\d+)", RegexOptions.None, TimeSpan.FromMilliseconds(200));

    [GeneratedRegex(@"^\s*\d+_(?<num>\d+)\s*$", RegexOptions.None, 500)]
    private static partial Regex BuildIdRegex();

    /// <summary>
    /// The appid a dropped .lua/.zip represents, taken from the leading digits of its file name.
    /// Tolerates the browser's duplicate suffix and similar, e.g. "3768760 (1).lua" → 3768760.
    /// </summary>
    public static long? AppIdFromFileName(string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        var m = StemNumberRegex.Match(stem);
        return m.Success && long.TryParse(m.Groups["num"].Value, CultureInfo.InvariantCulture, out long id) ? id : null;
    }

    /// <summary>
    /// The Steam build id a lua file name declares (<c>&lt;appid&gt;_&lt;buildid&gt;.lua</c>), or null for
    /// a plain <c>&lt;appid&gt;.lua</c>.
    /// </summary>
    public static string? BuildIdFromFileName(string path)
    {
        var m = BuildIdRegex().Match(Path.GetFileNameWithoutExtension(path));
        return m.Success ? m.Groups["num"].Value : null;
    }
}
