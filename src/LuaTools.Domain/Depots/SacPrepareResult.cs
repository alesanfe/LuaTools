using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using LuaTools.Domain;
using LuaTools.Domain.Downloads;

namespace LuaTools.Domain.Depots;


/// <summary>The outcome of making SteamAutoCrack runnable, so callers can say what actually happened.</summary>
public enum SacPrepareResult
{
    Ready,
    /// <summary>The user declined the .NET runtime installer's elevation prompt. Not an error.</summary>
    RuntimeDeclined,
    /// <summary>The runtime installed but Windows wants a reboot before it can be used.</summary>
    RuntimeNeedsRestart,
    RuntimeFailed,
}
