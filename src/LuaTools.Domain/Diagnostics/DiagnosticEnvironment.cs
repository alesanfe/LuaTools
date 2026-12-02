using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using LuaTools.Domain.Downloads;

namespace LuaTools.Domain.Diagnostics;


public sealed record DiagnosticEnvironment(
    string OsVersion, string Architecture, string ClrVersion, int ProcessorCount,
    long? FreeSpaceBytes, string MachineLocale);
