using LuaTools.Domain;

namespace LuaTools.Infrastructure.FileSystem;

/// <summary>
/// Bounded entry→stream copying for consumers that install individual archive members
/// (lua files, manifests, tool payloads) rather than extracting whole trees.
/// Enforces the same declared-vs-actual honesty as <see cref="SafeExtractor"/>: a stream
/// yielding more than declared, or more than the cap, fails loudly.
/// </summary>
public static class ArchiveEntryIO
{
    /// <summary>Generous per-file cap for install payloads (lua/manifests/tools are far
    /// smaller; this only stops a bomb, not legitimate content).</summary>
    public const long DefaultMaxEntryBytes = 512L * 1024 * 1024; // 512 MB

    /// <summary>
    /// Copy <paramref name="entry"/>'s content into <paramref name="dst"/>, counting actual
    /// bytes against <paramref name="maxBytes"/> and the declared size. The caller owns both
    /// streams (dispose them); on failure the partial destination is the caller's problem —
    /// use <see cref="CopyToFile"/> when you want automatic partial-file cleanup.
    /// </summary>
    /// <returns>Bytes actually copied.</returns>
    public static long CopyBounded(
        ArchiveEntryDescriptor entry, Stream dst, long maxBytes = DefaultMaxEntryBytes,
        CancellationToken ct = default)
    {
        if (entry.DeclaredUncompressedSize is { } ds && ds > maxBytes)
            throw ExtractionException.Fail("extract.entry-too-large",
                $"'{entry.Path}' declares {ds} bytes > cap {maxBytes}");

        long written = 0;
        using var src = entry.OpenStream();
        var buffer = new byte[81920];
        int n;
        while ((n = src.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            written += n;
            if (written > maxBytes)
                throw ExtractionException.Fail("extract.entry-too-large",
                    $"'{entry.Path}' exceeded the {maxBytes}-byte cap while streaming");
            if (entry.DeclaredUncompressedSize is { } declared && written > declared)
                throw ExtractionException.Fail("extract.size-mismatch",
                    $"'{entry.Path}' produced more bytes than its declared {declared}");
            dst.Write(buffer, 0, n);
        }

        if (entry.DeclaredUncompressedSize is { } expected && written != expected)
            throw ExtractionException.Fail("extract.size-mismatch",
                $"'{entry.Path}' produced {written} bytes but declared {expected}");
        return written;
    }

    /// <summary>
    /// Copy <paramref name="entry"/> to <paramref name="destPath"/> (create/truncate),
    /// deleting the partial file on any failure. For callers without an
    /// <see cref="LuaTools.Application.Abstractions.IFileSystem"/> seam; fs-aware callers
    /// should use <see cref="CopyBounded"/> with their own destination stream.
    /// </summary>
    public static long CopyToFile(
        ArchiveEntryDescriptor entry, string destPath,
        long maxBytes = DefaultMaxEntryBytes, CancellationToken ct = default)
    {
        try
        {
            using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
            return CopyBounded(entry, dst, maxBytes, ct);
        }
        catch
        {
            try { if (File.Exists(destPath)) File.Delete(destPath); } catch { /* best effort */ }
            throw;
        }
    }
}
