using System.IO;
using System.Text.Json;

namespace LuaTools.Domain.Compat;


/// <summary>One matrix violation: stable machine <c>Code</c> (maps to a localized Preflight_*
/// resource) plus the concrete values that fill its placeholders.</summary>
public sealed record CompatFinding(CompatSeverity Severity, string Code, object?[] Args)
{
    public static CompatFinding Of(CompatSeverity s, string code, params object?[] args) => new(s, code, args);
}
