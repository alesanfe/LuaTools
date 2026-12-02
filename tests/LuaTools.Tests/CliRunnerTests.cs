using System.IO;
using LuaTools.Infrastructure.Cli;
using Xunit;

namespace LuaTools.Tests;

/// <summary>CLI-002: the pure cores — arg detection, config validation, manifest verification.</summary>
public class CliRunnerTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "cli_" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    [Fact]
    public void Only_Known_Verbs_Count_As_Cli()
    {
        Assert.True(CliRunner.IsCliInvocation(["status"]));
        Assert.True(CliRunner.IsCliInvocation(["manifests", "verify"]));
        Assert.True(CliRunner.IsCliInvocation(["auth", "status"]));
        Assert.True(CliRunner.IsCliInvocation(["update", "rollback"]));
        Assert.True(CliRunner.IsCliInvocation(["stores", "audit"]));
        Assert.True(CliRunner.IsCliInvocation(["stores", "repair"]));
        Assert.False(CliRunner.IsCliInvocation([]));
        Assert.False(CliRunner.IsCliInvocation(["--minimized"]));
        Assert.False(CliRunner.IsCliInvocation(["luatools://add/730"]));
    }

    [Fact]
    public void Config_Validate_Accepts_A_Good_Settings_File()
    {
        string f = Path.Combine(_tmp, "settings.json");
        Directory.CreateDirectory(_tmp);
        File.WriteAllText(f, """{"Language":"es","DnsMode":"default"}""");
        Assert.Equal(CliRunner.Ok, CliRunner.RunConfigValidate(f, json: false));
    }

    [Fact]
    public void Config_Validate_Flags_Bad_Json_With_CheckFailed()
    {
        string f = Path.Combine(_tmp, "settings.json");
        Directory.CreateDirectory(_tmp);
        File.WriteAllText(f, "{ not json");
        Assert.Equal(CliRunner.CheckFailed, CliRunner.RunConfigValidate(f, json: false));
    }

    [Fact]
    public void Config_Validate_Rejects_A_NonObject_Root()
    {
        string f = Path.Combine(_tmp, "settings.json");
        Directory.CreateDirectory(_tmp);
        File.WriteAllText(f, "[1,2,3]");
        Assert.Equal(CliRunner.CheckFailed, CliRunner.RunConfigValidate(f, json: false));
    }

    [Fact]
    public void Config_Validate_Missing_File_Is_A_Failed_Check_Not_An_Error()
    {
        Assert.Equal(CliRunner.CheckFailed,
            CliRunner.RunConfigValidate(Path.Combine(_tmp, "nope.json"), json: false));
    }

    [Fact]
    public void Manifests_Verify_Passes_On_Real_Steam_Magic()
    {
        string dir = Path.Combine(_tmp, "depotcache");
        Directory.CreateDirectory(dir);
        // Steam manifest magic: 0x71F617D0 little-endian → D0 17 F6 71.
        File.WriteAllBytes(Path.Combine(dir, "1_2.manifest"), [0xD0, 0x17, 0xF6, 0x71, 0, 0, 0, 0]);
        Assert.Equal(CliRunner.Ok, CliRunner.VerifyManifestDir(dir, json: false));
    }

    [Fact]
    public void Manifests_Verify_Flags_Non_Manifest_Files_With_CheckFailed()
    {
        string dir = Path.Combine(_tmp, "depotcache");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "bad.manifest"), [0x50, 0x4B, 0x03, 0x04]); // a zip, not a manifest
        Assert.Equal(CliRunner.CheckFailed, CliRunner.VerifyManifestDir(dir, json: false));
    }

    [Fact]
    public void Manifests_Verify_Empty_Dir_Is_Ok()
    {
        string dir = Path.Combine(_tmp, "depotcache");
        Directory.CreateDirectory(dir);
        Assert.Equal(CliRunner.Ok, CliRunner.VerifyManifestDir(dir, json: false));
    }

    [Fact]
    public void Cache_Groom_Core_DryRun_Reports_Without_Deleting()
    {
        string root = Path.Combine(_tmp, "luavault");
        var vault = new LuaVault(() => null, root);
        string orphan = Path.Combine(root, "730", "deadbeef.lua");
        Directory.CreateDirectory(Path.GetDirectoryName(orphan)!);
        File.WriteAllText(orphan, "junk");

        Assert.Equal(CliRunner.Ok, CliRunner.RunCacheGroomCore(vault, long.MaxValue, dryRun: true, json: false));
        Assert.True(File.Exists(orphan)); // dry-run is a report, not a mutation
    }

    [Fact]
    public void Manifests_Fetch_Rejects_Bad_Args_Before_Touching_Anything()
    {
        // Non-numeric depot/manifest ids fail argument validation (exit 3) before the
        // GUI-running guard or any auth/network work — safe to assert without a mutex.
        Assert.Equal(CliRunner.BadArgs, CliRunner.Run(["manifests", "fetch", "abc", "def"]));
        Assert.Equal(CliRunner.BadArgs, CliRunner.Run(["manifests", "fetch", "730"])); // missing manifest id
        Assert.Equal(CliRunner.BadArgs, CliRunner.Run(["manifests", "fetch"]));
    }

    [Fact]
    public void Cache_Groom_Core_Real_Run_Deletes_Orphans()
    {
        string root = Path.Combine(_tmp, "luavault");
        var vault = new LuaVault(() => null, root);
        string orphan = Path.Combine(root, "730", "deadbeef.lua");
        Directory.CreateDirectory(Path.GetDirectoryName(orphan)!);
        File.WriteAllText(orphan, "junk");

        Assert.Equal(CliRunner.Ok, CliRunner.RunCacheGroomCore(vault, long.MaxValue, dryRun: false, json: false));
        Assert.False(File.Exists(orphan));
    }

    // ── LT-CLI-002: global --dry-run ─────────────────────────────────

    [Fact]
    public void Manifests_Fetch_DryRun_Reports_Intent_Without_Session_Or_Mutex()
    {
        // Dry-run answers before the GUI-running guard and before auth: it needs neither
        // shared state nor credentials, only valid args.
        Assert.Equal(CliRunner.Ok,
            CliRunner.Run(["manifests", "fetch", "730", "123456", "--dry-run"]));
        Assert.Equal(CliRunner.Ok,
            CliRunner.Run(["manifests", "fetch", "730", "123456", "-n"]));
    }

    [Fact]
    public void Manifests_Fetch_DryRun_Still_Validates_Args()
    {
        Assert.Equal(CliRunner.BadArgs,
            CliRunner.Run(["manifests", "fetch", "abc", "def", "--dry-run"]));
    }

    [Fact]
    public void Queue_Clear_DryRun_Reports_Without_Deleting()
    {
        // Reads the real queue snapshot (whatever it holds — dry-run reports the count, keeps
        // the file) and exits Ok: reporting intent needs no GUI-free mutex.
        Assert.Equal(CliRunner.Ok, CliRunner.Run(["queue", "clear", "--dry-run"]));
    }

    [Fact]
    public void Diagnostics_Export_DryRun_Writes_No_Zip()
    {
        string zip = Path.Combine(_tmp, "diag.zip");
        Assert.Equal(CliRunner.Ok,
            CliRunner.Run(["diagnostics", "export", zip, "--dry-run"]));
        Assert.False(File.Exists(zip));
    }
}
