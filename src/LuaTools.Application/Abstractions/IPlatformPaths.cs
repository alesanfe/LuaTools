namespace LuaTools.Application.Abstractions;

/// <summary>
/// PORT-001: every filesystem root the app writes to under %AppData%, in one injectable place.
/// A portable mode or non-Windows build swaps this service instead of hunting static path fields
/// scattered through the services.
/// </summary>
public interface IPlatformPaths
{
    /// <summary><c>%AppData%\LuaToolsGui</c> — the app-owned data root.</summary>
    string DataDir { get; }
    /// <summary>Structured JSON-lines logs (OBS-001).</summary>
    string LogsDir { get; }
    /// <summary>DPAPI key files (SEC-005).</summary>
    string SecretsDir { get; }
    /// <summary>The LuaVault content-addressed store (CACHE-002).</summary>
    string VaultDir { get; }
    /// <summary>Depot manifest cache next to Steam's own.</summary>
    string DepotCacheDir { get; }
    /// <summary>Download queue snapshot (REL-002) parent dir = DataDir.</summary>
    string QueueFile { get; }
}
