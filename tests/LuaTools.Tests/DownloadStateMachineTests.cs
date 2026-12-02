using System.IO;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Domain.Downloads;
using Xunit;

namespace LuaTools.Tests;

/// <summary>REL-001: legal/illegal transitions.</summary>
public class DownloadStateMachineTests
{
    private static DownloadItem Item(DownloadStatus start)
    {
        var job = new DownloadJob(DownloadKind.Manifest, "k:1", 1, "t", "s", null,
            (_, _, _) => Task.FromResult(new DownloadedFile("f", "f")),
            (_, _, _) => Task.FromResult(new JobResult(true, null)));
        var item = new DownloadItem(job);
        // Walk the legal path to reach the wanted starting state.
        foreach (var step in PathTo(start)) item.TransitionTo(step, "test");
        return item;
    }

    private static IEnumerable<DownloadStatus> PathTo(DownloadStatus s) => s switch
    {
        DownloadStatus.Downloading => [DownloadStatus.Downloading],
        DownloadStatus.AwaitingConfirmation => [DownloadStatus.Downloading, DownloadStatus.AwaitingConfirmation],
        DownloadStatus.Installing => [DownloadStatus.Downloading, DownloadStatus.Installing],
        DownloadStatus.Paused => [DownloadStatus.Downloading, DownloadStatus.Paused],
        DownloadStatus.Verifying => [DownloadStatus.Downloading, DownloadStatus.Verifying],
        DownloadStatus.Completed => [DownloadStatus.Downloading, DownloadStatus.Installing, DownloadStatus.Completed],
        DownloadStatus.Failed => [DownloadStatus.Downloading, DownloadStatus.Failed],
        DownloadStatus.Cancelled => [DownloadStatus.Cancelled],
        _ => [],
    };

    [Theory]
    [InlineData(DownloadStatus.Queued, DownloadStatus.Downloading)]
    [InlineData(DownloadStatus.Downloading, DownloadStatus.AwaitingConfirmation)]
    [InlineData(DownloadStatus.Downloading, DownloadStatus.Installing)]
    [InlineData(DownloadStatus.Downloading, DownloadStatus.Paused)]
    [InlineData(DownloadStatus.Downloading, DownloadStatus.Verifying)]
    [InlineData(DownloadStatus.AwaitingConfirmation, DownloadStatus.Installing)]
    [InlineData(DownloadStatus.Verifying, DownloadStatus.Downloading)]
    [InlineData(DownloadStatus.Paused, DownloadStatus.Queued)]
    [InlineData(DownloadStatus.Installing, DownloadStatus.Completed)]
    [InlineData(DownloadStatus.Installing, DownloadStatus.Failed)]
    public void Legal_Transitions_Move_Status(DownloadStatus from, DownloadStatus to)
    {
        var item = Item(from);
        Assert.True(item.TransitionTo(to, "unit"));
        Assert.Equal(to, item.Status);
        Assert.Equal("unit", item.LastTransitionReason);
        Assert.Null(item.LastInvalidTransition);
    }

    [Theory]
    [InlineData(DownloadStatus.Queued, DownloadStatus.Installing)]     // can't skip download
    [InlineData(DownloadStatus.Queued, DownloadStatus.Completed)]
    [InlineData(DownloadStatus.Paused, DownloadStatus.Installing)]
    [InlineData(DownloadStatus.AwaitingConfirmation, DownloadStatus.Downloading)]
    [InlineData(DownloadStatus.Completed, DownloadStatus.Downloading)] // terminal is terminal
    [InlineData(DownloadStatus.Failed, DownloadStatus.Queued)]
    [InlineData(DownloadStatus.Cancelled, DownloadStatus.Downloading)]
    public void Illegal_Transitions_Are_Refused_And_Detectable(DownloadStatus from, DownloadStatus to)
    {
        var item = Item(from);
        Assert.False(item.TransitionTo(to, "bad"));
        Assert.Equal(from, item.Status);                    // status untouched
        Assert.NotNull(item.LastInvalidTransition);         // the detectable trace
        Assert.Contains(to.ToString(), item.LastInvalidTransition);
    }

    [Fact]
    public void Finished_Item_Cannot_Return_To_Downloading()
    {
        var item = Item(DownloadStatus.Completed);
        Assert.False(item.TransitionTo(DownloadStatus.Downloading, "resurrect"));
        Assert.Equal(DownloadStatus.Completed, item.Status);
    }
}

/// <summary>REL-002: queue snapshot persistence.</summary>
public class QueuePersistenceTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), $"qp_{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { if (Directory.Exists(_tmp)) Directory.Delete(_tmp, recursive: true); } catch { }
    }

    private QueuePersistence Persistence() =>
        new(new AtomicFileWriter(), Path.Combine(_tmp, "queue.json"));

    private static DownloadItem Item(DownloadStatus start, string key = "k:1")
    {
        var job = new DownloadJob(DownloadKind.Manifest, key, 730, "Game", "manifest", null,
            (_, _, _) => Task.FromResult(new DownloadedFile("f", "f")),
            (_, _, _) => Task.FromResult(new JobResult(true, null)));
        var item = new DownloadItem(job);
        if (start == DownloadStatus.Downloading) item.TransitionTo(DownloadStatus.Downloading, "t");
        return item;
    }

    [Fact]
    public async Task Save_Then_Load_Returns_Active_Items()
    {
        var p = Persistence();
        p.Save([Item(DownloadStatus.Downloading, "manifest:730")]);
        // Save is fire-and-forget — await the write tail instead of polling for the file.
        await p.PendingWrites;

        var interrupted = p.LoadInterrupted();
        Assert.Single(interrupted);
        Assert.Equal("manifest:730", interrupted[0].DedupeKey);
        Assert.Equal(730, interrupted[0].AppId);
    }

    [Fact]
    public void Missing_File_Yields_Empty_Not_Crash()
    {
        Assert.Empty(Persistence().LoadInterrupted());
    }

    [Fact]
    public void Corrupt_File_Yields_Empty_Not_Crash()
    {
        Directory.CreateDirectory(_tmp);
        File.WriteAllText(Path.Combine(_tmp, "queue.json"), "{ not json !!!");
        Assert.Empty(Persistence().LoadInterrupted());
    }

    [Fact]
    public void Wrong_Schema_Version_Yields_Empty()
    {
        Directory.CreateDirectory(_tmp);
        File.WriteAllText(Path.Combine(_tmp, "queue.json"), """{"version":99,"items":[]}""");
        Assert.Empty(Persistence().LoadInterrupted());
    }
}
