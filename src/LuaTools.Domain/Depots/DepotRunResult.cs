using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LuaTools.Domain;
using LuaTools.Domain.Downloads;

namespace LuaTools.Domain.Depots;


/// <summary>Outcome of one depot's download.</summary>
public record DepotRunResult(bool Ok, string? Error);
