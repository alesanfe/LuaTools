using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace LuaTools.Infrastructure.Logging;


/// <summary>
/// Removes anything that looks like a secret from log text: apikey/token/password/kvp values,
/// Bearer headers, hubcap smm_ keys. Applied to BOTH message and rendered fields.
/// </summary>
public static class LogRedactor
{
    // S6444: redaction runs on every log write — bound the scan so pathological input can't stall it.
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly (System.Text.RegularExpressions.Regex Rx, string Replacement)[] Rules =
    [
        (new(@"(?i)(?<key>apikey|api[_-]?key|token|password|secret|authorization|cookie|depot[_-]?key|decryption[_-]?key|manifest[_-]?key)(?<sep>\s*[:=]\s*)""?[^\s"",;}]+",
             System.Text.RegularExpressions.RegexOptions.Compiled, RegexTimeout), "${key}${sep}<redacted>"),
        (new(@"(?i)bearer\s+\S+", System.Text.RegularExpressions.RegexOptions.Compiled, RegexTimeout), "Bearer <redacted>"),
        (new(@"smm_[A-Za-z0-9+/=_\-]{8,}", System.Text.RegularExpressions.RegexOptions.Compiled, RegexTimeout), "smm_<redacted>"),
    ];

    public static string Scrub(string text)
    {
        foreach (var (rx, rep) in Rules) text = rx.Replace(text, rep);
        return text;
    }
}
