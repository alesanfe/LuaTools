using LuaTools.Domain;
using LuaTools.Application.Abstractions;

namespace LuaTools.Application.Sources;


/// <summary>A source candidate independent of any UI row type.</summary>
/// <param name="Badge">Short label shown on the row — packs carry one in their declaration.</param>
/// <param name="IsPack">True when the candidate came from a source pack: it is fetched straight from
/// the url its file names and never touches lua.tools, so neither the sign-in gate nor the lua.tools
/// daily-usage badge applies to it.</param>
/// <param name="IsLocal">True for the permanent local-folder provider — same no-account semantics
/// as <paramref name="IsPack"/> but the content is files the user dropped under
/// <c>DataDir\sources\local</c>, read straight off disk.</param>
public sealed record SourceCandidate(
    string Name,
    string DisplayName,
    string Status,
    bool NeedsKey,
    bool Locked,
    string? Badge = null,
    bool IsPack = false,
    bool IsLocal = false)
{
    public bool Available => string.Equals(Status, "available");
    public bool CanDownload => Available && !Locked;
}
