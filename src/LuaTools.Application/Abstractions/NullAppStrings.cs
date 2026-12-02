using LuaTools.Domain;

namespace LuaTools.Application.Abstractions;

/// <summary>
/// No-op <see cref="IAppStrings"/>: returns the key name itself, optionally formatted. Default for
/// tests, the CLI, and seams where no string table is wired — keeps services free of null checks.
/// </summary>
public sealed class NullAppStrings : IAppStrings
{
    public static readonly NullAppStrings Instance = new();

    private NullAppStrings() { }

    public string Get(StringKey key) => key.ToString();

    public string Format(StringKey key, params object?[] args) =>
        args is { Length: > 0 } ? $"{key}({string.Join(", ", args)})" : key.ToString();
}
