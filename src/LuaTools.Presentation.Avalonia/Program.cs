using Avalonia;

namespace LuaTools.Linux;

/// <summary>Linux host entrypoint — ADR-0018 slice 5. The classic Avalonia bootstrap; everything
/// interesting lives in <see cref="MainViewModel"/> and the platform-neutral Infrastructure it drives.</summary>
internal static class Program
{
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp()
        .StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace();
}
