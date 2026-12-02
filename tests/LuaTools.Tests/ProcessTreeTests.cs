using System.Diagnostics;
using System.IO;
using LuaTools.Infrastructure.Processes;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// LT-SEC-003: process-tree kill — killing the spawned parent must also kill its children.
/// The depot downloader and steamcmd both spawn helpers; a dead parent must never orphan them.
/// The grandchild is a renamed copy of timeout.exe so its process name is unique per run
/// (no other "timeout" process can make the assertions ambiguous).
/// </summary>
[Trait("Category", "WindowsOnly")]
public sealed class ProcessTreeTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "lt-tree-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    [Fact]
    public void KillTree_Takes_The_Grandchild_Down_Too()
    {
        if (!OperatingSystem.IsWindows()) return;

        string childName = "lt-tree-" + Guid.NewGuid().ToString("N");
        string childExe = Path.Combine(_tmp, childName + ".exe");
        Directory.CreateDirectory(_tmp);
        File.Copy(Path.Combine(Environment.SystemDirectory, "timeout.exe"), childExe);

        var parent = new Process();
        parent.StartInfo.FileName = "cmd.exe";
        parent.StartInfo.ArgumentList.Add("/c");
        parent.StartInfo.ArgumentList.Add(childExe);
        parent.StartInfo.ArgumentList.Add("/t");
        parent.StartInfo.ArgumentList.Add("300");
        parent.StartInfo.CreateNoWindow = true;
        parent.Start();

        Process? grandchild = null;
        for (int i = 0; i < 200 && grandchild is null; i++)
        {
            grandchild = Process.GetProcessesByName(childName).FirstOrDefault();
            if (grandchild is null) Thread.Sleep(25);
        }
        Assert.NotNull(grandchild); // the tree exists before we cut it

        ProcessRunner.KillTree(parent);

        for (int i = 0; i < 200 && !grandchild.HasExited; i++) Thread.Sleep(25);
        Assert.True(grandchild.HasExited, "grandchild survived the parent's tree-kill");
    }
}
