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
}
