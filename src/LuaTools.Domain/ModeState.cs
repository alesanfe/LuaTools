using System.Text.Json.Serialization;

namespace LuaTools.Domain;


/// <summary>Queried state for one mode. What a Mode-page card binds to.</summary>
public sealed record ModeState(
    UnlockerMode Mode,
    ModeStatus Status,
    bool IsActive,           // is this the currently-selected (active) mode
    string? LatestVersion);  // resolved release tag (for display)
