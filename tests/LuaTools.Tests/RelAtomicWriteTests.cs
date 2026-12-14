using System.IO;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using Xunit;

namespace LuaTools.Tests;

/// <summary>REL-005: atomic replace semantics for files read by the DLL mid-write.</summary>
public class RelAtomicWriteTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), $"rel_{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { if (Directory.Exists(_tmp)) Directory.Delete(_tmp, recursive: true); } catch { }
    }

    [Fact]
    public void ReplaceAllText_Readers_Never_See_Partial_Content()
    {
        string path = Path.Combine(_tmp, "live.lua");
        AtomicFileWriter.ReplaceAllText(path, new string('a', 10_000));

        // 30 writer swaps while a reader keeps opening the file. Every read must be a complete
        // payload — either the old or the new, never a truncated mix.
        bool sawPartial = false;
        var stop = new ManualResetEventSlim();
        var reader = new Thread(() =>
        {
            while (!stop.IsSet)
            {
                string content;
                try
                {
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete);
                    using var sr = new StreamReader(fs);
                    content = sr.ReadToEnd();
                }
                catch (IOException) { continue; } // transient window in the atomic replace — retry (what the DLL does)
                catch (UnauthorizedAccessException) { continue; }
                if (content.Length != 10_000 || (content.Contains('a') && content.Contains('b')))
                    sawPartial = true;
            }
        });
        reader.IsBackground = true;
        reader.Start();
        try
        {
            for (int i = 0; i < 30; i++)
                AtomicFileWriter.ReplaceAllText(path, new string(i % 2 == 0 ? 'a' : 'b', 10_000));
        }
        finally
        {
            stop.Set();
        }

        Assert.True(reader.Join(5_000), "reader thread did not stop");
        Assert.False(sawPartial);
        Assert.Empty(Directory.GetFiles(_tmp, AtomicFileWriter.TempPrefix + "*"));
    }

    [Fact]
    public void ReplaceFile_Is_Atomic_Copy()
    {
        Directory.CreateDirectory(_tmp);
        string src = Path.Combine(_tmp, "src.lua");
        string dest = Path.Combine(_tmp, "dest.lua");
        File.WriteAllText(src, "new-content");
        File.WriteAllText(dest, "old-content");

        AtomicFileWriter.ReplaceFile(src, dest);

        Assert.Equal("new-content", File.ReadAllText(dest));
    }

    [Fact]
    public void VaultIndex_Revision_Increments_On_Every_Save()
    {
        Directory.CreateDirectory(_tmp);
        string plugIn = Path.Combine(_tmp, "stplug-in");
        string vaultDir = Path.Combine(_tmp, "luavault");
        var vault = new LuaVault(() => plugIn, vaultDir);
        Directory.CreateDirectory(plugIn);

        string live = Path.Combine(plugIn, "42.lua");
        Assert.NotNull(vault.SaveText(42, "-- first", "p1"));
        int rev1 = ReadRevision(vaultDir);
        Assert.NotNull(vault.SaveText(42, "-- second", "p2"));
        int rev2 = ReadRevision(vaultDir);
        Assert.True(vault.WriteLive(42, "-- live"));
        Assert.Equal("-- live", File.ReadAllText(live));

        Assert.True(rev2 > rev1, $"revision must be monotonic ({rev1}→{rev2})");
    }

    private static int ReadRevision(string vaultDir)
    {
        string json = File.ReadAllText(Path.Combine(vaultDir, "42", "index.json"));
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("Revision").GetInt32();
    }
}
