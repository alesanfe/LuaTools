using System.IO;
using System.IO.Compression;
using System.Text.Json;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using Xunit;

namespace LuaTools.Tests;

/// <summary>OBS-002: diagnostic package — anonymization + contents.</summary>
public class DiagnosticsServiceTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), $"diag_{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { if (Directory.Exists(_tmp)) Directory.Delete(_tmp, recursive: true); } catch { }
    }

    [Fact]
    public void Sanitizer_Strips_User_Profile_And_Username()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string input = $"error at {profile}\\cache\\file.bin for user {Environment.UserName}";
        string scrubbed = DiagnosticsSanitizer.Scrub(input);
        Assert.DoesNotContain(profile, scrubbed);
        Assert.DoesNotContain(Environment.UserName, scrubbed);
        Assert.Contains("%USERPROFILE%", scrubbed);
    }

    [Fact]
    public void Sanitizer_Also_Redacts_Secrets()
    {
        string input = "call failed apikey=deadbeef123 retry";
        Assert.DoesNotContain("deadbeef123", DiagnosticsSanitizer.Scrub(input));
    }

    [Fact]
    public async Task Collect_Produces_All_Sections()
    {
        var svc = new DiagnosticsService(new SettingsService(), _tmp);
        var report = await svc.CollectAsync();
        Assert.False(string.IsNullOrEmpty(report.Environment.OsVersion));
        Assert.False(string.IsNullOrEmpty(report.Versions.GuiVersion));
        Assert.NotEmpty(report.Services);   // probes skipped in tests but section present
        Assert.NotEmpty(report.Config);     // settings snapshot
    }

    [Fact]
    public async Task Collect_Config_Excludes_Secret_Sounding_Props()
    {
        var svc = new DiagnosticsService(new SettingsService(), _tmp);
        var report = await svc.CollectAsync();
        // HubcapApiKey must never ship — "key" is in the sensitive fragment list.
        Assert.DoesNotContain(report.Config.Keys, k => k.Contains("key", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(report.Config.Keys, k => k.Contains("token", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Export_Writes_Zip_With_Report_And_Sanitized_Log()
    {
        // Seed a log file with a line containing a path that must be anonymized.
        Directory.CreateDirectory(_tmp);
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        File.WriteAllLines(Path.Combine(_tmp, "luatools-20990101.log"),
        [
            $$"""{"ts":"2026-01-01T00:00:00Z","lvl":"INF","cat":"t","msg":"x at {{profile}}\foo"}"""
        ]);

        var svc = new DiagnosticsService(new SettingsService(), _tmp);
        string zipPath = Path.Combine(_tmp, "out.zip");
        await svc.ExportAsync(zipPath);

        using var zip = ZipFile.OpenRead(zipPath);
        Assert.NotNull(zip.GetEntry("report.json"));
        Assert.NotNull(zip.GetEntry("logtail.log"));
        Assert.NotNull(zip.GetEntry("inventory.txt"));

        using var reader = new StreamReader(zip.GetEntry("logtail.log")!.Open());
        string log = await reader.ReadToEndAsync();
        Assert.DoesNotContain(profile, log);
        Assert.Contains("%USERPROFILE%", log);

        using var rj = new StreamReader(zip.GetEntry("report.json")!.Open());
        using var doc = JsonDocument.Parse(await rj.ReadToEndAsync());
        Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
    }

    [Fact]
    public void DescribeContents_Lists_Every_Section_For_Preview()
    {
        var contents = DiagnosticsService.DescribeContents();
        Assert.True(contents.Count >= 7);
        Assert.Contains(contents, c => c.StartsWith("environment"));
        Assert.Contains(contents, c => c.StartsWith("config"));
        Assert.Contains(contents, c => c.StartsWith("metrics"));
    }

    [Fact]
    public async Task Export_Inventory_Carries_The_Forma_Exclusion_List()
    {
        Directory.CreateDirectory(_tmp);
        var svc = new DiagnosticsService(new SettingsService(), _tmp);
        string zipPath = Path.Combine(_tmp, "inv.zip");
        await svc.ExportAsync(zipPath);

        using var zip = ZipFile.OpenRead(zipPath);
        using var reader = new StreamReader(zip.GetEntry("inventory.txt")!.Open());
        string inv = await reader.ReadToEndAsync();
        Assert.Contains("CONTENTS", inv);
        Assert.Contains("EXCLUSIONS", inv);
        foreach (string item in DiagnosticsService.DescribeExclusions())
            Assert.Contains($"- {item}", inv);
    }

    [Fact]
    public async Task Export_Report_Never_Contains_Secret_Sounding_Values()
    {
        Directory.CreateDirectory(_tmp);
        var settings = new SettingsService { HubcapApiKey = "super-secret-api-key-9876" };
        var svc = new DiagnosticsService(settings, _tmp);
        string zipPath = Path.Combine(_tmp, "rep.zip");
        await svc.ExportAsync(zipPath);

        using var zip = ZipFile.OpenRead(zipPath);
        using var reader = new StreamReader(zip.GetEntry("report.json")!.Open());
        string json = await reader.ReadToEndAsync();
        Assert.DoesNotContain("super-secret-api-key-9876", json);
        Assert.DoesNotContain("HubcapApiKey", json); // field excluded entirely, not just redacted
    }

    [Fact]
    public void DescribeExclusions_Names_The_Hard_Boundaries()
    {
        var ex = DiagnosticsService.DescribeExclusions();
        Assert.Contains(ex, e => e.Contains("credentials"));
        Assert.Contains(ex, e => e.Contains("depot"));
        Assert.Contains(ex, e => e.Contains("file contents", StringComparison.OrdinalIgnoreCase));
        Assert.True(ex.Count >= 5);
    }
}

/// <summary>OBS-003: local metrics store.</summary>
public class MetricsServiceTests
{
    [Fact]
    public void Increment_Counts_With_Tags()
    {
        var m = new MetricsService();
        m.Increment("download.failure", ("kind", "manifest"), ("reason", "network"));
        m.Increment("download.failure", ("kind", "manifest"), ("reason", "network"));
        m.Increment("download.failure", ("kind", "manifest"), ("reason", "integrity"));

        var snap = m.Snapshot();
        Assert.Equal(2, snap.Counters["download.failure{kind=manifest,reason=network}"]);
        Assert.Equal(1, snap.Counters["download.failure{kind=manifest,reason=integrity}"]);
    }

    [Fact]
    public void RecordDuration_Aggregates()
    {
        var m = new MetricsService();
        m.RecordDuration("download.ms", 100, ("kind", "plugin"));
        m.RecordDuration("download.ms", 300, ("kind", "plugin"));

        var t = m.Snapshot().Timings["download.ms{kind=plugin}"];
        Assert.Equal(2, t.Count);
        Assert.Equal(200, t.AvgMs);
        Assert.Equal(100, t.MinMs);
        Assert.Equal(300, t.MaxMs);
    }

    [Fact]
    public void Static_Sink_NoOps_Before_Assigned_And_Records_After()
    {
        Metrics.Current = null;
        Metrics.Increment("x"); // must not throw
        var m = new MetricsService();
        Metrics.Current = m;
        Metrics.Increment("x", ("a", "b"));
        Assert.Equal(1, m.Snapshot().Counters["x{a=b}"]);
        Metrics.Current = null;
    }

    [Fact]
    public void Tag_Values_Are_Clamped_To_32_Chars()
    {
        var m = new MetricsService();
        m.Increment("y", ("reason", new string('z', 100)));
        Assert.Equal(1, m.Snapshot().Counters[$"y{{reason={new string('z', 32)}}}"]);
    }
}

/// <summary>RES-003: per-origin circuit breaker with simulated clock.</summary>
public class CircuitBreakerTests
{
    private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private CircuitBreakerService NewBreaker() => new(() => _now);

    [Fact]
    public void Five_Faults_Open_The_Circuit()
    {
        var b = NewBreaker();
        string h = "dead.example";
        for (int i = 0; i < 4; i++) { b.Acquire(h); b.ReportFault(h); }
        b.Acquire(h); // 5th attempt still allowed while counting
        b.ReportFault(h);

        var ex = Assert.Throws<CircuitOpenException>(() => b.Acquire(h));
        Assert.Equal(h, ex.Host);
    }

    [Fact]
    public void Open_Circuit_Closes_After_The_Cooldown()
    {
        var b = NewBreaker();
        string h = "dead.example";
        for (int i = 0; i < 5; i++) { b.Acquire(h); b.ReportFault(h); }

        _now += TimeSpan.FromSeconds(30);
        Assert.Throws<CircuitOpenException>(() => b.Acquire(h));

        _now += TimeSpan.FromSeconds(31); // past the 60s window
        b.Acquire(h);                      // HalfOpen probe allowed
        b.ReportSuccess(h);                // probe succeeded → closed again
        b.Acquire(h);
    }

    [Fact]
    public void Failed_Probe_Reopens_Immediately()
    {
        var b = NewBreaker();
        string h = "dead.example";
        for (int i = 0; i < 5; i++) { b.Acquire(h); b.ReportFault(h); }
        _now += TimeSpan.FromSeconds(61);
        b.Acquire(h);
        b.ReportFault(h);                  // probe failed → back to open, new window
        Assert.Throws<CircuitOpenException>(() => b.Acquire(h));
        _now += TimeSpan.FromSeconds(61);
        b.Acquire(h);                      // next probe allowed
    }

    [Fact]
    public void HalfOpen_Allows_A_Single_Probe()
    {
        var b = NewBreaker();
        string h = "dead.example";
        for (int i = 0; i < 5; i++) { b.Acquire(h); b.ReportFault(h); }
        _now += TimeSpan.FromSeconds(61);
        b.Acquire(h); // the one probe
        Assert.Throws<CircuitOpenException>(() => b.Acquire(h)); // second concurrent refused
    }

    [Fact]
    public void Success_Resets_The_Failure_Count()
    {
        var b = NewBreaker();
        string h = "flaky.example";
        for (int i = 0; i < 4; i++) { b.Acquire(h); b.ReportFault(h); }
        b.Acquire(h); b.ReportSuccess(h); // streak broken
        for (int i = 0; i < 4; i++) { b.Acquire(h); b.ReportFault(h); }
        b.Acquire(h); // still only 4 in a row → closed
        b.ReportFault(h);
        Assert.Throws<CircuitOpenException>(() => b.Acquire(h));
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.NotFound, false)]        // a valid answer, not a fault
    [InlineData(System.Net.HttpStatusCode.Unauthorized, false)]    // auth problem, not host down
    [InlineData(System.Net.HttpStatusCode.InternalServerError, true)]
    [InlineData(System.Net.HttpStatusCode.BadGateway, true)]
    [InlineData((System.Net.HttpStatusCode)429, true)]             // shedding load
    [InlineData(System.Net.HttpStatusCode.RequestTimeout, true)]
    public void Fault_Classification(System.Net.HttpStatusCode code, bool isFault)
    {
        Assert.Equal(isFault, CircuitBreakingHandler.IsServiceFault(code));
    }

    [Fact]
    public void Snapshot_Only_Reports_Unhealthy_Hosts()
    {
        var b = NewBreaker();
        b.Acquire("ok.example"); b.ReportSuccess("ok.example");
        b.Acquire("bad.example"); b.ReportFault("bad.example");
        var snap = b.Snapshot();
        Assert.DoesNotContain("ok.example", snap.Keys);
        Assert.Contains("bad.example", snap.Keys);
    }
}

/// <summary>RES-004: tri-state connectivity with fake probes.</summary>
public class ConnectivityServiceTests
{
    private static ConnectivityService With(Func<string, CancellationToken, Task<ProbeResult>> probe)
        => new(probe, noTimer: true);

    private static Task<ProbeResult> P(ProbeResult r) => Task.FromResult(r);

    [Fact]
    public async Task Backend_Reachable_Is_Online()
    {
        var c = With((_, _ct) => P(ProbeResult.Reachable));
        await c.CheckNowAsync();
        Assert.Equal(ConnectivityStatus.Online, c.Status);
    }

    [Fact]
    public async Task Backend_ServerFault_Is_BackendUnavailable_No_Neutral_Probe_Needed()
    {
        bool neutralCalled = false;
        var c = With((url, _ct) =>
        {
            if (url == ConnectivityService.NeutralProbeUrl) neutralCalled = true;
            return P(ProbeResult.ServerFault);
        });
        await c.CheckNowAsync();
        Assert.Equal(ConnectivityStatus.BackendUnavailable, c.Status);
        Assert.False(neutralCalled); // a 5xx proves the network works; no neutral probe needed
    }

    [Fact]
    public async Task Backend_Unreachable_Plus_Neutral_Ok_Is_BackendUnavailable()
    {
        var c = With((url, _ct) => P(url == ConnectivityService.BackendProbeUrl
            ? ProbeResult.Unreachable : ProbeResult.Reachable));
        await c.CheckNowAsync();
        Assert.Equal(ConnectivityStatus.BackendUnavailable, c.Status);
    }

    [Fact]
    public async Task Everything_Unreachable_Is_Offline()
    {
        var c = With((_, _ct) => P(ProbeResult.Unreachable));
        await c.CheckNowAsync();
        Assert.Equal(ConnectivityStatus.Offline, c.Status);
    }

    [Fact]
    public async Task CircuitOpen_On_Backend_Is_BackendUnavailable()
    {
        var c = With((_, _ct) => P(ProbeResult.CircuitOpen));
        await c.CheckNowAsync();
        Assert.Equal(ConnectivityStatus.BackendUnavailable, c.Status);
    }

    [Fact]
    public async Task StatusChange_Fires_Event_Once()
    {
        bool reachable = true;
        var c = With((_, _ct) => P(reachable ? ProbeResult.Reachable : ProbeResult.Unreachable));
        int events = 0;
        c.StatusChanged += (_, _) => events++;
        await c.CheckNowAsync();          // Online (initial default) → no event
        Assert.Equal(0, events);
        reachable = false;
        await c.CheckNowAsync();          // → Offline
        Assert.Equal(1, events);
        await c.CheckNowAsync();          // still Offline → no repeat
        Assert.Equal(1, events);
    }
}
