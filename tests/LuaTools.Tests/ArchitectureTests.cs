using System.IO;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using NetArchTest.Rules;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// Architecture gates (clean-architecture proposal adoption, phased: rules over the current
/// single-assembly namespaces instead of new projects). Each test encodes a layering rule the
/// codebase satisfies TODAY — its purpose is to fail when new code violates the boundary, the
/// same role the multi-assembly split would enforce at compile time later:
///   Presentation (ViewModels/Views) — binding + navigation only; no HttpClient, Process, or
///     direct filesystem/process/URL-opening calls (those live behind services/ports).
///   Services — infrastructure-facing; must not depend on presentation types or WPF outside
///     the platform/notification ports (Platform.*, ToastService, SteamService).
///   Models — dependency-free domain types.
/// </summary>
[Trait("Category", "Architecture")]
public class ArchitectureTests
{
    // Anchored on a concrete GUI type — never on a contract that can move layers again.
    // (App is the WPF entry point: it cannot leave the presentation assembly.)
    private static readonly NetArchTest.Rules.Types Gui =
        NetArchTest.Rules.Types.InAssembly(typeof(LuaTools.Presentation.App).Assembly);

    private static readonly NetArchTest.Rules.Types Domain =
        NetArchTest.Rules.Types.InAssembly(typeof(AppFailure).Assembly);

    private static readonly NetArchTest.Rules.Types Application =
        NetArchTest.Rules.Types.InAssembly(typeof(IFileSystem).Assembly);

    // Infrastructure assembly anchor — a public impl type that lives where the process
    // boundary is touched (HTTP clients). Never anchor on an internal or movable type.
    private static readonly NetArchTest.Rules.Types Infra =
        NetArchTest.Rules.Types.InAssembly(typeof(AppHttp).Assembly);

    private static bool Ok(TestResult r) => r.IsSuccessful;

    private static IEnumerable<Type> FailingTypes(TestResult r) =>
        r.FailingTypes ?? Enumerable.Empty<Type>();

    // ── Presentation must not reach infrastructure APIs ──────────────────────

    [Fact]
    public void Presentation_DoesNotUse_HttpClient()
    {
        var r = Gui.That().ResideInNamespace("LuaTools.Presentation.ViewModels")
            .Or().ResideInNamespace("LuaTools.Presentation.Views")
            .ShouldNot().HaveDependencyOn("System.Net.Http")
            .GetResult();
        Assert.True(Ok(r), string.Join(", ", FailingTypes(r).Select(t => t.FullName)));
    }

    [Fact]
    public void Presentation_DoesNotStartProcesses()
    {
        // Process.Start lives behind SteamService.OpenUrl/ShowInExplorer; VMs must use the port.
        var r = Gui.That().ResideInNamespace("LuaTools.Presentation.ViewModels")
            .Or().ResideInNamespace("LuaTools.Presentation.Views")
            .ShouldNot().HaveDependencyOn("System.Diagnostics.Process")
            .GetResult();
        Assert.True(Ok(r), string.Join(", ", FailingTypes(r).Select(t => t.FullName)));
    }

    // ── Services must not reach back into presentation ───────────────────────

    [Fact]
    public void Services_DoNotDependOn_Presentation()
    {
        // Exception, by design: HttpServerService is the plugin-popup bridge — its whole job is
        // mirroring the app's ViewModels into the Steam-plugin context (headless add flow drives
        // the real AddViewModel/FixesViewModel). It's a presentation-adjacent port, not a
        // normal infrastructure service; extracting a VM-driving abstraction is a deliberate
        // refactor, not a rename.
        var r = Gui.That().ResideInNamespace("LuaTools.Presentation.Services")
            .And().DoNotHaveNameEndingWith("HttpServerService")
            // WpfDialogService hosts AppMessageDialog — a Views type it owns as the platform
            // dialog port (same shape as HttpServerService driving VMs: the port IS the bridge).
            .And().DoNotHaveNameEndingWith("WpfDialogService")
            .ShouldNot().HaveDependencyOnAny("LuaTools.Presentation.ViewModels", "LuaTools.Presentation.Views")
            .GetResult();
        Assert.True(Ok(r), string.Join(", ", FailingTypes(r).Select(t => t.FullName)));
    }

    // ── Assembly-level layering (BACKLOG §7 split) ───────────────────────────

    [Fact]
    public void Domain_DependsOn_Nothing_In_The_Solution()
    {
        // The domain assembly is the innermost ring: no presentation, no application, no infra.
        var r = Domain.ShouldNot()
            .HaveDependencyOnAny("LuaTools.Presentation", "LuaTools.Application", "LuaTools.Infrastructure")
            .GetResult();
        Assert.True(Ok(r), string.Join(", ", FailingTypes(r).Select(t => t.FullName)));
    }

    [Fact]
    public void Domain_Uses_No_Infrastructure_Apis()
    {
        // No network, no processes, no WPF — domain types must be testable without doubles of
        // anything but their own arguments. (System.IO.File etc. is allowed nowhere either, but
        // NetArchTest counts namespace strings; these three are the meaningful outer-world gates.)
        var r = Domain.ShouldNot().HaveDependencyOnAny(
                "System.Net.Http", "System.Diagnostics.Process",
                "System.Windows", "Wpf.Ui", "PresentationFramework")
            .GetResult();
        Assert.True(Ok(r), string.Join(", ", FailingTypes(r).Select(t => t.FullName)));
    }

    [Fact]
    public void Application_DoesNotDependOn_Presentation_Or_Wpf()
    {
        // Application.Abstractions holds ports: interfaces + null-objects only. Depending on the
        // GUI assembly would invert the dependency arrow.
        var r = Application.ShouldNot().HaveDependencyOnAny(
                "LuaTools.Presentation", "LuaTools.Infrastructure", "System.Windows", "Wpf.Ui", "PresentationFramework")
            .GetResult();
        Assert.True(Ok(r), string.Join(", ", FailingTypes(r).Select(t => t.FullName)));
    }

    [Fact]
    public void Application_Uses_No_Network_Or_Processes()
    {
        var r = Application.ShouldNot().HaveDependencyOnAny(
                "System.Net.Http", "System.Diagnostics.Process")
            .GetResult();
        Assert.True(Ok(r), string.Join(", ", FailingTypes(r).Select(t => t.FullName)));
    }

    [Fact]
    public void Legacy_Models_Namespace_Is_Gone()
    {
        // LuaTools.Presentation.Models was dissolved into LuaTools.Domain — keep it gone so no type
        // drifts back into the presentation assembly's "models" bucket.
        var r = Gui.That().ResideInNamespace("LuaTools.Presentation.Models").GetTypes();
        Assert.Empty(r);
    }

    [Fact]
    public void ViewModels_DoNotDependOn_Views()
    {
        var r = Gui.That().ResideInNamespace("LuaTools.Presentation.ViewModels")
            .ShouldNot().HaveDependencyOn("LuaTools.Presentation.Views")
            .GetResult();
        Assert.True(Ok(r), string.Join(", ", FailingTypes(r).Select(t => t.FullName)));
    }

    /// <summary>B-02/K-02 part 1: ViewModels must not reference control/dispatcher-level WPF
    /// namespaces. These have no legitimate transitive route into a VM, so the type-graph gate
    /// is exact — any hit is a real violation.</summary>
    [Fact]
    public void ViewModels_DoNotUse_Wpf_Controls_Or_Threading()
    {
        var r = Gui.That().ResideInNamespace("LuaTools.Presentation.ViewModels")
            .ShouldNot().HaveDependencyOnAny(
                "System.Windows.Controls",   // UserControl, Button, …
                "System.Windows.Threading",  // Dispatcher, DispatcherTimer
                "Wpf.Ui")
            .GetResult();
        Assert.True(Ok(r), string.Join(", ", FailingTypes(r).Select(t => t.FullName)));
    }

    /// <summary>B-02/K-02 part 2: source-level ban for the interactive APIs that DO ride into the
    /// type graph through innocent types (CollectionViewSource → DependencyObject lives in
    /// System.Windows, so NetArchTest can't separate them). Scanning the VM sources directly
    /// pins the actual banned CALLS: native dialogs, Application.Current, Dispatcher, Clipboard.
    /// A-02 migrated the last 29 call sites — this gate keeps them at zero.</summary>
    [Fact]
    public void ViewModels_Source_Contains_No_Interactive_Wpf_Calls()
    {
        var vmDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "src", "LuaTools.Presentation.Wpf", "ViewModels"));
        if (!Directory.Exists(vmDir)) // fallback for runners that don't mirror the repo layout
            vmDir = Path.Combine(Environment.GetEnvironmentVariable("LUATOOLS_SRC") ?? "", "src",
                "LuaTools.Presentation.Wpf", "ViewModels");
        Assert.True(Directory.Exists(vmDir), $"ViewModels dir not found: {vmDir}");

        string[] banned =
        [
            "MessageBox",                  // native dialog — use IDialogService
            "System.Windows.Application",  // use IUiMarshaller
            "Application.Current",         // same, unqualified
            ".Dispatcher",                 // use IUiMarshaller
            "System.Windows.Clipboard",    // use ClipboardHelper
            "Dispatcher.Invoke",           // use IUiMarshaller
        ];

        var offenders = Directory.EnumerateFiles(vmDir, "*.cs", SearchOption.AllDirectories)
            .SelectMany(f => File.ReadLines(f)
                .Select((line, i) => (file: Path.GetFileName(f), line: i + 1, text: line))
                .Where(x => banned.Any(b => x.text.Contains(b, StringComparison.Ordinal))
                            && !x.text.TrimStart().StartsWith("//", StringComparison.Ordinal)))
            .Select(x => $"{x.file}:{x.line}: {x.text.Trim()}")
            .ToList();
        Assert.True(offenders.Count == 0,
            "interactive-WPF calls in ViewModels (use IDialogService/IUiMarshaller/ClipboardHelper):\n"
            + string.Join('\n', offenders));
    }

    // ── Services stay UI-framework-free outside the platform ports ───────────

    [Fact]
    public void NonPlatform_Services_DoNotUse_Wpf()
    {
        // Ports that legitimately touch WPF: Platform.* (UI marshaller, tray), ToastService
        // (builds snackbar UI) and SteamService (clipboard + shell integration service).
        var r = Gui.That().ResideInNamespace("LuaTools.Presentation.Services")
            .And().DoNotResideInNamespace("LuaTools.Presentation.Services.Platform")
            .And().DoNotHaveNameEndingWith("ToastService")
            .And().DoNotHaveNameEndingWith("SteamService")
            .ShouldNot().HaveDependencyOnAny(
                "System.Windows.Controls", "System.Windows.Media",
                "System.Windows.Threading", "Wpf.Ui")
            .GetResult();
        Assert.True(Ok(r), string.Join(", ", FailingTypes(r).Select(t => t.FullName)));
    }

    // ── Infrastructure stays below Application/Domain — never reaches WPF or GUI ──

    [Fact]
    public void Infrastructure_DoesNotDependOn_Gui_Or_Presentation()
    {
        // Infra implements ports; depending on the GUI assembly would invert the arrow.
        // (LuaTools.Presentation.* catches both the assembly and any stray namespace reference.)
        var r = Infra.ShouldNot().HaveDependencyOnAny(
                "LuaTools.Presentation", "System.Windows", "Wpf.Ui", "PresentationFramework")
            .GetResult();
        Assert.True(Ok(r), string.Join(", ", FailingTypes(r).Select(t => t.FullName)));
    }

    [Fact]
    public void Infrastructure_Lives_In_Its_Own_Namespace()
    {
        // Everything in the Infra assembly hangs off LuaTools.Infrastructure.* — a moved type
        // still declaring LuaTools.Presentation.* would hide the boundary from both readers and gates.
        var r = Infra.ShouldNot().ResideInNamespace("LuaToolsGui").And()
            .ResideInNamespace("LuaTools.Presentation").GetResult();
        Assert.True(Ok(r), string.Join(", ", FailingTypes(r).Select(t => t.FullName)));
    }

    [Fact]
    public void Infrastructure_Uses_No_Resources_Bundle()
    {
        // UI-facing strings stay in the presentation layer; Infra errors are plain text or
        // typed results, never Resources.Strings lookups.
        var r = Infra.ShouldNot().HaveDependencyOn("LuaTools.Presentation.Resources")
            .GetResult();
        Assert.True(Ok(r), string.Join(", ", FailingTypes(r).Select(t => t.FullName)));
    }

    // ── Archive reads go through ONE door ────────────────────────────────────

    /// <summary>
    /// Source-level gate for the unified extraction contract: <c>ArchiveReader</c> is the
    /// only file allowed to name SharpCompress types, and NO source file may use the
    /// read-side APIs of System.IO.Compression on untrusted input (<c>ZipArchiveMode.Read</c>,
    /// <c>ZipFile.OpenRead</c>, <c>ExtractToDirectory</c>, <c>ZipArchiveEntry</c>,
    /// <c>ExtractToFile</c>). Write-side zip creation (<c>ZipArchiveMode.Create</c>,
    /// <c>ZipFile.CreateFromDirectory</c>) stays legal — those produce our own files.
    /// </summary>
    [Fact]
    public void Archive_Reads_Go_Through_ArchiveReader_Only()
    {
        var srcDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "src"));
        if (!Directory.Exists(srcDir))
            srcDir = Path.Combine(Environment.GetEnvironmentVariable("LUATOOLS_SRC") ?? "", "src");
        Assert.True(Directory.Exists(srcDir), $"src dir not found: {srcDir}");

        // SharpCompress internals — only the single door may name them.
        string[] sharpCompressTokens =
        [
            "SharpCompress", "ArchiveFactory", "OpenEntryStream",
            "IArchiveEntry", "SevenZipArchive", "TarArchive", "RarArchive",
        ];
        // Read-side System.IO.Compression — banned in EVERY file, door included.
        string[] zipReadTokens =
        [
            "ZipArchiveMode.Read", "ZipFile.OpenRead", "ExtractToDirectory",
            "ZipArchiveEntry", "ExtractToFile",
        ];
        string door = "LuaTools.Infrastructure/FileSystem/ArchiveReader.cs";

        var offenders = new List<string>();
        foreach (string file in Directory.EnumerateFiles(srcDir, "*.cs", SearchOption.AllDirectories))
        {
            bool isDoor = file.Replace('\\', '/').EndsWith(door, StringComparison.OrdinalIgnoreCase);
            foreach ((string line, int n) in File.ReadLines(file).Select((l, i) => (l, i + 1)))
            {
                string t = line.TrimStart();
                if (t.StartsWith("//", StringComparison.Ordinal)) continue; // comments may cite the APIs
                foreach (string tok in zipReadTokens)
                    if (line.Contains(tok, StringComparison.Ordinal))
                        offenders.Add($"{file}:{n}: banned read API '{tok}'");
                if (isDoor) continue;
                foreach (string tok in sharpCompressTokens)
                    if (line.Contains(tok, StringComparison.Ordinal))
                        offenders.Add($"{file}:{n}: SharpCompress token '{tok}' outside ArchiveReader.cs");
                // `new ZipArchive(stream)` defaults to Read mode — only the explicit
                // Create overload (DiagnosticsService's own output) is legal.
                if (line.Contains("new ZipArchive(", StringComparison.Ordinal)
                    && !line.Contains("ZipArchiveMode.Create", StringComparison.Ordinal))
                    offenders.Add($"{file}:{n}: ZipArchive without ZipArchiveMode.Create (read mode?)");
            }
        }
        Assert.True(offenders.Count == 0,
            "archive reads must go through ArchiveReader/SafeExtractor — direct archive APIs found:\n"
            + string.Join('\n', offenders));
    }

    // ── CLI stays headless ───────────────────────────────────────────────────

    [Fact]
    public void Cli_DoesNotUse_Wpf()
    {
        var r = Gui.That().ResideInNamespace("LuaTools.Presentation.Cli")
            .ShouldNot().HaveDependencyOnAny(
                "System.Windows.Controls", "System.Windows.Media", "Wpf.Ui")
            .GetResult();
        Assert.True(Ok(r), string.Join(", ", FailingTypes(r).Select(t => t.FullName)));
    }
}
