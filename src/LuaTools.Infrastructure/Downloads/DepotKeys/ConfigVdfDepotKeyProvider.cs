using System.Globalization;
using System.IO;
using LuaTools.Domain.Depots;

namespace LuaTools.Infrastructure.Downloads.DepotKeys;

/// <summary>
/// Keys Steam itself wrote into <c>config\config.vdf</c> — depots the user's own client already
/// decrypted. Fallback after the lua provider. Reading is consented via
/// <see cref="SettingsService.LocalDepotKeys"/> (default ON; OFF → Disabled, nothing is read).
/// </summary>
public sealed class ConfigVdfDepotKeyProvider(
    SteamService steam, SettingsService? settings = null, IFileSystem? fs = null) : IDepotKeyProvider
{
    private readonly IFileSystem _fs = fs ?? PhysicalFileSystem.Instance;

    public string Id => "config-vdf";
    public int Priority => 20;

    public DepotKeyResolution Resolve(long appId)
    {
        if (settings is { LocalDepotKeys: false })
            return DepotKeyResolution.Empty(DepotKeySourceStatus.Disabled, "disabled by user setting");

        try
        {
            if (steam.EffectivePath is not { } root)
                return DepotKeyResolution.Empty(DepotKeySourceStatus.Unavailable, "steam not found");
            string vdf = Path.Combine(root, "config", "config.vdf");
            if (!_fs.FileExists(vdf))
                return DepotKeyResolution.Empty(DepotKeySourceStatus.Unavailable, "no config.vdf");

            var keys = new Dictionary<long, string>();
            int malformed = 0;
            foreach (var (depot, key) in DonateKeysService.ExtractKeys(_fs.ReadAllText(vdf)))
            {
                if (!long.TryParse(depot, CultureInfo.InvariantCulture, out long id)
                    || !DepotKeyValidator.IsValidDepotId(id))
                {
                    malformed++;
                    continue;
                }
                if (!keys.ContainsKey(id)) keys[id] = key; // first occurrence wins within the file
            }
            return new DepotKeyResolution(keys, DepotKeySourceStatus.Ok,
                malformed > 0 ? $"{malformed} malformed entr(ies) skipped" : null);
        }
        catch (Exception ex)
        {
            return DepotKeyResolution.Empty(DepotKeySourceStatus.Malformed,
                $"config.vdf read failed: {ex.GetType().Name}");
        }
    }
}
