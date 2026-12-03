using System.Text.RegularExpressions;

namespace LuaTools.Domain.Lua;

/// <summary>
/// LT-UNLOCK-011/012: recognises ANY lua call line — restricted or unknown — without
/// interpreting it. Powers the RestrictedCalls/UnknownCalls view on <see cref="LuaContents"/>:
/// a file full of BST instructions opens with every call visible and classified, and nothing
/// that LuaTools can't apply ever reads as executable.
/// </summary>
public static partial class LuaCallScanner
{
    // name(arg1, arg2, …) — args kept raw; values are hashed, never stored, by callers.
    [GeneratedRegex(@"^(?<indent>\s*)(?<comment>--\s*)?(?<fn>[A-Za-z_][A-Za-z0-9_]*)\s*\((?<args>[^)]*)\)",
        RegexOptions.None, 500)]
    private static partial Regex CallLine();

    [GeneratedRegex(@"""(?<str>[^""]*)""|(?<num>\d+)", RegexOptions.None, 500)]
    private static partial Regex ArgToken();

    /// <summary>Classify every function-call line in <paramref name="lua"/>.</summary>
    public static List<RestrictedCall> Scan(string lua)
    {
        var calls = new List<RestrictedCall>();
        var lines = lua.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var m = CallLine().Match(lines[i]);
            if (!m.Success) continue;

            string fn = m.Groups["fn"].Value;
            if (fn.Equals("addappid", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("setmanifestid", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("addtoken", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("setstat", StringComparison.OrdinalIgnoreCase) ||
                fn.Equals("seteticketurl", StringComparison.OrdinalIgnoreCase))
                continue; // executable set — parsed fully with typed values, not "restricted"

            string args = m.Groups["args"].Value;
            int argCount = 0, secretChars = 0;
            long? appId = null;
            foreach (Match a in ArgToken().Matches(args))
            {
                argCount++;
                if (a.Groups["str"].Success)
                    secretChars += a.Groups["str"].Value.Length;
                else if (argCount == 1 && long.TryParse(a.Groups["num"].Value,
                    System.Globalization.CultureInfo.InvariantCulture, out long id))
                    appId = id;
            }

            calls.Add(new RestrictedCall
            {
                Function = fn.ToLowerInvariant(),
                State = LuaFunctionCatalog.StateOf(fn),
                AppId = appId,
                Line = i + 1,
                Commented = m.Groups["comment"].Success,
                ArgCount = argCount,
                ArgsSha256 = argCount > 0 ? RestrictedCall.HashArgs(args) : null,
                SecretChars = secretChars,
            });
        }
        return calls;
    }
}
