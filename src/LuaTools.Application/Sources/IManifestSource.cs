using System;
using System.Threading;
using System.Threading.Tasks;
using LuaTools.Application.Abstractions;

namespace LuaTools.Application.Sources;

/// <summary>
/// RES-001: one interchangeable way to obtain a depot manifest. Sources are registered in DI and
/// tried in <see cref="Priority"/> order by <see cref="ManifestFetchChain"/> — the consumer no
/// longer hardcodes "local first, then API".
/// </summary>
public interface IManifestSource
{
    string Name { get; }
    /// <summary>Lower wins. Local sources &lt; remote sources.</summary>
    int Priority { get; }
    ManifestSourceCaps Capabilities { get; }

    /// <summary>Return the manifest path + provenance, or null when this source can't serve the
    /// request — a null just falls through to the next source; throw only for a REAL failure the
    /// user must see (e.g. signed out mid-run).</summary>
    Task<ManifestSourceResult?> TryFetchAsync(ManifestFetchRequest request, CancellationToken ct);
}
