using System.Diagnostics;
using System.IO;
using System.Text.Json;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Domain.Downloads;
using Xunit;
using Xunit.Abstractions;

namespace LuaTools.Tests;

/// <summary>
/// ISO-002: reproducible micro-benchmarks for the cases measurable without a live Steam/backend
/// (cold start, cached start, 100-item query and update-apply need the real app — documented as
/// manual steps in METRICS.md). Run: <c>dotnet test --filter Category=Benchmark</c>.
/// Each result is printed as <c>BENCH name value unit</c> so release notes can quote it.
/// </summary>
[Trait("Category", "Benchmark")]
public class Benchmarks : IDisposable
{
    private readonly ITestOutputHelper _out;
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), $"bench_{Guid.NewGuid():N}");

    public Benchmarks(ITestOutputHelper output) => _out = output;

    public void Dispose()
    {
        try { if (Directory.Exists(_tmp)) Directory.Delete(_tmp, recursive: true); } catch { }
    }

    private void Report(string name, double value, string unit) =>
        _out.WriteLine($"BENCH {name} {value:F1} {unit}");

    /// <summary>
    /// Median of <paramref name="runs"/> timed executions after one unmeasured warmup — single-pass
    /// numbers measure JIT and OS cache priming, not steady state. Run Release for comparable
    /// numbers across machines (see METRICS.md).
    /// </summary>
    private double MeasureMs(int runs, Action timed)
    {
        timed(); // warmup — unmeasured
        var samples = new List<double>(runs);
        for (int i = 0; i < runs; i++)
        {
            var sw = Stopwatch.StartNew();
            timed();
            sw.Stop();
            samples.Add(sw.Elapsed.TotalMilliseconds);
        }
        samples.Sort();
        return samples[samples.Count / 2];
    }

    private string MakeFile(long bytes)
    {
        Directory.CreateDirectory(_tmp);
        string path = Path.Combine(_tmp, $"f{bytes}.bin");
        var rng = new Random(42);
        var buf = new byte[1024 * 1024];
        using var fs = new FileStream(path, FileMode.Create);
        for (long left = bytes; left > 0; left -= buf.Length)
        {
            rng.NextBytes(buf);
            fs.Write(buf, 0, (int)Math.Min(buf.Length, left));
        }
        return path;
    }

    [Theory]
    [InlineData(10L * 1024 * 1024)]   // 10 MB
    [InlineData(100L * 1024 * 1024)]  // 100 MB
    public void Sha256_Throughput(long bytes)
    {
        string path = MakeFile(bytes);
        double ms = MeasureMs(5, () => Assert.NotNull(FileHash.Sha256(path)));

        double mb = bytes / 1024.0 / 1024.0;
        Report($"sha256_{mb:F0}MB", ms, "ms");
        Report($"sha256_{mb:F0}MB_rate", mb / (ms / 1000.0), "MB/s");
    }

    [Fact]
    public void Dedupe_100_Concurrent_Enqueues()
    {
        var q = new DownloadQueue(new CacheService(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DownloadQueue>.Instance,
            new QueuePersistence(new AtomicFileWriter(), Path.Combine(_tmp, "q.json")));

        DownloadItem[] Enqueue100() => Enumerable.Range(0, 100).AsParallel().Select(_ =>
            q.Enqueue(new DownloadJob(DownloadKind.Tool, "same-key", 1, "t", "", null,
                (_, _, _) => Task.FromResult(new DownloadedFile("x", "x")),
                (_, _, _) => Task.FromResult(new JobResult(true, null))))).ToArray();

        var items = Enqueue100(); // first pass establishes the deduped item
        Assert.All(items.Skip(1), i => Assert.Same(items[0], i));

        double ms = MeasureMs(5, () => Assert.All(Enqueue100(), i => Assert.Same(items[0], i)));
        Report("dedupe_100_concurrent", ms, "ms");
    }

    [Fact]
    public void Deserialize_10k_History_Records()
    {
        var records = Enumerable.Range(0, 10_000).Select(i =>
            new DownloadHistoryRecord($"id{i}", "Tool", i, $"title-{i}", "sub", 1024,
                "Completed", null, 1700000000000 + i, null, "src", "sha")).ToList();
        string json = JsonSerializer.Serialize(records);

        double ms = MeasureMs(5, () =>
            Assert.Equal(10_000,
                JsonSerializer.Deserialize<List<DownloadHistoryRecord>>(json)!.Count));
        Report("history_10k_deserialize", ms, "ms");
    }

    [Fact]
    public void Vault_Groom_200_Variants()
    {
        string plugIn = Path.Combine(_tmp, "stplug-in");
        string vaultDir = Path.Combine(_tmp, "vault");
        var vault = new LuaVault(() => plugIn, vaultDir);
        Directory.CreateDirectory(plugIn);

        // 200 stored builds of ~50 KB each ≈ 10 MB of vault content.
        for (int i = 0; i < 200; i++)
        {
            string f = Path.Combine(_tmp, $"v{i}.lua");
            File.WriteAllText(f, $"-- variant {i} " + new string('x', 50_000));
            vault.Capture(42, f, LuaVariantKind.Build);
        }

        // CollectStats doesn't mutate — median applies. Groom does (deletes files), so it's a
        // labeled one-shot number, honest rather than a median over a repopulated vault.
        int files = 0;
        double statsMs = MeasureMs(3, () => files = vault.CollectStats().LuaFiles);

        var sw = Stopwatch.StartNew();
        var groom = vault.Groom(maxBytes: 5 * 1024 * 1024);
        sw.Stop();

        Assert.True(groom.BytesFreed > 0);
        Report($"vault_stats_{files}luas", statsMs, "ms");
        Report($"vault_groom_{files}luas_oneshot", sw.Elapsed.TotalMilliseconds, "ms");
    }
}
