using System.Text.Json.Serialization;

namespace LuaTools.Domain;


/// <summary>State of a mode's files vs. the latest published build.</summary>
public enum ModeStatus
{
    Unknown,        // offline / GitHub unreachable / Steam not located
    NotInstalled,
    UpToDate,
    UpdateAvailable,
    UserManaged,    // Custom mode: nothing to check. Distinct from Unknown, which means "couldn't tell".
    Incompatible,   // INT-002: a newer build exists but declares a minLuaToolsVersion this app doesn't meet —
                    // updating LuaTools itself is the unlock. Distinct from UpdateAvailable, which is actionable.
}
