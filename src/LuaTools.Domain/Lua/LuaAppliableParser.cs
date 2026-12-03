using System.Globalization;
using System.Text.RegularExpressions;

namespace LuaTools.Domain.Lua;

/// <summary>
/// LT-UNLOCK-017: extracts typed values from addtoken/setStat/setETicketUrl lines — but ONLY the
/// lines the kernel would actually apply (same rules as <see cref="LuaKernelValidator"/>). That
/// makes the model truthful by construction: what it reports is what the kernel will do, never
/// what the file merely says. Dead lines are not dropped silently — LuaKernelValidator surfaces
/// them as issues — they just don't belong in the applied-state model.
/// Values here are delivery/configuration metadata published openly in vault luas (depot tokens,
/// stats steamids, endpoint URLs), not user credential material — contrast setAppTicket et al.,
/// which stay metadata-only-and-blocked.
/// </summary>
public static partial class LuaAppliableParser
{
    private const long UInt32Max = 4294967295L;

    [GeneratedRegex(@"^\s*(?<comment>--\s*)?(?<fn>addtoken|setstat|seteticketurl)\s*\((?<args>[^)]*)\)",
        RegexOptions.IgnoreCase | RegexOptions.None, 500)]
    private static partial Regex CallLine();

    [GeneratedRegex(@"^\s*(?<num>-?\d+)")]
    private static partial Regex LeadingInteger();

    [GeneratedRegex(@"""(?<str>[^""]*)""")]
    private static partial Regex StringArg();

    /// <summary>Extract the kernel-appliable configuration data from <paramref name="luaText"/>.</summary>
    public static LuaAppliableData Extract(string luaText)
    {
        var tokens = new Dictionary<long, ulong>();
        var stats = new Dictionary<long, ulong>();
        var urls = new List<string>();

        var lines = luaText.Split('\n');
        foreach (string rawLine in lines)
        {
            var m = CallLine().Match(rawLine);
            if (!m.Success || m.Groups["comment"].Success) continue;

            string fn = m.Groups["fn"].Value.ToLowerInvariant();
            string args = m.Groups["args"].Value;
            var strings = StringArg().Matches(args);

            if (fn == "seteticketurl")
            {
                // Kernel stores any string verbatim; "" disables. No validation to mirror.
                if (strings.Count > 0 && strings[0].Groups["str"].Value.Length > 0)
                    urls.Add(strings[0].Groups["str"].Value);
                continue;
            }

            var num = LeadingInteger().Match(args);
            if (!num.Success) continue;
            if (!long.TryParse(num.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long appId)) continue;
            if (appId < 0 || appId > UInt32Max) continue;
            if (strings.Count == 0) continue;
            string value = strings[0].Groups["str"].Value;
            if (!LuaKernelValidator.IsStrictUInt64(value)) continue;
            ulong parsed = ulong.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);

            if (fn == "addtoken") tokens[appId] = parsed;       // kernel: AccessTokenSet[appId] = token (last wins)
            else if (fn == "setstat") stats[appId] = parsed;    // kernel: StatSteamIdSet[appId] = steamId (last wins)
        }

        return new LuaAppliableData(tokens, stats, urls);
    }
}
