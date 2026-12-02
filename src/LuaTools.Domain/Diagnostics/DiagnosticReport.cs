using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using LuaTools.Domain.Downloads;

namespace LuaTools.Domain.Diagnostics;


public sealed record DiagnosticReport(
    DateTimeOffset GeneratedAtUtc,
    DiagnosticEnvironment Environment,
    DiagnosticVersions Versions,
    IReadOnlyDictionary<string, string> Services,
    IReadOnlyDictionary<string, object?> Config,
    IReadOnlyList<string> RecentErrors,
    DiagnosticCaches Caches,
    DiagnosticQueue Queue,
    MetricsSnapshot? Metrics,
    IReadOnlyDictionary<string, string>? Circuits,
    IReadOnlyList<string>? Compat);
