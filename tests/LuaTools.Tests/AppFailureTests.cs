using System.IO;
using System.Net;
using System.Net.Http;
using LuaTools.Domain;
using LuaTools.Infrastructure.Diagnostics;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Downloads;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// LT-DIAG-001: typed failure codes — exceptions classify into stable <see cref="AppFailure.Code"/>s
/// with honest transiency (matching the queue retry policy), and a real queue failure lands the code
/// on the history row.
/// </summary>
public sealed class AppFailureTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "lt-af-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    [Fact]
    public void Http_Statuses_Map_With_Honest_Transiency()
    {
        Assert.False(FailureClassifier.FromException(new ApiException("denied", HttpStatusCode.Forbidden), "x").IsTransient);
        Assert.Equal("http.403", FailureClassifier.FromException(new ApiException("d", HttpStatusCode.Forbidden), "x").Code);
        Assert.Equal(FailureCategory.Authentication,
            FailureClassifier.FromException(new ApiException("u", HttpStatusCode.Unauthorized), "x").Category);

        var rate = FailureClassifier.FromException(new ApiException("slow", (HttpStatusCode)429), "x");
        Assert.Equal("http.429", rate.Code);
        Assert.True(rate.IsTransient);
    }

    [Fact]
    public void Network_Disk_And_Abort_Classify_Separately()
    {
        Assert.Equal("net.request",
            FailureClassifier.FromException(new HttpRequestException("conn reset"), "x").Code);
        Assert.True(FailureClassifier.FromException(new HttpRequestException("x"), "x").IsTransient);

        var denied = FailureClassifier.FromException(new UnauthorizedAccessException("acl"), "x");
        Assert.Equal("io.denied", denied.Code);
        Assert.False(denied.IsTransient);

        Assert.True(FailureClassifier.FromException(new IOException("locked"), "x").IsTransient);
        Assert.Equal("job.aborted",
            FailureClassifier.FromException(new DownloadAbortedException("declined"), "x").Code);
        Assert.Equal("error.unexpected",
            FailureClassifier.FromException(new InvalidOperationException("???"), "x").Code);
    }

    [Fact]
    public async Task A_Failed_Job_Lands_Its_Code_On_The_History_Row()
    {
        var dir = Path.Combine(_tmp, "q");
        Directory.CreateDirectory(dir);
        var job = new DownloadJob(
            Kind: DownloadKind.Manifest,
            DedupeKey: "m:1",
            AppId: 1,
            Title: "t",
            SubTitle: "",
            CoverPath: null,
            // A non-retryable exception: one shot → terminal Failed, no backoff wait.
            DownloadAsync: (_, _, _) => throw new InvalidOperationException("boom"),
            InstallAsync: (_, _, _) => Task.FromResult(new JobResult(true, null)));

        var q = new DownloadQueue(new CacheService(),
            NullLogger<DownloadQueue>.Instance,
            new QueuePersistence(new AtomicFileWriter(), Path.Combine(dir, "queue.json")),
            policySource: () => QueueConcurrencyPolicy.Unlimited);

        await q.StartAsync(default);
        try
        {
            var item = q.Enqueue(job);
            for (int i = 0; i < 400 && item.IsActive; i++) await Task.Delay(15);
            Assert.Equal(DownloadStatus.Failed, item.Status);

            // In production every state write lands on the WPF dispatcher; in tests there is none,
            // so the pump's history insert races this enumeration — poll until it lands instead of
            // assuming synchronous settlement (flaky: Collection-modified mid-Single()).
            DownloadHistoryEntry? entry = null;
            for (int i = 0; i < 200 && entry is null; i++)
            {
                entry = q.History.ToList().FirstOrDefault(h => h.Id == item.Id);
                if (entry is null) await Task.Delay(15);
            }
            Assert.NotNull(entry);
            Assert.Equal("error.unexpected", entry.Record.FailureCode);
            Assert.NotNull(item.Failure); // the typed failure stays attached to the row
        }
        finally { await q.StopAsync(default); }
    }
}
