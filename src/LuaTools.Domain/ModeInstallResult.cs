using System.Text.Json.Serialization;

namespace LuaTools.Domain;


/// <summary>Outcome of installing/switching to a mode. Mirrors LuaInstaller.InstallResult.</summary>
public sealed record ModeInstallResult(bool Success, string? Error, IReadOnlyList<string> Failed)
{
    public static ModeInstallResult Ok() => new(true, null, []);
    public static ModeInstallResult Fail(string error) => new(false, error, []);
}
