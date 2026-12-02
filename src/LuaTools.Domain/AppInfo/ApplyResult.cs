using System.IO;

namespace LuaTools.Domain.AppInfo;


/// <summary>Outcome of writing appinfo.vdf.</summary>
public sealed record ApplyResult(bool Ok, string? Error = null, bool SteamWasRunning = false);
