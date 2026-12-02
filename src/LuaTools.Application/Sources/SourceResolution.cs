using LuaTools.Domain;
using LuaTools.Application.Abstractions;

namespace LuaTools.Application.Sources;


/// <summary>What the selector resolved for one appid: the ordered rows plus the
/// evidence a caller needs to decide fast-picks and badges.</summary>
public sealed record SourceResolution(
    IReadOnlyList<SourceCandidate> Rows,
    bool HubcapAvailable);
