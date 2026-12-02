using System;
using System.Threading;
using System.Threading.Tasks;
using LuaTools.Application.Abstractions;

namespace LuaTools.Application.Sources;


/// <summary>RES-001: what a depot manifest fetch needs.</summary>
/// <param name="AppId">The game the depot belongs to, when the caller knows it. Pack-declared
/// depot-manifest sources address files per app; sources that key only off the depot ignore it.</param>
public sealed record ManifestFetchRequest(long DepotId, string ManifestId, long? AppId = null);
