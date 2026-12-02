using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace LuaTools.Domain;


public sealed class PendingRequest
{
    public string? m { get; set; }
    public string? a { get; set; }
}
