using System.IO;

namespace LuaTools.Domain.AppInfo;


/// <summary>What a game's launch config currently looks like, plus whether we've edited it.</summary>
public sealed record LaunchState(
    int AppId,
    uint ChangeNumber,
    IReadOnlyList<LaunchOption> Current,
    string? InstallDir,
    bool IsModded);
