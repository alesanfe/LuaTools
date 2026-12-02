using System;
using System.Threading;
using System.Threading.Tasks;
using LuaTools.Application.Abstractions;

namespace LuaTools.Application.Sources;


/// <summary>RES-001: a fetched manifest plus where it came from (recorded in provenance).</summary>
public sealed record ManifestSourceResult(string ManifestPath, string Provenance);
