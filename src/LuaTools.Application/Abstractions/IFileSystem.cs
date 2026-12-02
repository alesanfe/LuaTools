using System.IO;

namespace LuaTools.Application.Abstractions;

/// <summary>
/// PORT-001: instance seam over the filesystem. Consumers that touch disk depend on this so
/// tests can substitute a double instead of real files. <see cref="PhysicalFileSystem"/> is the
/// production implementation; <c>Path.*</c> helpers stay outside (pure string functions, no IO).
/// </summary>
public interface IFileSystem
{
    bool FileExists(string path);
    bool DirectoryExists(string path);
    string ReadAllText(string path);
    void WriteAllText(string path, string contents);
    byte[] ReadAllBytes(string path);
    void WriteAllBytes(string path, byte[] bytes);
    string[] ReadAllLines(string path);
    void WriteAllLines(string path, IEnumerable<string> lines);
    Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default);
    Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken = default);
    void DeleteFile(string path);
    void MoveFile(string source, string destination, bool overwrite = false);
    void CopyFile(string source, string destination, bool overwrite = false);
    void CreateDirectory(string path);
    void DeleteDirectory(string path, bool recursive = false);
    void MoveDirectory(string source, string destination);
    IEnumerable<string> EnumerateFiles(string path, string searchPattern = "*", bool recursive = false);
    IEnumerable<string> EnumerateDirectories(string path, string searchPattern = "*");
    IEnumerable<string> EnumerateFileSystemEntries(string path);
    Stream OpenRead(string path);
    Stream CreateFile(string path);
    Stream OpenFile(string path, FileMode mode, FileAccess access, FileShare share);
    DateTime GetLastWriteTimeUtc(string path);
    void SetLastWriteTime(string path, DateTime value);
    void SetLastWriteTimeUtc(string path, DateTime value);
    void SetCreationTime(string path, DateTime value);
    FileAttributes GetAttributes(string path);
    long GetFileLength(string path);
}
