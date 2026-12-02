namespace LuaTools.Application.Sources;

/// <summary>The permanent local-folder provider: a directory tree the user fills themselves
/// (see SOURCES.md). Kept behind an interface so the Application-layer selector can probe it
/// without referencing Infrastructure.</summary>
public interface ILocalFolderSource
{
    /// <summary>True when the local tree holds something usable for this appid — a zip bundle or
    /// a bare lua. A depot-only folder doesn't count: the picker's "download this game" offer
    /// needs installable content, not one loose .manifest.</summary>
    bool HasGame(long appId);
}
