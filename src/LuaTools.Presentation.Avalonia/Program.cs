using Avalonia;

namespace LuaTools.Linux;

/// <summary>Linux host entrypoint — ADR-0018 slice 5. The classic Avalonia bootstrap; everything
/// interesting lives in <see cref="MainViewModel"/> and the platform-neutral Infrastructure it drives.</summary>
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // headless verification path — no window, no display needed (WSL/CI parity-matrix harness)
        if (args is ["--smoke", ..])
            return SmokeTest.Run(args is [_, var root, ..] ? root : null);

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace();
}
