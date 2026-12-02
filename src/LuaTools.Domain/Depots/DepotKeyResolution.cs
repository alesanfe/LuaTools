namespace LuaTools.Domain.Depots;

/// <summary>One provider's answer for an app: validated keys plus a status. <see cref="Diagnostic"/>
/// is sanitized (paths/depot ids only — never key material).</summary>
public sealed record DepotKeyResolution(
    IReadOnlyDictionary<long, string> Keys,
    DepotKeySourceStatus Status,
    string? Diagnostic = null)
{
    public static DepotKeyResolution Empty(DepotKeySourceStatus status, string? diagnostic = null) =>
        new(new Dictionary<long, string>(), status, diagnostic);
}
