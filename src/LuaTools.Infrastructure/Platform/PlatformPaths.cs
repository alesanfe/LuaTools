using System.IO;
using LuaTools.Application.Abstractions;

namespace LuaTools.Infrastructure.Platform;

/// <summary>The real per-user layout — %AppData%\LuaToolsGui\… — unless LUATOOLS_DATA_DIR is set
/// (isolated profile for e2e tests and future portable mode; TEST-006/PORT-001).</summary>
public sealed class PlatformPaths : IPlatformPaths
{
    public string DataDir { get; } =
        Environment.GetEnvironmentVariable("LUATOOLS_DATA_DIR") is { Length: > 0 } override_
            ? override_
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LuaToolsGui");

    public string LogsDir => Path.Combine(DataDir, "logs");
    public string SecretsDir => Path.Combine(DataDir, "secrets");
    public string VaultDir => Path.Combine(DataDir, "luavault");
    public string DepotCacheDir => Path.Combine(DataDir, "depotcache");
    public string QueueFile => Path.Combine(DataDir, "queue.json");
}
