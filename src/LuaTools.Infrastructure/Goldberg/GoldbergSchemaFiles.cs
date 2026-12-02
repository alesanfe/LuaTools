using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using LuaTools.Application.Abstractions;

namespace LuaTools.Infrastructure.Goldberg;

/// <summary>
/// Writes the schema-derived files into a fresh <c>steam_settings/</c> folder:
/// <c>achievements.json</c> (the array shape upstream Goldberg, the GBE fork and
/// SteamAutoCrack all emit) plus the staged <c>achievement_images/</c> files.
/// </summary>
/// <remarks>
/// Honest scope — two deliberate absences:
/// <list type="bullet">
///   <item><b>stats.txt is NOT written.</b> Goldberg defines stat types as
///   <c>NAME=int|float|avgrate=default</c>, but the Web API schema exposes only
///   name/defaultvalue — the type lives in the VDF schema binary no keyless source
///   reaches (§5g). A guessed type can corrupt games that write float/avgrate stats;
///   Goldberg's absent-file default ("stat doesn't exist until the game writes it")
///   is strictly safer. SAC ships the same effective nothing — its stats.json is a
///   file upstream Goldberg never reads.</item>
///   <item><b>Icon paths only when the image was actually staged.</b> A missing download
///   writes an empty icon field (blank image in the overlay) rather than a dangling
///   <c>achievement_images/</c> reference.</item>
/// </list>
/// </remarks>
internal static class GoldbergSchemaFiles
{
    /// <summary>Write achievements.json + copy staged icons. No-op when the schema has
    /// no achievements or fails to parse — the emu runs fine with the file absent.</summary>
    public static void Write(string settingsDir, string? schemaJson, string? iconDir,
        string language, IFileSystem fs)
    {
        var data = GoldbergSchemaParser.TryParse(schemaJson, language);
        if (data is null || data.Achievements.Count == 0) return;

        var icons = iconDir is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : GoldbergSchemaParser.PlanIconFiles(data);

        var array = new JsonArray();
        var needed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in data.Achievements)
        {
            string? icon = LocalIcon(a.IconUrl, icons, iconDir, fs, needed);
            string? iconGray = LocalIcon(a.IconGrayUrl, icons, iconDir, fs, needed);
            array.Add(new JsonObject
            {
                ["name"] = a.Name,
                ["displayName"] = a.DisplayName,
                ["description"] = a.Description,
                ["hidden"] = a.Hidden ? 1 : 0,
                ["icon"] = icon ?? "",
                ["icongray"] = iconGray ?? "",
            });
        }

        fs.WriteAllText(Path.Combine(settingsDir, "achievements.json"),
            array.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }));

        if (needed.Count > 0 && iconDir is not null)
        {
            string imagesDir = Path.Combine(settingsDir, "achievement_images");
            fs.CreateDirectory(imagesDir);
            foreach (string file in needed)
            {
                try
                {
                    string src = Path.Combine(iconDir, file);
                    if (fs.FileExists(src))
                        fs.CopyFile(src, Path.Combine(imagesDir, file), overwrite: true);
                }
                catch { /* one bad icon never blocks the rest — cosmetic only */ }
            }
        }
    }

    /// <summary>The <c>achievement_images/{file}</c> reference for one icon URL — only
    /// when the staged file exists on disk. Marks the file as needed for copying.</summary>
    private static string? LocalIcon(string? url,
        IReadOnlyDictionary<string, string> icons, string? iconDir, IFileSystem fs,
        HashSet<string> needed)
    {
        if (url is null || iconDir is null || !icons.TryGetValue(url, out var file)) return null;
        if (!fs.FileExists(Path.Combine(iconDir, file))) return null;
        needed.Add(file);
        return $"achievement_images/{file}";
    }
}
