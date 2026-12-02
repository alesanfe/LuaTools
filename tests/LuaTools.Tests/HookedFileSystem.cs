using System.IO;

namespace LuaTools.Tests;

/// <summary>
/// Physical filesystem with interceptable calls — simulates a foreign process rewriting files,
/// or an IO failure at a chosen call count/path, without giving up real disk behaviour.
/// </summary>
internal sealed class HookedFileSystem : IFileSystem
{
    private static readonly PhysicalFileSystem Inner = PhysicalFileSystem.Instance;

    /// <summary>(path, inner-reader) → replacement read. The hook may mutate the file first.</summary>
    public Func<string, Func<string, Task<string>>, Task<string>>? OnReadAllTextAsync;

    public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default) =>
        OnReadAllTextAsync is { } hook
            ? hook(path, p => Inner.ReadAllTextAsync(p, cancellationToken))
            : Inner.ReadAllTextAsync(path, cancellationToken);

    public void CopyFile(string source, string destination, bool overwrite = false) =>
        Inner.CopyFile(source, destination, overwrite);

    public void DeleteFile(string path) => Inner.DeleteFile(path);
    public bool FileExists(string path) => Inner.FileExists(path);
    public bool DirectoryExists(string path) => Inner.DirectoryExists(path);
    public string ReadAllText(string path) => Inner.ReadAllText(path);
    public void WriteAllText(string path, string contents) => Inner.WriteAllText(path, contents);
    public byte[] ReadAllBytes(string path) => Inner.ReadAllBytes(path);
    public void WriteAllBytes(string path, byte[] bytes) => Inner.WriteAllBytes(path, bytes);
    public string[] ReadAllLines(string path) => Inner.ReadAllLines(path);
    public void WriteAllLines(string path, IEnumerable<string> lines) => Inner.WriteAllLines(path, lines);
    public Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken = default) =>
        Inner.WriteAllTextAsync(path, contents, cancellationToken);
    public void MoveFile(string source, string destination, bool overwrite = false) =>
        Inner.MoveFile(source, destination, overwrite);
    public void CreateDirectory(string path) => Inner.CreateDirectory(path);
    public void DeleteDirectory(string path, bool recursive = false) => Inner.DeleteDirectory(path, recursive);
    public void MoveDirectory(string source, string destination) => Inner.MoveDirectory(source, destination);
    public IEnumerable<string> EnumerateFiles(string path, string searchPattern = "*", bool recursive = false) =>
        Inner.EnumerateFiles(path, searchPattern, recursive);
    public IEnumerable<string> EnumerateDirectories(string path, string searchPattern = "*") =>
        Inner.EnumerateDirectories(path, searchPattern);
    public IEnumerable<string> EnumerateFileSystemEntries(string path) => Inner.EnumerateFileSystemEntries(path);
    public Stream OpenRead(string path) => Inner.OpenRead(path);
    public Stream CreateFile(string path) => Inner.CreateFile(path);
    public Stream OpenFile(string path, FileMode mode, FileAccess access, FileShare share) =>
        Inner.OpenFile(path, mode, access, share);
    public DateTime GetLastWriteTimeUtc(string path) => Inner.GetLastWriteTimeUtc(path);
    public void SetLastWriteTime(string path, DateTime value) => Inner.SetLastWriteTime(path, value);
    public void SetLastWriteTimeUtc(string path, DateTime value) => Inner.SetLastWriteTimeUtc(path, value);
    public void SetCreationTime(string path, DateTime value) => Inner.SetCreationTime(path, value);
    public FileAttributes GetAttributes(string path) => Inner.GetAttributes(path);
    public long GetFileLength(string path) => Inner.GetFileLength(path);
}
