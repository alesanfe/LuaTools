using System.Diagnostics;
using System.IO;
using System.Text.Json;
using LuaTools.Domain;

namespace LuaTools.Domain.Depots;


/// <summary>Outcome of a Steamless run over a game's executables.</summary>
public record SteamlessResult(int Patched, int Unchanged, int Total, string? Error)
{
    public bool Failed => Error is not null;
}
