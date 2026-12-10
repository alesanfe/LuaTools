namespace LuaTools.Infrastructure.FileSystem;

using LuaTools.Application.Abstractions;

/// <summary>The real filesystem. Singleton — it holds no state.</summary>
public sealed class PhysicalFileSystem : IFileSystem
{
    public static readonly PhysicalFileSystem Instance = new();

    public bool FileExists(string path) => File.Exists(path);
    public bool DirectoryExists(string path) => Directory.Exists(path);
    public string ReadAllText(string path) => File.ReadAllText(path);
    public void WriteAllText(string path, string contents) => File.WriteAllText(path, contents);
    public byte[] ReadAllBytes(string path) => File.ReadAllBytes(path);
    public void WriteAllBytes(string path, byte[] bytes) => File.WriteAllBytes(path, bytes);
    public string[] ReadAllLines(string path) => File.ReadAllLines(path);
    public void WriteAllLines(string path, IEnumerable<string> lines) => File.WriteAllLines(path, lines);
    public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default) =>
        File.ReadAllTextAsync(path, cancellationToken);
    public Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken = default) =>
        File.WriteAllTextAsync(path, contents, cancellationToken);
    public void DeleteFile(string path) => File.Delete(path);
    public void MoveFile(string source, string destination, bool overwrite = false) =>
        WithTransientRetry(() => File.Move(source, destination, overwrite));

    public void CopyFile(string source, string destination, bool overwrite = false) =>
        WithTransientRetry(() => File.Copy(source, destination, overwrite));

    /// <summary>
    /// AV/indexer re-open just-written files for a few milliseconds after close, so a move/copy issued
    /// right after a write can fail spuriously even though every handle we own is closed — the same
    /// NTFS transience <see cref="AtomicFileWriter"/> retries around. Bounded backoff absorbs the
    /// window; a genuinely permanent failure exhausts the retries and throws exactly as before.
    /// </summary>
    private static void WithTransientRetry(Action op)
    {
        for (int attempt = 1; attempt <= 5; attempt++)
        {
            try { op(); return; }
            catch (IOException) when (attempt < 5) { Thread.Sleep(25 * attempt); }
            catch (UnauthorizedAccessException) when (attempt < 5) { Thread.Sleep(25 * attempt); }
        }
    }
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);
    public void DeleteDirectory(string path, bool recursive = false) => Directory.Delete(path, recursive);
    public void MoveDirectory(string source, string destination) => Directory.Move(source, destination);
    public IEnumerable<string> EnumerateFiles(string path, string searchPattern = "*", bool recursive = false) =>
        Directory.EnumerateFiles(path, searchPattern,
            recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);
    public IEnumerable<string> EnumerateDirectories(string path, string searchPattern = "*") =>
        Directory.EnumerateDirectories(path, searchPattern);
    public IEnumerable<string> EnumerateFileSystemEntries(string path) =>
        Directory.EnumerateFileSystemEntries(path);
    public Stream OpenRead(string path) => File.OpenRead(path);
    public Stream CreateFile(string path) => File.Create(path);
    public Stream OpenFile(string path, FileMode mode, FileAccess access, FileShare share) =>
        File.Open(path, mode, access, share);
    public DateTime GetLastWriteTimeUtc(string path) => File.GetLastWriteTimeUtc(path);
    public void SetLastWriteTime(string path, DateTime value) => File.SetLastWriteTime(path, value);
    public void SetLastWriteTimeUtc(string path, DateTime value) => File.SetLastWriteTimeUtc(path, value);
    public void SetCreationTime(string path, DateTime value) => File.SetCreationTime(path, value);
    public FileAttributes GetAttributes(string path) => File.GetAttributes(path);
    public long GetFileLength(string path) => new FileInfo(path).Length;
}
