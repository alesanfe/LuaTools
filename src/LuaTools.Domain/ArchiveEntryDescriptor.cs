namespace LuaTools.Domain;

/// <summary>
/// Format-agnostic view of one archive member. Produced by the archive reader; consumed by
/// extraction, install and inspection code — no consumer ever sees ZipArchiveEntry or
/// SharpCompress types.
/// </summary>
/// <param name="Path">Archive-internal path with '/' separators, exactly as stored.</param>
/// <param name="LeafName">Final path segment (file name only).</param>
/// <param name="IsDirectory">True for explicit directory entries.</param>
/// <param name="DeclaredUncompressedSize">Size the archive claims the entry decompresses to.
/// Null when the format does not report it — distinct from a real zero.</param>
/// <param name="DeclaredCompressedSize">Size the archive claims the entry occupies.
/// Null when unknown; .7z reports 0 per entry (sizes live at pack level) so it maps to null.</param>
/// <param name="IsEncrypted">Entry-level encryption flag.</param>
/// <param name="LinkTarget">Symlink/hardlink target when the entry is a link; null otherwise.</param>
/// <param name="Format">Container format this entry came from.</param>
/// <param name="OpenStream">Opens the entry's content stream. Single-use: the second call throws
/// <see cref="InvalidOperationException"/>. The caller owns and must dispose the returned stream;
/// it stays valid until the owning reader is disposed.</param>
public sealed record ArchiveEntryDescriptor(
    string Path,
    string LeafName,
    bool IsDirectory,
    long? DeclaredUncompressedSize,
    long? DeclaredCompressedSize,
    bool IsEncrypted,
    string? LinkTarget,
    ArchiveFormat Format,
    Func<Stream> OpenStream);
