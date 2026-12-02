using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.Network;

namespace LuaTools.Presentation.ViewModels;

/// <summary>
/// RES-004: shared "does this action need a connection" surface for ViewModels — one honest
/// answer per host class, plus UI-thread marshalling of <see cref="ConnectivityService.StatusChanged"/>.
/// </summary>
/// <remarks>
/// Two distinct gates, deliberately not one "is online":
/// <list type="bullet">
/// <item><see cref="NetworkAvailable"/> — false only when the machine has no connectivity at all.
/// Third-party hosts (GitHub, Hubcap, Steam store, Discord OAuth) don't depend on the
/// lua.tools backend, so <see cref="ConnectivityStatus.BackendUnavailable"/> still counts.</item>
/// <item><see cref="BackendReachable"/> — true only when lua.tools itself answers, for actions
/// served exclusively by it (Denuvo fixes listing, game search).</item>
/// </list>
/// A null service (unit tests, CLI compositions) means "don't gate".
/// </remarks>
public sealed class ConnectivityGate
{
    private readonly ConnectivityService? _conn;

    /// <summary>Subscribe <paramref name="onChanged"/> to status flips, marshalled through
    /// <paramref name="ui"/> — the connectivity timer fires on a background thread.</summary>
    public ConnectivityGate(ConnectivityService? conn, IUiMarshaller ui, Action onChanged)
    {
        _conn = conn;
        if (conn is not null)
            conn.StatusChanged += (_, _) => ui.Post(onChanged);
    }

    /// <summary>False only when there is no network at all — covers every third-party host.</summary>
    public bool NetworkAvailable => _conn?.Status != ConnectivityStatus.Offline;

    /// <summary>True only while the lua.tools backend answers (or no service — don't gate).</summary>
    public bool BackendReachable => _conn is null || _conn.Status == ConnectivityStatus.Online;
}
