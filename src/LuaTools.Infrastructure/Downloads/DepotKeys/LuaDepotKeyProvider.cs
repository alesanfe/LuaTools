using System.IO;
using LuaTools.Domain.Depots;

namespace LuaTools.Infrastructure.Downloads.DepotKeys;

/// <summary>
/// Keys from the lua files LuaTools itself installed (<c>config\stplug-in\&lt;appid&gt;.lua</c>).
/// Highest priority — a key the user explicitly placed outranks whatever Steam's config carries.
/// Disabled entries count too: a depot switched off on the Depots page still has a valid key.
/// </summary>
public sealed class LuaDepotKeyProvider(SteamService steam, IFileSystem? fs = null) : IDepotKeyProvider
{
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;

    public string Id => "lua";
    public int Priority => 10;

    public DepotKeyResolution Resolve(long appId)
    {
        try
        {
            if (steam.StPlugInDir is not { } dir)
                return DepotKeyResolution.Empty(DepotKeySourceStatus.Unavailable, "no stplug-in dir");
            string lua = Path.Combine(dir, $"{appId}.lua");
            if (!_fs.FileExists(lua))
                return DepotKeyResolution.Empty(DepotKeySourceStatus.Unavailable, $"no {appId}.lua");

            if (LuaFileParser.Parse(lua, appId, _fs) is not { } parsed)
                return DepotKeyResolution.Empty(DepotKeySourceStatus.Malformed, "lua parse failed");

            var keys = new Dictionary<long, string>();
            int malformed = 0;
            foreach (var e in parsed.Entries.Concat(parsed.DisabledEntries))
            {
                if (e.Key is not { Length: > 0 } key) continue;
                if (!DepotKeyValidator.IsValidDepotId(e.Id) || !DepotKeyValidator.IsPlausibleKey(key))
                {
                    malformed++;
                    continue;
                }
                keys[e.Id] = key;
            }
            return new DepotKeyResolution(keys, DepotKeySourceStatus.Ok,
                malformed > 0 ? $"{malformed} malformed entr(ies) skipped" : null);
        }
        catch (Exception ex)
        {
            return DepotKeyResolution.Empty(DepotKeySourceStatus.Malformed,
                $"lua read failed: {ex.GetType().Name}");
        }
    }
}
