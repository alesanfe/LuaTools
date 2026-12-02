using System.Text.RegularExpressions;

namespace LuaTools.Infrastructure.Downloads.DepotKeys;

/// <summary>
/// What a usable depot decryption key looks like — the same shape
/// <see cref="DonateKeysService"/> has always enforced (<c>^[a-zA-Z0-9]{64}$</c>). Entries failing
/// this are skipped and counted as malformed; they never reach the keys file.
/// </summary>
public static partial class DepotKeyValidator
{
    [GeneratedRegex(@"^[a-zA-Z0-9]{64}$", RegexOptions.None, 500)]
    private static partial Regex KeyRegex();

    public static bool IsPlausibleKey(string? key) =>
        key is not null && KeyRegex().IsMatch(key);

    /// <summary>Depot ids are positive 64-bit numbers — nothing else is handed to the downloader.</summary>
    public static bool IsValidDepotId(long depotId) => depotId > 0;
}
