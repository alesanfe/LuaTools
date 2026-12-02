namespace LuaTools.Domain;


/// <summary>What a successful extraction produced.</summary>
/// <param name="Directory">Destination directory the files were written under.</param>
/// <param name="FileCount">Files actually written (directories are not counted).</param>
/// <param name="TotalBytes">Bytes actually written to disk — counted during streaming, not
/// trusted from archive metadata.</param>
/// <param name="RelativePaths">Written files as '/'-separated paths relative to
/// <paramref name="Directory"/>.</param>
/// <param name="Format">Detected container format.</param>
/// <param name="EntryCount">Total archive members seen (files + directories).</param>
/// <param name="DeclaredTotalBytes">Sum of declared uncompressed sizes when the format reports
/// them; may differ from <paramref name="TotalBytes"/> — a mismatch means the archive lied.</param>
/// <param name="ArchiveBytes">Compressed size of the archive file on disk.</param>
/// <param name="Duration">Wall-clock time of the whole operation.</param>
public sealed record ExtractionResult(
    string Directory,
    int FileCount,
    long TotalBytes,
    IReadOnlyList<string> RelativePaths,
    ArchiveFormat? Format = null,
    int EntryCount = 0,
    long DeclaredTotalBytes = 0,
    long ArchiveBytes = 0,
    TimeSpan? Duration = null);
