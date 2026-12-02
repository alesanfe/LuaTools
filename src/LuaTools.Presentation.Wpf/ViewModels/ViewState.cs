namespace LuaTools.Presentation.ViewModels;

/// <summary>
/// G-01: the common page/panel state model. Views must not infer "loading" from an empty
/// collection or "error" from a non-empty string — those collapse "I don't know yet" into
/// "there is nothing" (and vice versa), which is exactly the ambiguity this enum removes.
/// </summary>
public enum ViewState
{
    /// <summary>Created, not yet asked to load. Show nothing or a skeleton, never EmptyState.</summary>
    Initial,
    /// <summary>First load in flight — indeterminate progress, no data yet.</summary>
    Loading,
    /// <summary>Loaded with data to display.</summary>
    Content,
    /// <summary>Load completed and produced no data — only now may an EmptyState appear.</summary>
    Empty,
    /// <summary>Loaded but incomplete (some rows/sections failed) — show data + partial-error affordance.</summary>
    Partial,
    /// <summary>Load failed — message + retry affordance.</summary>
    Error,
    /// <summary>Couldn't even try: no network/backend for a network-dependent surface.</summary>
    Offline,
    /// <summary>User cancelled — stable resting state, not an error.</summary>
    Cancelled,
}
