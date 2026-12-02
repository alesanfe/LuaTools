using System.IO;

namespace LuaTools.Infrastructure.Logging;

/// <summary>Tiny thread-safe file logger for the Steam-plugin HTTP backend, so we can diagnose the
/// add flow without a console. Writes to %AppData%\LuaToolsGui\plugin-backend.log.</summary>
public static class PluginLog
{
    private static readonly object _lock = new();

    public static readonly string FilePath = Path.Combine(Platform.AppData.Dir, "plugin-backend.log");

    /// <summary>LT-DEBT: the one remaining direct wall-clock — swappable so tests/hosts can pin it.</summary>
    internal static Func<DateTime> Now { get; private set; } = () => DateTime.Now;

    internal static void SetNowForTests(Func<DateTime> now) => Now = now;

    public static void Log(string msg)
    {
        try
        {
            lock (_lock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.AppendAllText(FilePath, $"[{Now():HH:mm:ss.fff}] {msg}{Environment.NewLine}");
            }
        }
        catch { /* logging must never throw */ }
    }
}
