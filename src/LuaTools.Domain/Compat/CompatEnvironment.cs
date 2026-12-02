using System.IO;
using System.Text.Json;

namespace LuaTools.Domain.Compat;


/// <summary>Probe-able snapshot of the host — tests construct it directly.</summary>
public sealed record CompatEnvironment(
    int OsBuild, string Arch, int DotNetRuntimeMajor, bool SteamInstalled,
    long? FreeDiskBytes, string? BstVersion, string AppVersion);
