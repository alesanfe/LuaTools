using System;
using System.Threading;
using System.Threading.Tasks;
using LuaTools.Application.Abstractions;

namespace LuaTools.Application.Sources;


[Flags]
public enum ManifestSourceCaps
{
    None = 0,
    /// <summary>Serves from on-disk state — no network.</summary>
    Local = 1,
    /// <summary>Talks to a remote service.</summary>
    Remote = 2,
    /// <summary>Only works while the user is signed in.</summary>
    RequiresAuth = 4,
}
