namespace LuaTools.Domain.Depots;

/// <summary>How a depot-key source went for one resolve call. Distinguishes "nothing there"
/// (Unavailable — file absent, Steam not found), "the user turned it off" (Disabled) and
/// "content was present but not parseable" (Malformed) from a clean read (Ok).</summary>
public enum DepotKeySourceStatus { Ok, Unavailable, Malformed, Disabled }
