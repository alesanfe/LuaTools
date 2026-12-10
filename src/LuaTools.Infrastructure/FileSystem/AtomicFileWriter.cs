using System.IO;

namespace LuaTools.Infrastructure.FileSystem;

/// <summary>
/// Atomic file replacement: write to a temp file in the same directory, flush, then swap in place.
/// </summary>
/// <remarks>
/// The temp file MUST live on the same volume as the destination — a cross-volume MoveFileEx is a
/// copy+delete, which is not atomic. Placing the temp next to the destination guarantees it.
/// Crash-safety properties: either the old content or the new content exists at the destination path,
/// never a truncated mix. Orphaned <c>.atw-*</c> temps from a killed process are swept by
/// <see cref="SweepTemps"/> at startup.
/// </remarks>
public sealed class AtomicFileWriter : IAtomicFileWriter
{
    /// <summary>Temp filename prefix; <see cref="SweepTemps"/> looks for it.</summary>
    public const string TempPrefix = ".atw-";

    /// <summary>Swap attempts before a failure is treated as real rather than AV/indexer transience.</summary>
    private const int MaxSwapAttempts = 5;

    public async Task WriteAsync(string destination, Stream content, CancellationToken cancellationToken = default)
    {
        string dir = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException("Destination has no directory", nameof(destination));
        Directory.CreateDirectory(dir);
        string temp = Path.Combine(dir, TempPrefix + Guid.NewGuid().ToString("N") + ".tmp");

        try
        {
            using (var fs = new FileStream(
                temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.WriteThrough | FileOptions.Asynchronous))
            {
                await content.CopyToAsync(fs, cancellationToken).ConfigureAwait(false);
                await fs.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            // File.Replace keeps a backup implicitly on Windows (MoveFileEx REPLACE_EXISTING under the
            // hood). When no prior file exists it's a plain move.
            for (int attempt = 1; attempt <= MaxSwapAttempts; attempt++)
            {
                try
                {
                    if (File.Exists(destination))
                        File.Replace(temp, destination, null);
                    else
                        File.Move(temp, destination);
                    break;
                }
                // AV/indexer re-open the just-written temp or the destination right at the swap,
                // failing Replace/Move spuriously even though every handle we own is closed (same
                // NTFS transience as SafeExtractor.TryDeleteTree). The temp survives a failed swap,
                // so retrying is safe; a genuinely permanent failure exhausts the retries and
                // throws as before, landing in the outer cleanup catch.
                catch (IOException) when (attempt < MaxSwapAttempts)
                {
                    await Task.Delay(25 * attempt, cancellationToken).ConfigureAwait(false);
                }
                catch (UnauthorizedAccessException) when (attempt < MaxSwapAttempts)
                {
                    await Task.Delay(25 * attempt, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* best effort */ }
            throw;
        }
    }

    public Task WriteTextAsync(string destination, string content, CancellationToken cancellationToken = default) =>
        WriteBytesAsync(destination, System.Text.Encoding.UTF8.GetBytes(content), cancellationToken);

    /// <summary>
    /// REL-005: synchronous atomic replace for files another process may be reading mid-write
    /// (e.g. the BetterSteamTools DLL polling stplug-in lua files while the game runs). Writes the
    /// full content to a sibling temp file, then a same-volume move replaces the target in one
    /// operation — a reader can only ever see the complete old or complete new bytes.
    /// </summary>
    public static void ReplaceAllText(string destination, string content)
    {
        string? dir = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException("Destination has no directory", nameof(destination));
        Directory.CreateDirectory(dir);
        string tmp = Path.Combine(dir, TempPrefix + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
#pragma warning disable SCS0018 // path-agnostic primitive: tmp/destination come from validated callers
            File.WriteAllText(tmp, content);
#pragma warning restore SCS0018
            MoveWithRetry(tmp, destination);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* best effort */ }
            throw;
        }
    }

    /// <summary>Atomic version of <c>File.Copy(source, destination, overwrite: true)</c> — same
    /// temp-then-move pattern as <see cref="ReplaceAllText"/>.</summary>
    public static void ReplaceFile(string source, string destination)
    {
        string? dir = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException("Destination has no directory", nameof(destination));
        Directory.CreateDirectory(dir);
        string tmp = Path.Combine(dir, TempPrefix + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
#pragma warning disable SCS0018 // path-agnostic primitive: source/tmp are validated upstream
            File.Copy(source, tmp, overwrite: true);
#pragma warning restore SCS0018
            MoveWithRetry(tmp, destination);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* best effort */ }
            throw;
        }
    }

    /// <summary>Windows refuses an atomic replace while a reader has the file open without
    /// delete-share. Readers (the DLL) open+briefly read, so a short bounded retry bridges the
    /// window instead of failing the user's install.</summary>
    private static void MoveWithRetry(string tmp, string destination)
    {
        const int attempts = 20; // ~500 ms total
        for (int i = 0; i < attempts; i++)
        {
#pragma warning disable SCS0018 // atomic-rename primitive: paths are validated by callers
            try { File.Move(tmp, destination, overwrite: true); return; }
#pragma warning restore SCS0018
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (i >= attempts - 1) throw;
                Thread.Sleep(25);
            }
        }
    }

    public async Task WriteBytesAsync(string destination, byte[] content, CancellationToken cancellationToken = default)
    {
        using var ms = new MemoryStream(content, writable: false);
        await WriteAsync(destination, ms, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Best-effort delete of <c>.atw-*</c> temps older than a day inside <paramref name="directory"/>.
    /// Called once at startup; a crashed write leaves its temp behind and it is never valid to keep.
    /// </summary>
    public static void SweepTemps(string directory, DateTimeOffset? now = null)
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            var cutoff = (now ?? SystemClock.Instance.UtcNow).UtcDateTime.AddDays(-1);
            foreach (string path in Directory.EnumerateFiles(directory, TempPrefix + "*.tmp"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(path) < cutoff) File.Delete(path);
                }
                catch { /* in use or gone */ }
            }
        }
        catch { /* best effort */ }
    }
}
