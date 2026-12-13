using System.Globalization;
using System.Text.RegularExpressions;

namespace LuaTools.Domain.Lua;

/// <summary>
/// LT-UNLOCK-017: kernel-exact validation of the lua calls BST applies — addtoken/setStat today,
/// shaped so the executable pair can join later. Mirrors LuaConfig.cpp + OSTPlatform::Numbers:
/// the kernel parses unsigned decimals with std::from_chars in strict mode (full-string, no sign,
/// no whitespace, overflow rejected) and range-checks appids against uint32. A call that fails is
/// a silent no-op: one log line at most (addtoken without a second argument fails WITHOUT even
/// that), so nothing in the kernel ever tells the user their token or stat override never applied.
/// This validator makes those dead lines visible BEFORE install. Pure text analysis — no values
/// are stored beyond what the issue record carries (shape only).
/// </summary>
public static partial class LuaKernelValidator
{
    private const long UInt32Max = 4294967295L;

    [GeneratedRegex(@"^\s*(?<comment>--\s*)?(?<fn>addtoken|setstat)\s*\((?<args>[^)]*)\)",
        RegexOptions.IgnoreCase | RegexOptions.None, 500)]
    private static partial Regex CallLine();

    [GeneratedRegex(@"^\s*(?<num>-?\d+)")]
    private static partial Regex LeadingInteger();

    [GeneratedRegex(@"""(?<str>[^""]*)""")]
    private static partial Regex StringArg();

    /// <summary>Validate every addtoken/setStat call line in <paramref name="luaText"/>.</summary>
    public static IReadOnlyList<LuaKernelIssue> Validate(string luaText)
    {
        var issues = new List<LuaKernelIssue>();
        var lines = luaText.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var m = CallLine().Match(lines[i]);
            if (!m.Success || m.Groups["comment"].Success) continue;

            string fn = m.Groups["fn"].Value.ToLowerInvariant();
            string args = m.Groups["args"].Value;
            ValidateCall(fn, args, i + 1, issues);
        }
        return issues;
    }

    private static void ValidateCall(string fn, string args, int line, List<LuaKernelIssue> issues)
    {
        long? appId = null;
        var num = LeadingInteger().Match(args);
        if (!num.Success)
        {
            // Kernel: lua_isinteger fails for strings/floats/identifiers — call is a no-op.
            issues.Add(new LuaKernelIssue { Line = line, Function = fn, Kind = LuaKernelIssueKind.AppIdNotInteger });
            return;
        }
        if (long.TryParse(num.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
        {
            appId = parsed;
            if (parsed < 0 || parsed > UInt32Max)
            {
                issues.Add(new LuaKernelIssue { Line = line, Function = fn, Kind = LuaKernelIssueKind.AppIdOutOfRange, AppId = parsed });
                return;
            }
        }
        else
        {
            // Digit string so long it overflows int64 — certainly outside uint32.
            issues.Add(new LuaKernelIssue { Line = line, Function = fn, Kind = LuaKernelIssueKind.AppIdOutOfRange });
            return;
        }

        // Second argument: kernel expects a quoted decimal string parsing as strict uint64.
        var strings = StringArg().Matches(args);
        string? value = strings.Count > 0 ? strings[0].Groups["str"].Value : null;
        bool valid = value is not null && IsStrictUInt64(value);

        // Missing/malformed digit string → NotNumeric; all-digits but overflowing uint64 → OutOfRange.
        bool overflow = value is not null && IsAllDigits(value);
        if (fn == "addtoken" && !valid)
            issues.Add(new LuaKernelIssue
            {
                Line = line,
                Function = fn,
                AppId = appId,
                Kind = overflow ? LuaKernelIssueKind.TokenOutOfRange : LuaKernelIssueKind.TokenNotNumeric,
            });
        else if (fn == "setstat" && !valid)
            issues.Add(new LuaKernelIssue
            {
                Line = line,
                Function = fn,
                AppId = appId,
                Kind = overflow ? LuaKernelIssueKind.SteamIdOutOfRange : LuaKernelIssueKind.SteamIdNotNumeric,
            });
    }

    /// <summary>Strict uint64 exactly as std::from_chars base-10: non-empty, all digits, in range.</summary>
    public static bool IsStrictUInt64(string value)
    {
        if (!IsAllDigits(value)) return false;
        return ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _);
    }

    private static bool IsAllDigits(string value)
    {
        if (value.Length == 0) return false;
        foreach (char c in value)
            if (c is < '0' or > '9') return false;
        return true;
    }
}
