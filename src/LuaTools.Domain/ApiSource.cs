using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using LuaTools.Domain.Downloads;

namespace LuaTools.Domain;


public sealed record ApiSource(string Name, string Url, int SuccessCode);
