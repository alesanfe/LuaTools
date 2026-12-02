using System.IO;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// LT-ACF-002: the transactional appmanifest writer. These tests exercise every phase boundary —
/// lock, parse, dry-run, backup, the out-of-process (Steam) race guard, atomic swap, post-write
/// validation and rollback — including interruption at each of them.
/// </summary>
public class AppManifestStoreTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "acf-" + Guid.NewGuid().ToString("N"));
    private readonly ResourceLockService _locks = new();

    public AppManifestStoreTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    private AppManifestStore NewStore(IAtomicFileWriter? writer = null, IFileSystem? fs = null) =>
        new(writer ?? new AtomicFileWriter(), _locks, log: null, fs: fs);

    private string WriteAcf(string? dir = null)
    {
        string d = dir ?? _tmp;
        Directory.CreateDirectory(d);
        string p = Path.Combine(d, "appmanifest_620.acf");
        File.WriteAllText(p, SteamAppManifestTests.Fixture);
        return p;
    }

    [Fact]
    public async Task Update_Applies_Change_Writes_Backup_And_Validates()
    {
        string acf = WriteAcf();
        var store = NewStore();

        var result = await store.UpdateAsync(acf, 620,
            m => m.SetDepotManifest(621, 999888777, 8192));

        Assert.True(result.Applied);
        Assert.NotEmpty(result.Changes);
        Assert.NotEqual(result.HashBefore, result.HashAfter);
        Assert.NotNull(result.BackupPath);
        Assert.True(File.Exists(result.BackupPath));
        Assert.Equal(SteamAppManifestTests.Fixture, File.ReadAllText(result.BackupPath!));

        var onDisk = store.Load(acf);
        Assert.Equal(999888777, onDisk.ManifestIdForDepot(621));
        Assert.Equal("8192", onDisk.InstalledDepots!.GetTable("621")!.GetText("size"));
    }

    [Fact]
    public async Task DryRun_Reports_Changes_Without_Touching_Disk()
    {
        string acf = WriteAcf();
        long stamp = File.GetLastWriteTimeUtc(acf).Ticks;
        var store = NewStore();

        var result = await store.UpdateAsync(acf, 620,
            m => m.SetDepotManifest(621, 1),
            new AcfUpdateOptions(DryRun: true));

        Assert.False(result.Applied);
        Assert.NotEmpty(result.Changes);
        Assert.Null(result.BackupPath);
        Assert.Empty(Directory.GetFiles(_tmp, "*.bak"));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(acf).Ticks);
    }

    [Fact]
    public async Task NoOp_Mutation_Is_Idempotent_Nothing_Written()
    {
        string acf = WriteAcf();
        var store = NewStore();

        var result = await store.UpdateAsync(acf, 620, _ => { });

        Assert.False(result.Applied);
        Assert.Empty(result.Changes);
        Assert.Empty(Directory.GetFiles(_tmp, "*.bak"));
    }

    [Fact]
    public async Task Rejects_Malformed_File_Before_Any_Write()
    {
        string p = Path.Combine(_tmp, "appmanifest_999.acf");
        File.WriteAllText(p, "\"AppState\" { \"appid\" \"620\" \"installdir\""); // truncated mid-key
        await Assert.ThrowsAsync<AcfFormatException>(() => NewStore().UpdateAsync(
            p, 620, m => m.SetLong("LastUpdated", 1)));
    }

    [Fact]
    public async Task Throws_When_Another_Process_Rewrites_Mid_Update()
    {
        string acf = WriteAcf();
        int reads = 0;
        var hooked = new HookedFileSystem
        {
            OnReadAllTextAsync = async (path, inner) =>
            {
                // Second read is the TOCTOU check: simulate Steam rewriting the file under us.
                if (++reads == 2) await File.WriteAllTextAsync(path, "\"AppState\" { \"appid\" \"620\" }");
                return await inner(path);
            },
        };
        var store = NewStore(fs: hooked);

        await Assert.ThrowsAsync<AcfConcurrencyException>(() => store.UpdateAsync(
            acf, 620, m => m.SetDepotManifest(621, 1)));
        Assert.Empty(Directory.GetFiles(_tmp, "*.bak")); // never backed up: we never got that far
    }

    [Fact]
    public async Task Rolls_Back_When_Writer_Produces_Garbage()
    {
        string acf = WriteAcf();
        var store = NewStore(writer: new CorruptWriter());

        await Assert.ThrowsAsync<AcfFormatException>(() => store.UpdateAsync(
            acf, 620, m => m.SetDepotManifest(621, 1)));

        // The post-write check caught the corrupt bytes and put the backup back.
        var restored = SteamAppManifest.Parse(File.ReadAllText(acf));
        Assert.Equal(111222333444555, restored.ManifestIdForDepot(621));
        Assert.Single(Directory.GetFiles(_tmp, "*.bak"));
    }

    [Fact]
    public async Task Failed_Write_Leaves_Original_Untouched()
    {
        string acf = WriteAcf();
        var store = NewStore(writer: new ThrowingWriter());

        await Assert.ThrowsAsync<IOException>(() => store.UpdateAsync(
            acf, 620, m => m.SetDepotManifest(621, 1)));

        Assert.Equal(111222333444555,
            SteamAppManifest.Parse(File.ReadAllText(acf)).ManifestIdForDepot(621));
    }

    [Fact]
    public async Task Writes_In_Paths_With_Spaces_And_Unicode()
    {
        string acf = WriteAcf(Path.Combine(_tmp, "Librería Δelta dir ü"));
        var result = await NewStore().UpdateAsync(acf, 620, m => m.SetLong("LastUpdated", 1));

        Assert.True(result.Applied);
        Assert.Equal(1, SteamAppManifest.Parse(File.ReadAllText(acf)).LastUpdated);
    }

    [Fact]
    public async Task Backup_Pruning_Keeps_Newest_N()
    {
        string acf = WriteAcf();
        var store = NewStore();
        var options = new AcfUpdateOptions(KeepBackups: 2);

        for (long i = 1; i <= 4; i++)
        {
            await store.UpdateAsync(acf, 620, m => m.SetLong("LastUpdated", 1700000000 + i), options);
            await Task.Delay(15); // timestamps carry milliseconds — keep backup names distinct
        }

        Assert.Equal(2, Directory.GetFiles(_tmp, "*.bak").Length);
    }

    [Fact]
    public async Task RollbackAsync_Restores_A_Known_Good_Backup()
    {
        string acf = WriteAcf();
        var store = NewStore();
        var result = await store.UpdateAsync(acf, 620, m => m.SetDepotManifest(621, 42));
        Assert.Equal(42, store.Load(acf).ManifestIdForDepot(621));

        await store.RollbackAsync(acf, result.BackupPath!);
        Assert.Equal(111222333444555, store.Load(acf).ManifestIdForDepot(621));
    }

    [Fact]
    public async Task Concurrent_Updates_To_Same_File_Serialize()
    {
        string acf = WriteAcf();
        var store = NewStore();

        // Both updates must land — the exclusive lock makes the second re-read the first's output
        // rather than overwriting it from a stale snapshot.
        await Task.WhenAll(
            store.UpdateAsync(acf, 620, m => m.SetDepotManifest(700, 1)),
            store.UpdateAsync(acf, 620, m => m.SetDepotManifest(701, 2)));

        var final = store.Load(acf);
        Assert.Equal(1, final.ManifestIdForDepot(700));
        Assert.Equal(2, final.ManifestIdForDepot(701));
    }

    [Fact]
    public async Task Read_Only_Target_Fails_Without_Corrupting()
    {
        string acf = WriteAcf();
        File.SetAttributes(acf, FileAttributes.ReadOnly);
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => NewStore().UpdateAsync(
                acf, 620, m => m.SetDepotManifest(621, 1)));
            var m = SteamAppManifest.Parse(File.ReadAllText(acf));
            Assert.Equal(111222333444555, m.ManifestIdForDepot(621));
        }
        finally { File.SetAttributes(acf, FileAttributes.Normal); }
    }

    // ── Test doubles ─────────────────────────────────────────────────

    /// <summary>A writer that "succeeds" but leaves corrupt bytes — the post-write re-parse must
    /// catch it and restore the backup.</summary>
    private sealed class CorruptWriter : IAtomicFileWriter
    {
        public Task WriteAsync(string destination, Stream content, CancellationToken cancellationToken = default)
        {
            File.WriteAllText(destination, "corrupt-partial-bytes");
            return Task.CompletedTask;
        }

        public Task WriteTextAsync(string destination, string content, CancellationToken cancellationToken = default) =>
            WriteAsync(destination, Stream.Null, cancellationToken);

        public Task WriteBytesAsync(string destination, byte[] content, CancellationToken cancellationToken = default) =>
            WriteAsync(destination, Stream.Null, cancellationToken);
    }

    /// <summary>A writer that always fails mid-write (disk full, killed handle).</summary>
    private sealed class ThrowingWriter : IAtomicFileWriter
    {
        public Task WriteAsync(string destination, Stream content, CancellationToken cancellationToken = default) =>
            throw new IOException("simulated mid-write failure");

        public Task WriteTextAsync(string destination, string content, CancellationToken cancellationToken = default) =>
            WriteAsync(destination, Stream.Null, cancellationToken);

        public Task WriteBytesAsync(string destination, byte[] content, CancellationToken cancellationToken = default) =>
            WriteAsync(destination, Stream.Null, cancellationToken);
    }
}
