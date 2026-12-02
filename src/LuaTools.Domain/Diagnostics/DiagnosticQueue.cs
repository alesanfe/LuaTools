using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using LuaTools.Domain.Downloads;

namespace LuaTools.Domain.Diagnostics;


public sealed record DiagnosticQueue(int Total, int Queued, int Running, int Paused,
    int Completed, int Failed, int Cancelled);
