namespace LuaTools.Application.Sources;

/// <summary>
/// Read access to the vetted source packs: the catalog <see cref="ManifestSourceSelector"/> probes
/// when resolving availability and the settings page lists for refusals. Implemented by
/// <c>SourcePackRegistry</c> in Infrastructure — kept here so the selection strategy stays free of
/// file-system and network dependencies.
/// </summary>
public interface IPackCatalog
{
    /// <summary>Every pack file found, loaded or refused.</summary>
    IReadOnlyList<LoadedPack> Packs { get; }

    /// <summary>Sources contributed by the packs that loaded, in file then declaration order.</summary>
    IReadOnlyList<PackSource> Sources { get; }

    /// <summary>Re-read the folder. Cheap (a handful of small files) and safe to call whenever the list
    /// might have changed — a pack is added without restarting the app.</summary>
    /// <param name="reservedNames">Source names the app already uses; a pack claiming one is refused
    /// rather than shadowing it.</param>
    void Reload(IReadOnlyCollection<string> reservedNames);
}

/// <summary>Availability probe for pack-declared sources. Never throws: an inconclusive probe
/// (network failure, timed-out budget, keyed source without the key) answers
/// <see cref="PackProbeResult.Unknown"/>, which the selector treats as "no row" rather than
/// claiming the source lacks the game.</summary>
public interface IPackProber
{
    Task<PackProbeResult> HasGameAsync(PackSource source, long appId, CancellationToken ct = default);
}

/// <summary>Tri-state outcome of probing one pack source for one appid. Only every url answering a
/// definitive 404 yields <see cref="NotFound"/> — a single inconclusive url means the game could
/// still live there, so the overall result is <see cref="Unknown"/>.</summary>
public enum PackProbeResult { Found, NotFound, Unknown }
