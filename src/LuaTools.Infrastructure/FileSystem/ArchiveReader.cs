using System.Globalization;
using LuaTools.Domain;
using SharpCompress.Archives;

namespace LuaTools.Infrastructure.FileSystem;

/// <summary>
/// The ONLY component allowed to interpret archive containers. Opens .zip and .7z through
/// SharpCompress behind a format-agnostic <see cref="ArchiveEntryDescriptor"/> list, so no
/// consumer ever touches ZipArchive/SharpCompress types.
/// </summary>
/// <remarks>
/// Format is detected by magic bytes, not extension: a ".zip" containing 7z data (or vice
/// versa) is rejected as <c>extract.format-mismatch</c>. The file extension must still be a
/// supported archive extension — content alone does not make a ".txt" an archive we trust.
/// </remarks>
public sealed class ArchiveReader : IDisposable
{
    // ZIP local-file-header / empty-archive EOCD / spanned marker; 7z signature.
    private static readonly byte[] ZipSig1 = [0x50, 0x4B, 0x03, 0x04];
    private static readonly byte[] ZipSig2 = [0x50, 0x4B, 0x05, 0x06];
    private static readonly byte[] ZipSig3 = [0x50, 0x4B, 0x07, 0x08];
    private static readonly byte[] SevenZipSig = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];

    private readonly IArchive _archive;
    private int _disposed;

    private ArchiveReader(IArchive archive, ArchiveFormat format, long archiveBytes,
        IReadOnlyList<ArchiveEntryDescriptor> entries)
    {
        _archive = archive;
        Format = format;
        ArchiveBytes = archiveBytes;
        Entries = entries;
        IsEncrypted = archive.IsEncrypted;
        TotalDeclaredUncompressed = archive.TotalUncompressedSize > 0
            ? archive.TotalUncompressedSize
            : null;
    }

    public ArchiveFormat Format { get; }
    public long ArchiveBytes { get; }
    public bool IsEncrypted { get; }

    /// <summary>Sum of declared uncompressed sizes when the format reports a total; null when
    /// unknown — callers must not treat null as zero.</summary>
    public long? TotalDeclaredUncompressed { get; }

    public IReadOnlyList<ArchiveEntryDescriptor> Entries { get; }

    /// <summary>
    /// Open <paramref name="archivePath"/> and index its entries. Throws
    /// <see cref="ExtractionException"/> for unsupported/mismatched/corrupt archives.
    /// </summary>
    public static ArchiveReader Open(string archivePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        if (!File.Exists(archivePath))
            throw ExtractionException.Fail("extract.io-failure", $"Archive not found: {archivePath}");

        var format = DetectFormat(archivePath);
        IArchive archive;
        try
        {
            archive = ArchiveFactory.OpenArchive(archivePath);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw ExtractionException.Fail("extract.corrupt",
                $"'{Path.GetFileName(archivePath)}' is not a readable {FormatName(format)} archive: {ex.Message}", ex);
        }

        try
        {
            var entries = MaterializeEntries(archive, format);
            return new ArchiveReader(archive, format, new FileInfo(archivePath).Length, entries);
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Open an archive from an in-memory stream (manifest blobs, tests). Format is detected
    /// from content only — there is no filename to cross-check.
    /// </summary>
    public static ArchiveReader Open(Stream content, ArchiveFormat? expected = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!content.CanSeek) throw new ArgumentException("Stream must be seekable", nameof(content));

        var detected = DetectFormat(content);
        if (expected is { } exp && detected != exp)
            throw ExtractionException.Fail("extract.format-mismatch",
                $"Stream content is {FormatName(detected)} but {FormatName(exp)} was expected");

        IArchive archive;
        try
        {
            content.Position = 0;
            archive = ArchiveFactory.OpenArchive(content);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw ExtractionException.Fail("extract.corrupt", $"Stream is not a readable archive: {ex.Message}", ex);
        }

        try
        {
            var entries = MaterializeEntries(archive, detected);
            long bytes;
            try { bytes = content.Length; } catch { bytes = 0; }
            return new ArchiveReader(archive, detected, bytes, entries);
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Detect the container format by magic bytes and cross-check the file extension.
    /// Extension must be .zip or .7z AND match the detected content.
    /// </summary>
    private static ArchiveFormat DetectFormat(string path)
    {
        string ext = Path.GetExtension(path);
        ArchiveFormat? extFormat = ext.ToLowerInvariant() switch
        {
            ".zip" => ArchiveFormat.Zip,
            ".7z" => ArchiveFormat.SevenZip,
            _ => null,
        };
        if (extFormat is null)
            throw ExtractionException.Fail("extract.unsupported-format",
                $"'{Path.GetFileName(path)}' is not a supported archive (.zip/.7z)");

        ArchiveFormat detected;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            detected = DetectFormat(fs);
        }
        catch (ExtractionException) { throw; }
        catch (Exception ex)
        {
            throw ExtractionException.Fail("extract.io-failure", $"Cannot read archive: {ex.Message}", ex);
        }

        if (detected != extFormat.Value)
            throw ExtractionException.Fail("extract.format-mismatch",
                $"'{Path.GetFileName(path)}' has a .{extFormat.Value.ToString().ToLowerInvariant()} " +
                $"extension but contains {FormatName(detected)} data");
        return detected;
    }

    private static ArchiveFormat DetectFormat(Stream s)
    {
        Span<byte> head = stackalloc byte[8];
        int read = 0;
        while (read < head.Length)
        {
            int n = s.Read(head[read..]);
            if (n <= 0) break;
            read += n;
        }
        var h = head[..read];

        if (h.StartsWith(ZipSig1) || h.StartsWith(ZipSig2) || h.StartsWith(ZipSig3))
            return ArchiveFormat.Zip;
        if (h.StartsWith(SevenZipSig))
            return ArchiveFormat.SevenZip;

        throw ExtractionException.Fail("extract.corrupt",
            "File does not start with a .zip or .7z signature (empty or corrupt archive)");
    }

    private static IReadOnlyList<ArchiveEntryDescriptor> MaterializeEntries(IArchive archive, ArchiveFormat format)
    {
        var list = new List<ArchiveEntryDescriptor>();
        foreach (var entry in archive.Entries)
            list.Add(ToDescriptor(entry, format));
        return list;
    }

    private static ArchiveEntryDescriptor ToDescriptor(IArchiveEntry entry, ArchiveFormat format)
    {
        string key = (entry.Key ?? string.Empty).Replace('\\', '/');
        string leaf = key;
        int slash = key.LastIndexOf('/');
        if (slash >= 0) leaf = key[(slash + 1)..];

        // 7z reports CompressedSize=0 per entry (sizes live at pack level) — treat 0 as
        // "unknown" rather than a real zero so per-entry ratio checks skip it. Zip reports
        // real values; an empty stored file legitimately reports a small nonzero size, and
        // genuinely-zero compressed on zip is so unusual we accept the tiny false-negative.
        long? compressed = entry.CompressedSize > 0 ? entry.CompressedSize : null;
        long? uncompressed = entry.IsDirectory ? null : entry.Size;

        var native = entry;
        var opened = 0;
        Func<Stream> open = () =>
        {
            if (Interlocked.Exchange(ref opened, 1) != 0)
                throw new InvalidOperationException($"Archive entry '{key}' stream already opened");
            return native.OpenEntryStream();
        };

        return new ArchiveEntryDescriptor(
            Path: key,
            LeafName: leaf,
            IsDirectory: entry.IsDirectory,
            DeclaredUncompressedSize: uncompressed,
            DeclaredCompressedSize: compressed,
            IsEncrypted: entry.IsEncrypted,
            LinkTarget: string.IsNullOrEmpty(entry.LinkTarget) ? null : entry.LinkTarget,
            Format: format,
            OpenStream: open);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            _archive.Dispose();
    }

    internal static string FormatName(ArchiveFormat f) => f switch
    {
        ArchiveFormat.Zip => "zip",
        ArchiveFormat.SevenZip => "7z",
        _ => f.ToString().ToLowerInvariant(),
    };
}
