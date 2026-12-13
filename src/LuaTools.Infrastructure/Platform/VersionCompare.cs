using System;
using System.Globalization;

namespace LuaTools.Infrastructure.Platform;

/// <summary>
/// INT-002: ordering compare for dotted version tags ("1.1.3", "v1.1.1-fork.2"). Numeric
/// segments compare numerically; a leading 'v' and any build metadata ("+commit") are ignored;
/// pre-release suffixes ("-fork.2") compare ordinally after the numeric core, with a release
/// (no suffix) sorting above any pre-release of the same core. Returns null when either tag
/// carries no numeric core at all — callers must fail closed rather than guess.
/// </summary>
public static class VersionCompare
{
    /// <summary>Negative when <paramref name="a"/> is older, positive when newer, zero when equal.</summary>
    public static int? Compare(string a, string b)
    {
        if (!TryParseCore(a, out long[]? ac, out string apre)) return null;
        if (!TryParseCore(b, out long[]? bc, out string bpre)) return null;

        int len = Math.Max(ac!.Length, bc!.Length);
        for (int i = 0; i < len; i++)
        {
            long av = i < ac.Length ? ac[i] : 0;
            long bv = i < bc.Length ? bc[i] : 0;
            if (av != bv) return av < bv ? -1 : 1;
        }

        // Same numeric core: release > pre-release; two pre-releases compare ordinally.
        if (apre.Length == 0 && bpre.Length == 0) return 0;
        if (apre.Length == 0) return 1;
        if (bpre.Length == 0) return -1;
        return string.CompareOrdinal(apre, bpre);
    }

    /// <summary>True when <paramref name="current"/> satisfies the <paramref name="required"/> floor.
    /// Unparseable input on either side returns false — the gate fails closed.</summary>
    public static bool MeetsMinimum(string current, string required)
    {
        return Compare(current, required) is >= 0;
    }

    private static bool TryParseCore(string tag, out long[]? core, out string preRelease)
    {
        core = null;
        preRelease = "";
        string s = tag.Trim();
        int plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];
        int dash = s.IndexOf('-');
        if (dash >= 0)
        {
            preRelease = s[(dash + 1)..];
            s = s[..dash];
        }
        s = s.TrimStart('v', 'V');
        if (s.Length == 0) return false;

        string[] parts = s.Split('.');
        var nums = new long[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out nums[i]))
                return false;
        }
        core = nums;
        return true;
    }
}
