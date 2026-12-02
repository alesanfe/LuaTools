namespace LuaTools.Application.Sources;

/// <summary>A source a pack declared, after the registry has vetted it.</summary>
public sealed record PackSource(
    string Name,
    string DisplayName,
    SourceKind Kind,
    string Url,
    IReadOnlyList<string> Mirrors,
    string? Badge,
    PackAuth? Auth = null);

/// <summary>A vetted keyed-source declaration: <paramref name="Header"/> XOR <paramref name="Query"/>
/// carries the credential, read from the named secret slot <paramref name="KeyId"/>.</summary>
public sealed record PackAuth(string? Header, string? Query, string KeyId);

/// <summary>One pack file, and what became of it.</summary>
public sealed class LoadedPack
{
    public required string FileName { get; init; }
    public required string DisplayName { get; init; }
    public string? Author { get; init; }
    public string? Description { get; init; }

    /// <summary>Null when the pack loaded; otherwise why it was refused, in words for the user.</summary>
    public string? Error { get; set; }

    public List<PackSource> Sources { get; } = [];
}
