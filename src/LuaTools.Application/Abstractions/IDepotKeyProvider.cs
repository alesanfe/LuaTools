using LuaTools.Domain.Depots;

namespace LuaTools.Application.Abstractions;

/// <summary>
/// One local source of depot decryption keys the user is authorized to hold — the installed
/// lua files LuaTools itself wrote, or Steam's own config.vdf. The chain
/// (<see cref="IDepotKeyProvider"/>s ordered by <see cref="Priority"/>) asks each in turn and
/// keeps the first value per depot id.
/// </summary>
/// <remarks>
/// Hard rules every provider keeps: keys never leave the local machine, never appear in logs or
/// diagnostics, and only LOCAL files the user already owns are read — a provider must never fetch
/// keys from a service. <see cref="DepotKeyResolution"/> values are validated (numeric depot id,
/// 64-char key); malformed entries are skipped and counted, never trusted.
/// </remarks>
public interface IDepotKeyProvider
{
    /// <summary>Stable machine id: "lua", "config-vdf". Appears in provenance notes.</summary>
    string Id { get; }

    /// <summary>Lower runs first and wins conflicts. The installed lua outranks Steam's config:
    /// a key the user explicitly placed beats whatever Steam last wrote.</summary>
    int Priority { get; }

    /// <summary>Validated keys this source can supply for <paramref name="appId"/>. Must not throw —
    /// an unreadable source reports <see cref="DepotKeySourceStatus.Unavailable"/> or
    /// <see cref="DepotKeySourceStatus.Malformed"/> instead.</summary>
    DepotKeyResolution Resolve(long appId);
}
