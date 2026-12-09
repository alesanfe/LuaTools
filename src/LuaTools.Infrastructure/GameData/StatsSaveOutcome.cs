namespace LuaTools.Infrastructure.GameData;

/// <summary>How a save went.</summary>
public enum StatsSaveOutcome
{
    SavedLive,
    SavedToFile,
    /// <summary>Steam refused the live store (or never answered). Nothing changed; offer the file route.</summary>
    LiveRejected,
    Failed,
}
