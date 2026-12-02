using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// TEST-006b: REAL screen-reader verification — not a UIA contract probe but the actual
/// spoken output of a concrete AT. NVDA logs every utterance to <c>%TEMP%\nvda.log</c>
/// as <c>Speaking […]</c> entries — but only at log level IO (12) or lower, so an
/// instance we launch gets <c>--log-level=10</c>. This makes the Speech Viewer
/// checklist automatable without any addon: start-or-attach to an NVDA instance, mark
/// the log position, drive the app, and require the announcement string to land in
/// the speech log.
///
/// Resolution order: <c>LUATOOLS_NVDA</c> env override → portable copies under
/// <c>%TEMP%\nvda-stable|nvda-portable</c> → conventional install paths → a running
/// nvda.exe process (attached, never killed — and its own log level applies, which
/// may hide <c>Speaking</c> entries; the failure message says so). With no NVDA
/// available the test returns silently — same honest gate as LUATOOLS_E2E.
/// </summary>
public partial class GuiE2ETests
{
    [Fact]
    public void A11y_Nvda_Speaks_App_Window_And_Toast()
    {
        if (!Enabled) return;
        using var nvda = NvdaSession.StartOrAttach();
        if (nvda is null) return; // no NVDA on this host — contract-level E2E still covers the channel

        var app = LaunchApp();
        var window = WaitForWindow("LuaTools", app.Id, TimeSpan.FromSeconds(60));
        Assert.NotNull(window);

        // UIA patterns don't need foreground, but NVDA speaks FOCUS events. Foreground
        // the window when possible (notification routing prefers the active app) — a
        // denied SetForegroundWindow is fine; SetFocus below is the deterministic path.
        var hwnd = new IntPtr(window.Current.NativeWindowHandle);
        ShowWindow(hwnd, SwRestore);
        SetForegroundWindow(hwnd);
        Thread.Sleep(300);

        // Real focus event on a real element → NVDA must announce it. NVDA can still be
        // chewing through startup when we drive focus, so keep re-focusing the item
        // inside the wait window — repeat focuses are what a user does anyway.
        var manageNav = FindNavItem(window, "Nav_Page_Manage");
        Assert.NotNull(manageNav);
        Navigate(manageNav);
        var navName = LuaTools.Presentation.Resources.Strings.Nav_Manage;
        var focusDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(40);
        var spoke = false;
        while (DateTime.UtcNow < focusDeadline && !(spoke = nvda.CheckSpeech(navName)))
        {
            try { manageNav.SetFocus(); } catch { /* peer rebuilt — re-resolve */ }
            Thread.Sleep(1500);
        }
        Assert.True(spoke,
            $"NVDA never spoke the focused nav item '{navName}' — a real SR user hears " +
            "nothing moving through this UI. " + nvda.LevelHint);

        WaitForPageContent(window);
        var refresh = WaitForAutomationId(window, "Manage_Refresh", TimeSpan.FromSeconds(15));
        Assert.NotNull(refresh);
        Assert.True(refresh.Current.IsEnabled,
            "Manage_Refresh disabled — Invoke() would be a silent no-op");

        var expected = LuaTools.Presentation.Resources.Strings.Manage_Toast_Refreshed_Title;
        // The initial page load may still be running (RefreshWithCooldownAsync no-ops
        // while IsLoading), so retry the invoke every 2s until NVDA speaks the toast —
        // suppressed clicks are harmless. Re-acquire the element each round: the peer
        // can be rebuilt by the load.
        nvda.MarkLog(); // the toast speech must be new from here on
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        do
        {
            try
            {
                var btn = window.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "Manage_Refresh"));
                if (btn?.TryGetCurrentPattern(InvokePattern.Pattern, out var inv) == true)
                    ((InvokePattern)inv).Invoke();
            }
            catch (System.Runtime.InteropServices.COMException) { /* peer rebuilt — retry */ }
            catch (ElementNotAvailableException) { /* peer rebuilt — retry */ }
            if (nvda.WaitForSpeech(expected, TimeSpan.FromSeconds(2)))
                return; // full pass: window spoke AND the toast announcement was spoken
        } while (DateTime.UtcNow < deadline);

        Assert.Fail($"toast driven for 30s but NVDA never spoke its title '{expected}' — " +
            "the AnnounceToScreenReader notification isn't reaching speech. " + nvda.LevelHint);
    }

    // SetForegroundWindow lives in GuiE2ETests.cs (same partial class).
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    private const int SwRestore = 9;

    /// <summary>Attach-or-start helper over a real NVDA instance and its speech log.</summary>
    private sealed class NvdaSession : IDisposable
    {
        private static readonly string LogPath =
            Path.Combine(Path.GetTempPath(), "nvda.log");

        private readonly Process? _owned; // non-null only when WE started it
        private long _mark;

        private NvdaSession(Process? owned) => _owned = owned;

        /// <summary>
        /// Why a speech wait may fail — only meaningful when attached to an instance we
        /// didn't launch (we can't force its log level; it may log above IO).
        /// </summary>
        public string LevelHint => _owned is null
            ? "If this host's NVDA logs at INFO+, set loggingLevel=DEBUG/IO and retry."
            : "";

        public static NvdaSession? StartOrAttach()
        {
            // An owned instance is deterministic (we pass --log-level=10). NVDA is
            // single-instance, so if one is already running we can only attach.
            var exe = ResolveNvdaExe();
            if (Process.GetProcessesByName("nvda").Length == 0 && exe is not null)
            {
                var p = Process.Start(new ProcessStartInfo(exe, "--minimal --log-level=10")
                {
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(exe)!,
                });
                var session = new NvdaSession(p);
                return session.WaitForLog() ? session : null;
            }

            if (Process.GetProcessesByName("nvda").Length > 0)
            {
                var attached = new NvdaSession(null);
                return attached.WaitForLog() ? attached : null;
            }

            return null;
        }

        private static string? ResolveNvdaExe()
        {
            var candidates = new List<string?>();
            candidates.Add(Environment.GetEnvironmentVariable("LUATOOLS_NVDA"));
            var tmp = Path.GetTempPath();
            candidates.Add(Path.Combine(tmp, "nvda-stable", "nvda.exe"));
            candidates.Add(Path.Combine(tmp, "nvda-portable", "nvda.exe"));
            foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
                if (!string.IsNullOrEmpty(root))
                    candidates.Add(Path.Combine(root, "NVDA", "nvda.exe"));
            return candidates.FirstOrDefault(c => !string.IsNullOrEmpty(c) && File.Exists(c));
        }

        private bool WaitForLog()
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 0)
                {
                    MarkLog();
                    return true;
                }
                Thread.Sleep(500);
            }
            return false;
        }

        /// <summary>Remember the current log tail — assertions only look at NEW speech.</summary>
        public void MarkLog() => _mark = File.Exists(LogPath) ? new FileInfo(LogPath).Length : 0;

        /// <summary>
        /// Single scan of the log tail since <see cref="MarkLog"/>. If NVDA rotated the
        /// log (new file shorter than the mark) the mark is reset — otherwise every
        /// subsequent read would skip past the new file's speech.
        /// </summary>
        public bool CheckSpeech(string text)
        {
            if (!File.Exists(LogPath)) return false;
            try
            {
                using var fs = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (fs.Length < _mark) _mark = 0; // rotated — rescan the whole fresh file
                fs.Seek(_mark, SeekOrigin.Begin);
                var tail = new StreamReader(fs).ReadToEnd();
                foreach (var line in tail.Split('\n'))
                    if (line.Contains("Speaking", StringComparison.Ordinal)
                        && line.Contains(text, StringComparison.OrdinalIgnoreCase))
                        return true;
            }
            catch (IOException) { /* rotated/locked — caller retries */ }
            return false;
        }

        /// <summary>Poll the log tail for a <c>Speaking</c> entry containing <paramref name="text"/>.</summary>
        public bool WaitForSpeech(string text, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (CheckSpeech(text)) return true;
                Thread.Sleep(400);
            }
            return false;
        }

        public void Dispose()
        {
            try
            {
                if (_owned is { HasExited: false })
                {
                    _owned.Kill(entireProcessTree: true);
                    // NVDA's shutdown can hold the desktop/focus for a moment — let it
                    // finish before the next serial test launches its own app window.
                    _owned.WaitForExit(5000);
                    Thread.Sleep(1000);
                }
            }
            catch { }
        }
    }
}
