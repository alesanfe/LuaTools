namespace LuaTools.Domain;


/// <summary>Coarse bucket an <see cref="AppFailure"/> belongs to. Drives retry policy (via
/// <see cref="AppFailure.IsTransient"/>) and groups failures in diagnostics.</summary>
public enum FailureCategory
{
    Network,
    Authentication,
    Authorization,
    Integrity,
    Configuration,
    Storage,
    Process,
    Compatibility,
    RemoteService,
    Unexpected,
}
