using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.FileSystem;

namespace LuaTools.Infrastructure.Downloads.DepotKeys;

/// <summary>
/// LT-DL-TOKEN-001: resolves the PICS access token an installed lua carries for its app —
/// the same source the kernel reads (addtoken in config/stplug-in/&lt;appid&gt;.lua) with the
/// same semantics BST applies in Hooks_NetPacket: injected into product-info requests for apps
/// whose metadata anonymous PICS won't serve. Pure resolution, no application logic — the caller
/// decides when a token may leave the machine (currently: DepotDownloaderMod's -apptoken retry).
/// </summary>
public static class LuaAppTokenResolver
{
    /// <summary>The kernel-valid token for <paramref name="appId"/> in the installed lua, or null
    /// when the lua is absent/unparseable/carries none — the common case, never an error.</summary>
    public static ulong? Resolve(IFileSystem fs, string? stPlugInDir, long appId)
    {
        try
        {
            if (stPlugInDir is not { } dir) return null;
            string lua = Path.Combine(dir, $"{appId}.lua");
            if (!fs.FileExists(lua)) return null;
            if (LuaFileParser.Parse(lua, appId, fs) is not { } parsed) return null;
            return parsed.DepotTokens.TryGetValue(appId, out ulong token) ? token : null;
        }
        catch { return null; }
    }
}
