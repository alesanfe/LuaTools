using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using LuaTools.Domain.Downloads;

namespace LuaTools.Domain.Diagnostics;


public sealed record DiagnosticVersions(string GuiVersion, string DllVersion);
