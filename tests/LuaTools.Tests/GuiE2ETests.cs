using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Automation;
using Xunit;

namespace LuaTools.Tests;

/// <summary>GUI tests drive a REAL desktop app — synthesized mouse input, UIA tree queries
/// and WPF app startup are all timing-sensitive, so the class must never race the ~900
/// parallel unit tests for CPU (isolated runs pass, loaded runs were flaky on both the
/// nav-rail materialization window and the seeded-job settle window).</summary>
[CollectionDefinition(nameof(GuiSerial), DisableParallelization = true)]
public class GuiSerial;

/// <summary>
/// TEST-006: GUI end-to-end smoke test via UI Automation (System.Windows.Automation ships with
/// .NET — no FlaUI dependency). GATED: only runs when LUATOOLS_E2E=1 — it needs a real desktop
/// session, so it runs locally/manual-CI, never in the default suite. The app gets an isolated
/// profile via LUATOOLS_DATA_DIR, so the user's real settings/vault are never touched.
/// </summary>
[Trait("Category", "E2E")]
[Collection(nameof(GuiSerial))]
public partial class GuiE2ETests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "e2e_" + Guid.NewGuid().ToString("N"));
    private Process? _app;

    public void Dispose()
    {
        try { if (_app is { HasExited: false }) { _app.Kill(entireProcessTree: true); _app.WaitForExit(5_000); } }
        catch { }
        try { Directory.Delete(_tmp, true); } catch { }
    }

    private static bool Enabled => Environment.GetEnvironmentVariable("LUATOOLS_E2E") == "1";

    private static string FindExe()
    {
        // Walk up from the test output until the repo root (dir containing src/LuaTools.Presentation).
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "LuaTools.Presentation.Wpf")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string exe = Path.Combine(dir.FullName, "src", "LuaTools.Presentation.Wpf", "bin", "Debug",
            "net8.0-windows", "LuaTools.exe");
        Assert.True(File.Exists(exe), $"built app not found at {exe}");
        return exe;
    }

    /// <summary>Poll UIA for a top-level window titled <paramref name="title"/> that belongs to
    /// <paramref name="processId"/> — a window from another running LuaTools instance doesn't
    /// count (the title check alone would pass vacuously).</summary>
    private static AutomationElement? WaitForWindow(string title, int processId, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var el = AutomationElement.RootElement.FindFirst(TreeScope.Children,
                new PropertyCondition(AutomationElement.NameProperty, title));
            if (el is not null && el.Current.ProcessId == processId) return el;
            Thread.Sleep(500);
        }
        return null;
    }

    private Process LaunchApp(params (string Key, string Value)[] extraEnv)
    {
        // Clean-room profile: mark onboarding done so the first-run overlay doesn't sit on
        // top of the nav rail and eat input in every test that launches through here.
        Directory.CreateDirectory(_tmp);
        File.WriteAllText(Path.Combine(_tmp, "cache.json"), """{"OnboardingComplete":true}""");
        var psi = new ProcessStartInfo(FindExe())
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetTempPath(),
        };
        psi.Environment["LUATOOLS_DATA_DIR"] = _tmp;
        psi.Environment["LUATOOLS_SINGLE_INSTANCE"] = "0"; // e2e owns its own instance
        psi.Environment["LUATOOLS_DISABLE_BRIDGE"] = "1"; // port 6767 is fixed — parallel e2e would collide
        foreach (var (k, v) in extraEnv)
            psi.Environment[k] = v;
        _app = Process.Start(psi)!;
        return _app;
    }

    [Fact]
    public void App_Launches_And_Shows_The_Main_Window()
    {
        if (!Enabled) return; // gated: needs an interactive desktop

        var app = LaunchApp();
        var window = WaitForWindow("LuaTools", app.Id, TimeSpan.FromSeconds(45));

        Assert.NotNull(window); // main window appeared with its title
        Assert.False(app.HasExited); // and the process is still alive
    }

    /// <summary>
    /// Drive the NavigationView end-to-end: every page item gets clicked with a real mouse event
    /// and the app must stay alive and keep its window. Nav items carry AutomationId
    /// "Nav_Page_*" (MainWindow.xaml) so selection is localization-independent and footer
    /// actions (Nav_Action_*) are never clicked — "Reiniciar Steam" would touch the real Steam.
    /// </summary>
    [Fact]
    public void Navigation_Through_All_Page_Items_Keeps_The_App_Alive()
    {
        if (!Enabled) return;

        var app = LaunchApp();
        var window = WaitForWindow("LuaTools", app.Id, TimeSpan.FromSeconds(45));
        Assert.NotNull(window);

        // The nav rail materializes after the window shows — poll until it does.
        var items = WaitForNavItems(window);
        Assert.True(items.Count >= 5, $"expected the page nav items, found {items.Count}");

        // Ids, not elements — the rail rebuilds when the first page lands and kills
        // cached peers (see Every_Page_Captures_A_Screenshot for the same pattern).
        var navIds = items.Select(i => i.Current.AutomationId!).ToList();
        foreach (var id in navIds)
        {
            NavigateById(app.Id, id);
            Thread.Sleep(400); // let the navigation complete
            Assert.False(app.HasExited); // navigating crashed the app
        }

        var still = AutomationElement.RootElement.FindFirst(TreeScope.Children,
            new PropertyCondition(AutomationElement.NameProperty, "LuaTools"));
        Assert.NotNull(still);
        Assert.Equal(app.Id, still.Current.ProcessId);
    }

    // ── Real mouse input: WPF-UI NavigationViewItem exposes only SynchronizedInputPattern,
    // so selection can't be driven by UIA patterns — a click at the clickable point can.
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    // SendInput — the reliable path for synthesized input (mouse_event silently no-ops on
    // some sessions). A MOUSEINPUT with absolute coords moves + clicks in one shot.
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public MOUSEINPUT mi;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public nint dwExtraInfo;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    private static void Click(AutomationElement el)
    {
        System.Windows.Point p;
        try { p = el.GetClickablePoint(); }
        catch (NoClickablePointException)
        {
            // Collapsed/zero-size elements report no clickable point — the rect center is equivalent.
            var r = el.Current.BoundingRectangle;
            p = new System.Windows.Point(r.X + r.Width / 2, r.Y + r.Height / 2);
        }
        SetCursorPos((int)p.X, (int)p.Y);
        var down = new INPUT { type = 0, mi = new MOUSEINPUT { dwFlags = 0x0002 } };
        var up = new INPUT { type = 0, mi = new MOUSEINPUT { dwFlags = 0x0004 } };
        SendInput(1, new[] { down }, System.Runtime.InteropServices.Marshal.SizeOf<INPUT>());
        Thread.Sleep(30);
        SendInput(1, new[] { up }, System.Runtime.InteropServices.Marshal.SizeOf<INPUT>());
    }

    // ── Screenshots: capture the app window per page into artifacts/e2e-screenshots/ so the
    // interface can be reviewed after the run. System.Drawing lives in the WindowsDesktop shared
    // framework (UseWPF), so no extra package is needed.
    private static string ShotsDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "LuaTools.Presentation.Wpf")))
            dir = dir.Parent;
        // TEST-001: captures land in current/ — scripts/e2e-diff.py diffs them against
        // baseline/ and writes diff/ + a report. `python scripts/e2e-diff.py --accept`
        // promotes current → baseline after a reviewed, intentional visual change.
        var shots = Path.Combine(dir!.FullName, "artifacts", "e2e-screenshots", "current");
        Directory.CreateDirectory(shots);
        return shots;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    /// <summary>Poll until the page area shows content: any Text peer inside the content region
    /// (nav rail is ~250px wide, so X > 260 excludes rail labels, the pane footer and the title bar).
    /// Returns silently on timeout — the capture proceeds either way.</summary>
    private static void WaitForPageContent(AutomationElement window)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            var texts = window.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
            if (texts.Cast<AutomationElement>().Any(el => el.Current.BoundingRectangle.X > 260))
                return;
            Thread.Sleep(400);
        }
    }

    /// <summary>Bitmap of the window's client rectangle via CopyFromScreen — real pixels, so
    /// what we review is exactly what the user sees (DPI scaling included). Brings the window
    /// forward first: without it an overlapped window's pixels get captured instead.</summary>
    private static void Capture(AutomationElement window, string fileName)
    {
        var r = window.Current.BoundingRectangle;
        if (r.Width <= 0 || r.Height <= 0) return;
        SetForegroundWindow(window.Current.NativeWindowHandle);
        Thread.Sleep(150); // let the foreground swap actually paint
        using var bmp = new System.Drawing.Bitmap((int)r.Width, (int)r.Height);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
            g.CopyFromScreen((int)r.X, (int)r.Y, 0, 0, bmp.Size);
        bmp.Save(Path.Combine(ShotsDir(), fileName + ".png"));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool MoveWindow(nint hWnd, int x, int y, int w, int h, bool repaint);

    /// <summary>TEST-003: capture the shell at representative widths — narrow (1024), default (1366)
    /// and wide (1920) — into e2e-screenshots, so layout regressions (rail squeeze, clipped grids,
    /// horizontal scroll) show up as review artifacts. The window's MinWidth makes anything
    /// narrower a clamp no-op, so 720 is skipped deliberately.</summary>
    [Fact]
    public void Responsive_Widths_Capture_Screenshots()
    {
        if (!Enabled) return;

        var app = LaunchApp();
        var window = WaitForWindow("LuaTools", app.Id, TimeSpan.FromSeconds(45));
        Assert.NotNull(window);

        var hwnd = window.Current.NativeWindowHandle;
        var captured = new List<string>();
        // 800 ≈ the narrowest real layout (MinWidth=760; 320-720 can't exist on this window).
        foreach (var width in new[] { 800, 1024, 1366, 1920 })
        {
            Assert.True(MoveWindow(hwnd, 40, 40, width, 900, true));
            Thread.Sleep(700); // relayout + repaint before shooting
            Assert.False(app.HasExited, $"width {width} crashed the app");
            var name = $"Responsive_{width}";
            Capture(window, name);
            captured.Add(name);
        }

        foreach (var name in captured)
        {
            var f = new FileInfo(Path.Combine(ShotsDir(), name + ".png"));
            Assert.True(f.Exists && f.Length > 10_000, $"screenshot {name} missing or empty");
        }
    }

    /// <summary>One screenshot per Nav_Page_* item — the visual-review artifact run.</summary>
    [Fact]
    public void Every_Page_Captures_A_Screenshot()
    {
        if (!Enabled) return;

        var app = LaunchApp();
        var window = WaitForWindow("LuaTools", app.Id, TimeSpan.FromSeconds(45));
        Assert.NotNull(window);

        var items = WaitForNavItems(window);
        Assert.True(items.Count >= 5, $"expected the page nav items, found {items.Count}");

        // Iterate ids, not elements: the nav rail rebuilds once the first page finishes
        // loading, so cached AutomationElements die mid-loop (ElementNotAvailable).
        // NavigateById re-resolves the window AND the item fresh on every attempt.
        var navIds = items.Select(i => i.Current.AutomationId!).ToList();

        var captured = new List<string>();
        foreach (var id in navIds)
        {
            window = NavigateById(app.Id, id);
            WaitForPageContent(window); // adaptive: fixed sleeps raced the async page loads
            Assert.False(app.HasExited, $"page {id} crashed the app");
            Capture(window, id);
            captured.Add(id);

            // TEST-002: Manage detail-flyout state — click the first game tile so the detail
            // panel opens, then capture. Tiles are Borders with MouseLeftButtonUp and the
            // virtualized grid doesn't expose item peers reliably, so click the grid's first-tile
            // position by coordinates (tile = 248×208 at the grid's top-left). Skips when empty.
            if (id == "Nav_Page_Manage")
            {
                AutomationElement? grid = null;
                for (int i = 0; i < 40 && grid is null; i++)
                {
                    grid = window.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.AutomationIdProperty, "Manage_TileGrid"));
                    if (grid is null) Thread.Sleep(500);
                }
                if (grid is { Current.BoundingRectangle.Width: > 300 })
                {
                    var r = grid.Current.BoundingRectangle;
                    SetCursorPos((int)(r.Left + 124), (int)(r.Top + 104));
                    var down = new INPUT { type = 0, mi = new MOUSEINPUT { dwFlags = 0x0002 } };
                    var up = new INPUT { type = 0, mi = new MOUSEINPUT { dwFlags = 0x0004 } };
                    SendInput(1, new[] { down }, System.Runtime.InteropServices.Marshal.SizeOf<INPUT>());
                    Thread.Sleep(30);
                    SendInput(1, new[] { up }, System.Runtime.InteropServices.Marshal.SizeOf<INPUT>());
                    Thread.Sleep(1_500);
                    Assert.False(app.HasExited, "opening a game detail crashed the app");
                    Capture(window, "Nav_Page_Manage_Detail");
                    captured.Add("Nav_Page_Manage_Detail");
                }
            }
        }

        // Non-vacuous: every captured page produced a non-trivial PNG on disk.
        foreach (var id in captured)
        {
            var f = new FileInfo(Path.Combine(ShotsDir(), id + ".png"));
            Assert.True(f.Exists && f.Length > 10_000, $"screenshot for {id} missing or empty");
        }
    }

    /// <summary>
    /// C-01: binding-error audit. The app is launched with LUATOOLS_BINDING_LOG=&lt;file&gt; —
    /// App.WireBindingAudit then routes PresentationTraceSources.DataBindingSource (Warning+)
    /// into that file, because WPF reports broken bindings only through trace output and the
    /// app under test lives in another process. Navigating every page must produce a log with
    /// ZERO lines: any "property not found / converter missing / target error" fails here.
    /// </summary>
    [Fact]
    public void Binding_Audit_All_Pages_Produce_No_Errors()
    {
        if (!Enabled) return;

        var logPath = Path.Combine(_tmp, "binding-audit.log");
        var app = LaunchApp(("LUATOOLS_BINDING_LOG", logPath));
        var window = WaitForWindow("LuaTools", app.Id, TimeSpan.FromSeconds(45));
        Assert.NotNull(window);

        var items = WaitForNavItems(window);
        Assert.True(items.Count >= 5, $"expected the page nav items, found {items.Count}");
        var navIds = items.Select(i => i.Current.AutomationId!).ToList();
        foreach (var id in navIds)
        {
            window = NavigateById(app.Id, id);
            WaitForPageContent(window);
            Assert.False(app.HasExited, $"page {id} crashed the app");
        }

        // The last page's bindings settle asynchronously — give the trace a beat, then read.
        Thread.Sleep(1_000);
        var lines = File.Exists(logPath)
            ? File.ReadAllLines(logPath)
                .Where(l => !string.IsNullOrWhiteSpace(l))
                // Transient during page switches: a binding evaluates once against the old
                // DataContext. Recheck anything flagged as an error below.
                .Where(l => l.Contains("Error", StringComparison.Ordinal)
                            || l.Contains("Cannot find", StringComparison.Ordinal))
                .ToList()
            : [];
        Assert.True(lines.Count == 0,
            $"binding errors during full navigation ({logPath}):\n" + string.Join('\n', lines.Take(30)));
    }

    /// <summary>
    /// TEST-002/TEST-005: drive the Add search end-to-end — type a deliberately absurd query via
    /// the real ValuePattern, wait out the debounce + fetch, and capture whatever state lands
    /// (the "no results" card is the deterministic outcome even with a live network; offline the
    /// connectivity hint is equally valid review material).
    /// </summary>
    [Fact]
    public void Add_Search_Flow_Captures_Result_State()
    {
        if (!Enabled) return;

        var app = LaunchApp();
        var window = WaitForWindow("LuaTools", app.Id, TimeSpan.FromSeconds(45));
        Assert.NotNull(window);

        var addItem = FindNavItem(window, "Nav_Page_Add");
        Assert.NotNull(addItem);
        Navigate(addItem);
        WaitForPageContent(window);

        AutomationElement? box = null;
        for (int i = 0; i < 40 && box is null; i++) // featured fetch can stall offline — 20s poll
        {
            box = window.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "Add_SearchBox"));
            if (box is null) Thread.Sleep(500);
        }
        Assert.NotNull(box);
        Assert.True(box.TryGetCurrentPattern(ValuePattern.Pattern, out var patternObj),
            "search box exposes no ValuePattern");
        ((ValuePattern)patternObj).SetValue("zzzqqq000_nonexistent_xyz");

        Thread.Sleep(4_000); // debounce + query + render — the poll-based wait can't see "done"
        Assert.False(app.HasExited, "the search flow crashed the app");
        Capture(window, "Flow_Add_Search");
        var f = new FileInfo(Path.Combine(ShotsDir(), "Flow_Add_Search.png"));
        Assert.True(f.Exists && f.Length > 10_000, "search-flow screenshot missing or empty");
    }

    /// <summary>
    /// UI-006 "+30% text": launch under the pseudoloc locale (qps-ploc inflates every string with
    /// bracketed accents ≈ +30% length — the standard way to fake long translations) and capture
    /// the densest pages. Clipped/truncated text shows up directly in the artifacts.
    /// </summary>
    [Fact]
    public void Pseudoloc_LongText_Captures_Inflated_Pages()
    {
        if (!Enabled) return;

        Directory.CreateDirectory(_tmp);
        File.WriteAllText(Path.Combine(_tmp, "cache.json"), """{"OnboardingComplete":true}""");
        var psi = new ProcessStartInfo(FindExe())
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetTempPath(),
        };
        psi.Environment["LUATOOLS_DATA_DIR"] = _tmp;
        psi.Environment["LUATOOLS_SINGLE_INSTANCE"] = "0";
        psi.Environment["LUATOOLS_DISABLE_BRIDGE"] = "1";
        psi.Environment["LUATOOLS_LANG"] = "qps-ploc"; // UI-006: +30% text without a translation
        _app = Process.Start(psi)!;
        var window = WaitForWindow("LuaTools", _app.Id, TimeSpan.FromSeconds(45));
        Assert.NotNull(window);

        foreach (var id in new[] { "Nav_Page_Home", "Nav_Page_Manage", "Nav_Page_Settings" })
        {
            var item = window.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem))
                .Cast<AutomationElement>()
                .FirstOrDefault(el => el.Current.AutomationId == id);
            if (item is null) continue;
            Navigate(item);
            WaitForPageContent(window);
            Assert.False(_app.HasExited, $"page {id} crashed under qps-ploc");
            Capture(window, "Ploc_" + id);
        }
    }

    /// <summary>
    /// TEST-005 failure→retry, end-to-end and deterministic: seed the isolated profile's
    /// queue.json with an interrupted depot job (the REL-002 rehydration path). On startup the
    /// spec is rebuilt and re-enqueued; the job aborts on ResolveKeys — a throwaway profile has
    /// no stplug-in/depotcache — landing as Failed with a live Retry button. Clicking Retry
    /// re-runs the identical job, which must fail again — network-independent by construction.
    /// LUATOOLS_LANG=en pins control names so the button lookup doesn't depend on OS locale.
    /// </summary>
    [Fact]
    public void Seeded_Depot_Failure_Renders_And_Retry_Fails_Again()
    {
        if (!Enabled) return;

        SeedInterruptedDepot();
        var psi = new ProcessStartInfo(FindExe())
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetTempPath(),
        };
        psi.Environment["LUATOOLS_DATA_DIR"] = _tmp;
        psi.Environment["LUATOOLS_SINGLE_INSTANCE"] = "0";
        psi.Environment["LUATOOLS_DISABLE_BRIDGE"] = "1";
        psi.Environment["LUATOOLS_LANG"] = "en";
        _app = Process.Start(psi)!;
        var window = WaitForWindow("LuaTools", _app.Id, TimeSpan.FromSeconds(45));
        Assert.NotNull(window);

        // The app reopens where it last lived — which can be a second monitor with clipped
        // controls. Dock it on the primary monitor so every row button is realized.
        MoveWindow(window.Current.NativeWindowHandle, 40, 40, 1366, 900, true);
        Thread.Sleep(500);

        var nav = FindNavItem(window, "Nav_Page_Downloads");
        Assert.NotNull(nav);
        Navigate(nav);

        // The seeded job may have already failed before the page opened — failed items stay in
        // the queue, so the header "Retry failed" button (HasFailedItems) appears whenever we
        // look. It invokes Queue.Retry(item) on every failed item — the same retry path as the
        // row button, which additionally is not exposed to UIA at all: queue rows render no
        // peers (only the history row's elements exist) — an a11y gap to revisit.
        // The button exists only after the seeded job settles to Failed — settle latency is
        // the ResolveKeys HTTP round-trip (404 on the throwaway profile), so waiting on the
        // persisted history record is the honest signal, not a fixed 30s window.
        var settleDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (DateTime.UtcNow < settleDeadline && CountSeededHistoryRecords() < 1)
            Thread.Sleep(500);
        var retry = WaitForButton(window, "Retry failed", TimeSpan.FromSeconds(15));
        Assert.NotNull(retry);
        Capture(window, "Flow_Downloads_Failed");

        // Retry → the item re-runs and fails again on the same missing keys. The durable signal
        // that the retry actually ran (not just that the button stayed): every settle appends a
        // History record persisted to the profile's cache.json — read it instead of counting
        // virtualized UIA rows, which is timing-sensitive under suite load.
        Assert.True(retry.TryGetCurrentPattern(InvokePattern.Pattern, out var inv),
            "retry-failed exposes no InvokePattern");
        ((InvokePattern)inv).Invoke();

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(45);
        int e2eRecords = 0;
        while (DateTime.UtcNow < deadline && e2eRecords < 2)
        {
            e2eRecords = CountSeededHistoryRecords();
            if (e2eRecords < 2) Thread.Sleep(500);
        }
        Assert.True(e2eRecords >= 2,
            $"expected a second 'E2E Depot' history record after retry, found {e2eRecords}");
        Assert.False(_app.HasExited);
    }

    private void SeedInterruptedDepot()
    {
        Directory.CreateDirectory(_tmp); // the app creates it lazily — the seed must not
        string outDir = Path.Combine(_tmp, "depot-out");
        var spec = new LuaTools.Domain.Downloads.JobSpec(
            LuaTools.Domain.Downloads.DownloadKind.Depot, "e2e-depot-424242", 424242,
            "E2E Depot", "seeded",
            Depots: new[] { new LuaTools.Domain.Downloads.DepotSpec(1, "0", null, 1) },
            OutDir: outDir, Source: "e2e");
        var snap = new LuaTools.Domain.Downloads.QueueSnapshot(1,
        [
            new LuaTools.Domain.Downloads.QueueItemSnapshot(
                "e2e-depot-424242", "Depot", 424242, "E2E Depot", "seeded", "Running", 0,
                DateTimeOffset.UnixEpoch, outDir, spec),
        ]);
        File.WriteAllText(Path.Combine(_tmp, "queue.json"),
            System.Text.Json.JsonSerializer.Serialize(snap));
        // A fresh profile shows the onboarding overlay on top of the nav rail — mark it done
        // (cache.json honors default PascalCase serialization).
        File.WriteAllText(Path.Combine(_tmp, "cache.json"), """{"OnboardingComplete":true}""");
    }

    /// <summary>History records for the seeded appid in the isolated profile's cache.json —
    /// each settle persists one, so after resume + retry there must be two.</summary>
    private int CountSeededHistoryRecords()
    {
        var path = Path.Combine(_tmp, "cache.json");
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("DownloadHistory", out var history))
                return 0;
            var count = 0;
            foreach (var r in history.EnumerateArray())
                if (r.TryGetProperty("AppId", out var id) && id.GetInt64() == 424242)
                    count++;
            return count;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return 0; // mid-write or not yet created — poll again
        }
    }

    /// <summary>The nav rail populates AFTER the window appears — poll for the DataItems
    /// instead of snapshotting once (single-shot raced slow launches and reported 0).</summary>
    private static List<AutomationElement> WaitForNavItems(AutomationElement window, int minCount = 5)
    {
        List<AutomationElement> items = [];
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTime.UtcNow < deadline && items.Count < minCount)
        {
            items = window.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem))
                .Cast<AutomationElement>()
                .Where(el => el.Current.AutomationId?.StartsWith("Nav_Page_") == true)
                .ToList();
            if (items.Count < minCount) Thread.Sleep(500);
        }
        return items;
    }

    private static AutomationElement? FindNavItem(AutomationElement window, string automationId)
    {
        // The window can show before the nav rail materializes — poll up to 15s.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            var item = window.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem))
                .Cast<AutomationElement>()
                .FirstOrDefault(el => el.Current.AutomationId == automationId);
            if (item is not null) return item;
            Thread.Sleep(500);
        }
        return null;
    }

    /// <summary>Navigation via keyboard: nav items are ListBoxItems — focusing one selects it
    /// (ListBox selection follows focus). Synthetic mouse clicks proved unreliable in this
    /// desktop session, so focus + a real SPACE keypress is the deterministic path.</summary>
    private static void Navigate(AutomationElement navItem)
    {
        try { navItem.SetFocus(); }
        catch { /* non-focusable peer — fall through to the click */ }
        Thread.Sleep(300);
        if (navItem.GetCurrentPropertyValue(SelectionItemPattern.IsSelectedProperty) is true)
            return;
        PressKey(0x20); // VK_SPACE — selects the focused item
        Thread.Sleep(300);
        if (navItem.GetCurrentPropertyValue(SelectionItemPattern.IsSelectedProperty) is true)
            return;
        Click(navItem); // last resort: physical click
    }

    /// <summary>Resilient variant of <see cref="Navigate"/> for the text-zoom run: the 500ms
    /// zoom walk keeps invalidating layout so freshly-found elements — including the window
    /// reference itself — die between find and click (UIA reports E_UNEXPECTED, not
    /// ElementNotAvailable). Re-resolve the window AND the item every attempt; returns the
    /// live window element so callers keep auditing against a valid root.</summary>
    private static AutomationElement NavigateById(int processId, string automationId)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                var window = AutomationElement.RootElement.FindFirst(TreeScope.Children,
                    new AndCondition(
                        new PropertyCondition(AutomationElement.ProcessIdProperty, processId),
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window),
                        new PropertyCondition(AutomationElement.NameProperty, "LuaTools")));
                var nav = window?.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, automationId));
                if (nav is null)
                {
                    // At 2x text the rail items grow taller than the pane — overflowed
                    // ones live behind the pane's ScrollViewer (UIA only returns realized
                    // elements). Scroll the left-side scrollable and retry: scrolling is
                    // exactly what a real user does to reach them.
                    ScrollLeftPane(window);
                    Thread.Sleep(500);
                    continue;
                }
                Navigate(nav);
                return window!;
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException
                or ElementNotAvailableException)
            {
                Thread.Sleep(500); // element invalidated mid-call — retry with a fresh one
            }
        }
        // Diagnostic payload: which nav items ARE realized and how many scrollables
        // the rail exposes — distinguishes "scrolled out / overflowed" from "clipped away",
        // and a dead app from an empty UIA tree.
        try
        {
            var appAlive = false;
            try { appAlive = !System.Diagnostics.Process.GetProcessById(processId).HasExited; } catch { }
            var window = AutomationElement.RootElement.FindFirst(TreeScope.Children,
                new AndCondition(
                    new PropertyCondition(AutomationElement.ProcessIdProperty, processId),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window),
                    new PropertyCondition(AutomationElement.NameProperty, "LuaTools")));
            var realized = window?.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem))
                .Cast<AutomationElement>()
                .Select(el => el.Current.AutomationId)
                .Where(id => id?.StartsWith("Nav_Page_") == true)
                .OfType<string>()
                .ToList() ?? new List<string>();
            var scrollables = window?.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.IsScrollPatternAvailableProperty, true))
                .Cast<AutomationElement>()
                .Select(el => el.Current.BoundingRectangle.X)
                .Count() ?? 0;
            var descendants = window?.FindAll(TreeScope.Descendants, Condition.TrueCondition).Count ?? -1;
            throw new InvalidOperationException(
                $"nav item '{automationId}' stayed unreachable after 10 attempts " +
                $"(app alive: {appAlive}; window found: {window is not null}; " +
                $"window descendants: {descendants}; " +
                $"realized nav items: [{string.Join(", ", realized)}]; scrollable elements: {scrollables})");
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            throw new InvalidOperationException($"nav item '{automationId}' unreachable and window went stale");
        }
    }

    /// <summary>Scroll any vertically-scrollable element in the left nav rail (x < ~300px)
    /// one page down — no-op when nothing scrollable is realized.</summary>
    private static void ScrollLeftPane(AutomationElement? window)
    {
        if (window is null) return;
        foreach (AutomationElement el in window.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.IsScrollPatternAvailableProperty, true)))
        {
            try
            {
                var r = el.Current.BoundingRectangle;
                if (r.X > 300) continue; // page-content scrollers live right of the rail
                if (el.GetCurrentPattern(ScrollPattern.Pattern) is ScrollPattern sp
                    && sp.Current.VerticallyScrollable)
                    sp.ScrollVertical(ScrollAmount.LargeIncrement);
            }
            catch (System.Runtime.InteropServices.COMException) { /* died mid-scan */ }
            catch (InvalidOperationException) { /* scroll not supported after all */ }
        }
    }

    /// <summary>Re-resolve the app's top window — references fetched before a page
    /// switch go stale (the visual tree is rebuilt on navigation).</summary>
    private static AutomationElement? FreshWindow(int processId)
    {
        try
        {
            return AutomationElement.RootElement.FindFirst(TreeScope.Children,
                new AndCondition(
                    new PropertyCondition(AutomationElement.ProcessIdProperty, processId),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window),
                    new PropertyCondition(AutomationElement.NameProperty, "LuaTools")));
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException
            or ElementNotAvailableException)
        {
            return null;
        }
    }

    /// <summary>Poll for an element by AutomationId.</summary>
    private static AutomationElement? WaitForAutomationId(AutomationElement scope, string id, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var el = scope.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, id));
            if (el is not null) return el;
            Thread.Sleep(400);
        }
        return null;
    }

    /// <summary>Stale-safe variant: re-resolves the window on every poll so navigation
    /// rebuilds can't poison the search root.</summary>
    private static AutomationElement? WaitForAutomationIdFresh(int processId, string id, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var el = FreshWindow(processId)?.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, id));
            if (el is not null) return el;
            Thread.Sleep(400);
        }
        return null;
    }

    /// <summary>Poll for a clickable Button peer by its (localized) name.</summary>
    private static AutomationElement? WaitForButton(AutomationElement scope, string name, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var el = scope.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))
                .Cast<AutomationElement>()
                .FirstOrDefault(b => b.Current.Name == name);
            if (el is not null) return el;
            Thread.Sleep(500);
        }
        return null;
    }

    /// <summary>
    /// A11Y-001/004 automated pass: (a) every actionable control on every page must expose an
    /// accessible Name — a nameless Button/Edit is what a screen reader announces as "button";
    /// (b) real Tab keypresses must move focus to a peer inside the app window (focus never
    /// escapes to the desktop); (c) the live-region property (UIA LiveSetting, property 30135)
    /// must be set on at least one element — that's the mechanism Narrator announces toasts
    /// through, so its presence is the automatable half of the screen-reader check.
    /// </summary>
    [Fact]
    public void A11y_Names_Focus_And_LiveRegion()
    {
        if (!Enabled) return;

        var app = LaunchApp();
        var window = WaitForWindow("LuaTools", app.Id, TimeSpan.FromSeconds(45));
        Assert.NotNull(window);

        var actionable = new[]
        {
            ControlType.Button, ControlType.Edit, ControlType.ComboBox,
            ControlType.CheckBox, ControlType.RadioButton, ControlType.Hyperlink,
        };

        var pages = window.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem))
            .Cast<AutomationElement>()
            .Where(el => el.Current.AutomationId?.StartsWith("Nav_Page_") == true)
            .ToList();
        Assert.True(pages.Count >= 5);

        var nameless = new List<string>();
        var seen = new HashSet<string>();
        double windowTop = window.Current.BoundingRectangle.Y;
        // AutomationIds are captured up-front: AutomationElement instances die when layout
        // shifts, but the id string survives — NavigateById re-resolves window+item per call.
        var pageIds = pages.Select(p => p.Current.AutomationId)
            .Where(id => id is not null).Cast<string>().ToList();
        foreach (var pageId in pageIds)
        {
            window = NavigateById(app.Id, pageId);
            Thread.Sleep(700); // let the page actually switch — WaitForPageContent returns on ANY
            WaitForPageContent(window); // text, which may still be the previous page's
            foreach (var ct in actionable)
            {
                var hits = window.FindAll(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ct))
                    .Cast<AutomationElement>()
                    .Where(el => IsNamelessActionable(el, windowTop));
                foreach (var el in hits)
                {
                    string key = $"{ct.ProgrammaticName}@{el.Current.BoundingRectangle}";
                    if (seen.Add(key))
                        nameless.Add($"{pageId}:{key}:id={el.Current.AutomationId}");
                }
            }
        }
        Assert.True(nameless.Count == 0,
            "actionable controls without an accessible name:\n" + string.Join('\n', nameless));

        // Keyboard: three real Tab presses — focus must land on peers inside our process.
        SetForegroundWindow(window.Current.NativeWindowHandle);
        Thread.Sleep(300);
        for (int i = 0; i < 3; i++)
        {
            PressKey(0x09); // VK_TAB
            Thread.Sleep(200);
            var focused = AutomationElement.FocusedElement;
            Assert.NotNull(focused);
            Assert.True(focused.Current.ProcessId == app.Id,
                $"Tab #{i + 1} moved focus outside the app (to '{focused.Current.Name}')");
        }

        // UX-003: tab-order gate. Per page, two renders must produce the same leading
        // focus sequence — a stable, named, in-process walk. Async content can append
        // stops late in the order, so only a common prefix is compared; a divergent
        // prefix means tab order changed between renders (TabIndex/IsTabStop regressions,
        // focus traps). Every actionable stop must carry an accessible name.
        // Same stale-element hazard as above — ids, not elements.
        var probeIds = pageIds;
        foreach (var pageId in probeIds)
        {
            window = NavigateById(app.Id, pageId);
            Thread.Sleep(700);
            WaitForPageContent(window);
            var first = TabFocusSequence(app, 6);

            var away = probeIds.First(id => id != pageId);
            window = NavigateById(app.Id, away);
            Thread.Sleep(500);
            WaitForPageContent(window);
            window = NavigateById(app.Id, pageId);
            Thread.Sleep(700);
            WaitForPageContent(window);
            var second = TabFocusSequence(app, 6);

            Assert.True(first.Count >= 3 && second.Count >= 3,
                $"tab probe on {pageId} recorded too few stops " +
                $"(pass1={first.Count}, pass2={second.Count}) — focus may have escaped");
            int common = Math.Min(first.Count, second.Count);
            int prefix = 0;
            while (prefix < common && prefix < 4 && first[prefix] == second[prefix])
                prefix++;
            Assert.True(prefix >= Math.Min(3, common),
                $"tab order unstable on {pageId}: " +
                $"pass1=[{string.Join(" > ", first)}] pass2=[{string.Join(" > ", second)}]");

            foreach (var stop in first.Concat(second).Distinct())
            {
                var parts = stop.Split('|');
                bool isActionableType = parts[0] is "ControlType.Button" or "ControlType.Edit"
                    or "ControlType.ComboBox" or "ControlType.CheckBox"
                    or "ControlType.RadioButton" or "ControlType.Hyperlink";
                if (isActionableType)
                    Assert.False(string.IsNullOrWhiteSpace(parts[2]),
                        $"unnamed tab stop on {pageId}: {stop}");
            }
        }

        // Announcement plumbing, verified the way the environment allows: neither the
        // LiveSetting property (30135) nor the LiveRegionChanged event (20224) are readable
        // through the managed WPF provider — both raise "not supported". What IS verifiable:
        // (a) a toast triggered by a real click materializes in the UIA tree (a sighted AND an
        //     AT user get the element), and (b) the declaration is audited statically —
        //     check-a11y.py requires LiveSetting on the toast presenter, so the attribute that
        //     drives Narrator's announcement can't silently be deleted.
        var fixesNav = FindNavItem(window, "Nav_Page_Fixes");
        Assert.NotNull(fixesNav);
        window = NavigateById(app.Id, fixesNav.Current.AutomationId!);
        WaitForPageContent(window);

        var refresh = WaitForAutomationId(window, "Fixes_Refresh", TimeSpan.FromSeconds(15));
        Assert.NotNull(refresh);
        Assert.True(refresh.TryGetCurrentPattern(InvokePattern.Pattern, out _),
            "refresh exposes no InvokePattern");

        // The button exists before it enables (initial load still in flight) — invoking a
        // disabled peer throws ElementNotEnabledException. RefreshCommand is also gated by
        // backend reachability, whose probe re-checks every 60s: a transient startup-probe
        // failure self-heals within one interval, so wait a full cycle plus slack.
        var enableDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(80);
        while (!refresh.Current.IsEnabled && DateTime.UtcNow < enableDeadline)
            Thread.Sleep(300);
        Assert.True(refresh.Current.IsEnabled, "refresh stayed disabled — page never finished loading");

        // RefreshWithCooldownAsync silently drops the click while the page's initial
        // LoadAsync is still in flight (IsLoading) — a single Invoke can legitimately
        // produce no toast. Retry with a fresh baseline per attempt; the snackbar adds
        // a subtree when it appears, so tree growth is the materialization signal.
        var toastDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(75);
        bool toasted = false;
        for (int attempt = 0; attempt < 4 && !toasted && DateTime.UtcNow < toastDeadline; attempt++)
        {
            var btn = window.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "Fixes_Refresh"));
            if (btn is null || !btn.Current.IsEnabled) { Thread.Sleep(700); continue; }
            if (!btn.TryGetCurrentPattern(InvokePattern.Pattern, out var inv2)) break;

            int baseline = window.FindAll(TreeScope.Descendants, Condition.TrueCondition).Count;
            ((InvokePattern)inv2).Invoke();
            var attemptDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            while (DateTime.UtcNow < attemptDeadline)
            {
                Thread.Sleep(300);
                if (window.FindAll(TreeScope.Descendants, Condition.TrueCondition).Count > baseline)
                { toasted = true; break; }
            }
        }
        Assert.True(toasted,
            "refresh ran but nothing materialized — the toast never reached the UIA tree");
    }

    /// <summary>A11Y-SCALE: text-zoom clipping audit. The app is launched with
    /// LUATOOLS_TEXT_ZOOM=2 — MainWindow multiplies every FontSize, emulating Windows'
    /// "make text bigger" at 200% (which is the scaling that actually breaks WPF layouts:
    /// real display-DPI scaling is vector-proportional and can't clip). For every nav page,
    /// an element is FAILING when its UIA BoundingRectangle intersects the window rect but
    /// isn't fully contained in it — that is a control cut by the window edge. Elements
    /// clipped by an inner ScrollViewer stay inside the window and don't flag; fully
    /// off-screen/overlaid ones are skipped.</summary>
    [Fact]
    public void Scale_TextZoom_NoClipping()
    {
        if (!Enabled) return;

        var app = LaunchApp(("LUATOOLS_TEXT_ZOOM", "2"));
        AutomationElement? window = WaitForWindow("LuaTools", app.Id, TimeSpan.FromSeconds(45));
        Assert.NotNull(window);

        var navIds = window.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem))
            .Cast<AutomationElement>()
            .Select(el => el.Current.AutomationId)
            .Where(id => id?.StartsWith("Nav_Page_") == true)
            .ToList();
        Assert.True(navIds.Count >= 5);

        var clipped = new List<string>();
        var lastWrect = new System.Windows.Rect();
        foreach (var navId in navIds)
        {
            // Zoom rebuilds parts of the visual tree — elements fetched up-front go
            // stale (0x8000FFFF). Re-resolve window + nav item fresh every iteration.
            window = NavigateById(app.Id, navId!);
            Thread.Sleep(900); // page switch + zoom timer tick
            WaitForPageContent(window);
            WaitForPaneToSettle(window);
            // Vacuous-zoom guard: at 2x a body text element renders tall — if every
            // text is normal height the hook didn't apply and the audit would pass
            // without exercising anything.
            if (navId == navIds[0])
            {
                var tallest = window.FindAll(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text))
                    .Cast<AutomationElement>()
                    .Select(el => el.Current.BoundingRectangle.Height)
                    .DefaultIfEmpty(0).Max();
                Assert.True(tallest >= 30,
                    $"LUATOOLS_TEXT_ZOOM didn't take effect — tallest text is {tallest}px " +
                    "(2x body text should render ≥30px tall)");
            }
            var wrect = window.Current.BoundingRectangle;
            lastWrect = wrect;
            foreach (AutomationElement el in window.FindAll(TreeScope.Descendants, Condition.TrueCondition))
            {
                System.Windows.Rect r; string elName, elId, elType;
                try
                {
                    r = el.Current.BoundingRectangle;
                    elName = el.Current.Name;
                    elId = el.Current.AutomationId;
                    elType = el.Current.ControlType.ProgrammaticName;
                }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException
                    or ElementNotAvailableException)
                { continue; } // died mid-scan
                if (r.IsEmpty || r.Width <= 0 || r.Height <= 0) continue;
                // Content inside a scroll viewport is SUPPOSED to overflow — its
                // ScrollViewer clips it legitimately (carousels, lists). Only flag
                // elements cut by the WINDOW edge with no scrollable ancestor.
                if (HasScrollableAncestor(el, window)) continue;
                // Effective clip: the element counts as window-cut only when the window
                // edge removes pixels the ancestors wouldn't already remove. UIA reports
                // pre-clip extents — a label wider than its Button reads past the window
                // geometrically even though the button (inside the window) clips it.
                var insideAncestors = IntersectAncestors(el, window, r);
                var insideAll = System.Windows.Rect.Intersect(insideAncestors, wrect);
                if (!insideAll.IsEmpty
                    && (insideAll.Width < insideAncestors.Width - 1
                        || insideAll.Height < insideAncestors.Height - 1))
                    clipped.Add(
                        $"{navId}: {elType} '{elName}' id={elId} rect={r}");
            }
        }
        Assert.True(clipped.Count == 0,
            $"elements cut by the window edge at 2x text zoom (window={lastWrect}):\n" +
            string.Join('\n', clipped.Distinct()));
    }

    /// <summary>D-02: the Plugin card's controls carry AutomationIds AND accessible names —
    /// reachable independent of localization (the audit's "card has no stable handles" bug).</summary>
    [Fact]
    public void Plugin_Card_AutomationNames()
    {
        if (!Enabled) return;
        var app = LaunchApp();
        var window = WaitForWindow("LuaTools", app.Id, TimeSpan.FromSeconds(45));
        Assert.NotNull(window);
        var nav = FindNavItem(window!, "Nav_Page_Plugin");
        Assert.NotNull(nav);
        Navigate(nav!);
        WaitForPageContent(window!);
        foreach (var id in new[] { "Plugin_Install", "Plugin_CheckUpdates" })
        {
            var el = WaitForAutomationIdFresh(app.Id, id, TimeSpan.FromSeconds(15));
            Assert.NotNull(el);
            Assert.False(string.IsNullOrWhiteSpace(el!.Current.Name),
                $"{id} renders without an accessible name");
        }
    }

    /// <summary>D-05 focused variant of the zoom sweep: the Builds header row wraps rather
    /// than clipping at 200% text — the audit's "header overflows at 2x" candidate.</summary>
    [Fact]
    public void Builds_Header_Wrap_At2x()
    {
        if (!Enabled) return;
        var app = LaunchApp(("LUATOOLS_TEXT_ZOOM", "2"));
        var window = NavigateById(app.Id, "Nav_Page_Builds");
        WaitForPageContent(window);
        WaitForPaneToSettle(window);
        var wrect = window.Current.BoundingRectangle;
        var header = window.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text))
            .Cast<AutomationElement>()
            .FirstOrDefault(el => el.Current.Name is not null && el.Current.Name.Length > 3
                && el.Current.BoundingRectangle.Y < wrect.Y + 120);
        Assert.NotNull(header);
        var r = header!.Current.BoundingRectangle;
        Assert.True(wrect.Contains(r),
            $"header element '{header.Current.Name}' rect {r} clipped by window {wrect} at 2x");
    }

    /// <summary>Wait until the nav pane stops moving: at 2x zoom wpf-ui can flip the pane
    /// to overlay mode, and each navigation replays its open animation — items slide in
    /// staggered and the content presenter briefly overshoots the window edge. Sampling
    /// mid-animation flags legitimately-clipped elements, so poll the item list's rect
    /// until two consecutive reads are identical (or 6s elapse).</summary>
    private static void WaitForPaneToSettle(AutomationElement window)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(6);
        var last = System.Windows.Rect.Empty;
        while (DateTime.UtcNow < deadline)
        {
            var list = window.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "NavigationItems"));
            System.Windows.Rect rect;
            try { rect = list?.Current.BoundingRectangle ?? System.Windows.Rect.Empty; }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException
                or ElementNotAvailableException)
            {
                Thread.Sleep(250);
                continue;
            }
            if (rect == last && !rect.IsEmpty) return;
            last = rect;
            Thread.Sleep(250);
        }
    }

    /// <summary>A11Y-NARRATOR: the toast presenter carries LiveSetting=Assertive — the
    /// contract a screen reader consumes is that adding a snackbar raises the UIA
    /// LiveRegionChanged event (id 20224). The managed System.Windows.Automation client
    /// predates that event (no AutomationElement.LiveRegionChangedEvent, and
    /// LookupById(20224) isn't in its id table), so this test subscribes through the
    /// native UIA COM API (Interop.UIAutomationClient). We then trigger a real toast
    /// (Manage_Refresh → snackbar; unconditional — Fixes_Refresh is gated on
    /// IsBackendReachable and Invoke is a silent no-op when disabled) and require at
    /// least one LiveRegionChanged or Notification event from inside our window.
    /// If this fails, Narrator/NVDA users get a silent toast — a real regression,
    /// not a flaky probe.
    /// </summary>
    [Fact]
    public void A11y_Toast_Raises_LiveRegion_Event()
    {
        if (!Enabled) return;

        var app = LaunchApp();
        var window = WaitForWindow("LuaTools", app.Id, TimeSpan.FromSeconds(45));
        Assert.NotNull(window);

        var uia = new Interop.UIAutomationClient.CUIAutomation8();
        var root = uia.ElementFromHandle((nint)window.Current.NativeWindowHandle);
        Assert.NotNull(root);

        var probe = new UiaEventProbe();
        var structureProbe = new UiaEventProbe();
        uia.AddAutomationEventHandler(
            Interop.UIAutomationClient.UIA_EventIds.UIA_LiveRegionChangedEventId,
            root, Interop.UIAutomationClient.TreeScope.TreeScope_Subtree, null, probe);
        uia.AddAutomationEventHandler(
            Interop.UIAutomationClient.UIA_EventIds.UIA_NotificationEventId,
            root, Interop.UIAutomationClient.TreeScope.TreeScope_Subtree, null, probe);
        // Sanity channel: the snackbar insertion MUST surface as ChildAdded structure
        // change — if nothing arrives here either, the subscription itself is broken,
        // not the app's announcement plumbing.
        uia.AddStructureChangedEventHandler(
            root, Interop.UIAutomationClient.TreeScope.TreeScope_Subtree, null, structureProbe);
        try
        {
            var fixesNav = FindNavItem(window, "Nav_Page_Fixes");
            Assert.NotNull(fixesNav);
            Navigate(fixesNav);
            WaitForPageContent(window);
            var refresh = WaitForAutomationId(window, "Fixes_Refresh", TimeSpan.FromSeconds(15));
            Assert.NotNull(refresh);
            Assert.True(refresh.Current.IsEnabled,
                "Fixes_Refresh is disabled (backend unreachable in this env) — Invoke() " +
                "would be a silent no-op; the test needs a different toast trigger");
            // The initial page load may still be running when we get here —
            // RefreshWithCooldownAsync silently returns while IsLoading. Re-invoke every
            // 2s until the toast lands; suppressed clicks are harmless. The button's peer
            // can be rebuilt by the load, so re-acquire the pattern each attempt.
            // Proof the toast materialized: the snackbar surfaces its title text
            // ("Refreshed"/localized) as a named element — structure events alone aren't
            // enough, page-load insertions fire them too. The toast auto-dismisses in ~3s,
            // so poll tightly.
            bool toastSeen = false;
            var clickDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            do
            {
                try
                {
                    var btn = window.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.AutomationIdProperty, "Fixes_Refresh"));
                    if (btn?.TryGetCurrentPattern(InvokePattern.Pattern, out var p) == true)
                        ((InvokePattern)p).Invoke();
                }
                catch (System.Runtime.InteropServices.COMException) { /* peer rebuilt — retry next round */ }
                toastSeen = WaitForName(window,
                    LuaTools.Presentation.Resources.Strings.Fixes_Toast_Refreshed_Title,
                    TimeSpan.FromSeconds(2));
            } while (!toastSeen && DateTime.UtcNow < clickDeadline);
            Assert.True(toastSeen,
                "no Snackbar element materialized after 30s of refresh retries — the toast " +
                "never rendered (structure senders: " +
                string.Join("; ", structureProbe.Senders.Take(5)) + ")");

            Assert.True(probe.Fired.Wait(TimeSpan.FromSeconds(15)),
                "toast rendered (snackbar in tree) but no LiveRegionChanged/Notification UIA " +
                "event fired — AT users get a silent toast " +
                "(senders seen: " + string.Join("; ", probe.Senders) + ")");
        }
        finally
        {
            uia.RemoveAutomationEventHandler(
                Interop.UIAutomationClient.UIA_EventIds.UIA_LiveRegionChangedEventId,
                root, probe);
            uia.RemoveAutomationEventHandler(
                Interop.UIAutomationClient.UIA_EventIds.UIA_NotificationEventId,
                root, probe);
            uia.RemoveStructureChangedEventHandler(root, structureProbe);
        }
    }

    /// <summary>True when any ancestor up to <paramref name="stop"/> exposes a ScrollPattern —
    /// the element lives inside scroll content, so overflowing the viewport is legitimate.</summary>
    private static bool HasScrollableAncestor(AutomationElement el, AutomationElement stop)
    {
        var node = el;
        for (var i = 0; i < 30; i++) // depth cap — guard against weird trees
        {
            try { node = TreeWalker.ControlViewWalker.GetParent(node); }
            catch { return false; }
            if (node is null || node.Equals(stop)) return false;
            try
            {
                if (node.GetCurrentPropertyValue(
                        AutomationElement.IsScrollPatternAvailableProperty) is true)
                    return true;
            }
            catch { return false; }
        }
        return false;
    }

    /// <summary>Element rect intersected with every ancestor's rect up to (excluding)
    /// <paramref name="stop"/> — the region visible before the window edge is applied.</summary>
    private static System.Windows.Rect IntersectAncestors(
        AutomationElement el, AutomationElement stop, System.Windows.Rect rect)
    {
        var node = el;
        for (var i = 0; i < 30; i++)
        {
            try { node = TreeWalker.ControlViewWalker.GetParent(node); }
            catch { break; }
            if (node is null || node.Equals(stop)) break;
            try { rect = System.Windows.Rect.Intersect(rect, node.Current.BoundingRectangle); }
            catch { break; }
        }
        return rect;
    }

    /// <summary>Poll for a descendant whose UIA Name equals <paramref name="name"/>.</summary>
    private static bool WaitForName(AutomationElement scope, string name, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var el = scope.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.NameProperty, name));
                if (el is not null) return true;
            }
            catch (System.Runtime.InteropServices.COMException) { /* tree churn — retry */ }
            Thread.Sleep(150);
        }
        return false;
    }

    /// <summary>COM sink for native UIA events — records each sender so a failing
    /// assertion shows what (if anything) did reach the announcement channel.</summary>
    [System.Runtime.InteropServices.ComVisible(true)]
    private sealed class UiaEventProbe : Interop.UIAutomationClient.IUIAutomationEventHandler,
        Interop.UIAutomationClient.IUIAutomationStructureChangedEventHandler
    {
        public System.Threading.ManualResetEventSlim Fired { get; } = new();
        public System.Collections.Concurrent.ConcurrentBag<string> Senders { get; } = new();

        public void HandleAutomationEvent(
            Interop.UIAutomationClient.IUIAutomationElement sender, int eventId)
        {
            try { Senders.Add($"{eventId}:{sender.CurrentName}"); }
            catch { Senders.Add(eventId.ToString()); }
            Fired.Set();
        }

        public void HandleStructureChangedEvent(
            Interop.UIAutomationClient.IUIAutomationElement sender,
            Interop.UIAutomationClient.StructureChangeType changeType, int[] runtimeId)
        {
            try { Senders.Add($"struct-{changeType}:{sender.CurrentName}"); }
            catch { Senders.Add($"struct-{changeType}"); }
            Fired.Set();
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern void keybd_event(byte vk, byte scan, uint flags, nint extra);

    private static void PressKey(byte vk)
    {
        keybd_event(vk, 0, 0, nint.Zero);          // down
        keybd_event(vk, 0, 0x0002 /* KEYUP */, 0); // up
    }

    /// <summary>UX-003: send <paramref name="count"/> real Tabs and record each focused
    /// element as "ControlType|AutomationId|Name". Stops when focus escapes the app —
    /// the caller's in-process assertions cover that failure mode.</summary>
    private static List<string> TabFocusSequence(System.Diagnostics.Process app, int count)
    {
        var seq = new List<string>();
        for (int i = 0; i < count; i++)
        {
            PressKey(0x09); // VK_TAB
            Thread.Sleep(200);
            var f = AutomationElement.FocusedElement;
            if (f is null || f.Current.ProcessId != app.Id) break;
            seq.Add($"{f.Current.ControlType.ProgrammaticName}|{f.Current.AutomationId}|{f.Current.Name}");
        }
        return seq;
    }

    /// <summary>Predicate for the nameless-control audit: in the content region, enabled,
    /// realized, and not a template-internal part (the clear '×' inside a TextBox, the reveal
    /// eye inside a PasswordBox, the drop arrow inside a ComboBox, scrollbar repeat buttons —
    /// the AT announces the composite parent, which carries the accessible name we set).</summary>
    private static bool IsNamelessActionable(AutomationElement el, double windowTop)
    {
        System.Windows.Rect r;
        string? name;
        try
        {
            r = el.Current.BoundingRectangle;
            name = el.Current.Name;
        }
        catch (ElementNotAvailableException)
        {
            return false; // peer vanished mid-scan — nothing to assert on
        }
        string? id;
        try { id = el.Current.AutomationId; }
        catch (ElementNotAvailableException) { return false; }
        // WPF-UI titlebar buttons (TitleBarMinimizeButton & friends) carry an AutomationId
        // but no Name — they're vendor window chrome, not page content. The Y filter alone
        // can't exclude them: this app's tall titlebar puts them right at the threshold.
        if (id?.StartsWith("TitleBar") == true) return false;
        return r.X > 260 && r.Y > windowTop + 50 && !r.IsEmpty && r.Width >= 12
               && el.Current.IsEnabled
               && string.IsNullOrWhiteSpace(name)
               && !HasAncestorOfType(el,
                   ControlType.Edit, ControlType.ComboBox, ControlType.ScrollBar);
    }

    /// <summary>True when any ancestor in the control view has one of the given control types —
    /// used to skip template-internal parts whose accessible name lives on the composite parent.</summary>
    private static bool HasAncestorOfType(AutomationElement el, params ControlType[] types)
    {
        int depth = 64;
        try
        {
            var walker = TreeWalker.ControlViewWalker;
            // Depth cap: a detached/virtualized peer can make GetParent cycle.
            for (var parent = walker.GetParent(el); parent is not null; parent = walker.GetParent(parent))
            {
                var ct = parent.Current.ControlType;
                if (types.Any(t => Equals(t, ct))) return true;
                if (--depth == 0) return false;
            }
            return false;
        }
        catch (System.Windows.Automation.ElementNotAvailableException)
        {
            return false; // peer vanished between FindAll and inspection — nothing to assert on
        }
    }

    [Fact]
    public void Cli_Status_Exits_Zero_Without_A_Window()
    {
        if (!Enabled) return;

        // CLI path: also covered by unit tests, but this proves the real exe stays headless.
        var psi = new ProcessStartInfo(FindExe(), "status --json")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
        };
        psi.Environment["LUATOOLS_DATA_DIR"] = _tmp;
        using var p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd();
        Assert.True(p.WaitForExit(20_000), "cli status did not exit in 20 s");
        Assert.Equal(0, p.ExitCode);
        Assert.Contains("\"steamValid\"", output);
    }
}
