using System.Net.Http;

namespace LuaTools.Infrastructure.Network;


public enum ConnectivityStatus
{
    /// <summary>Backend answered. Everything works.</summary>
    Online,
    /// <summary>Backend is failing (5xx/open circuit/timeouts) but the network itself works —
    /// the neutral probe reached a third-party host.</summary>
    BackendUnavailable,
    /// <summary>Nothing reachable — likely no connectivity at all.</summary>
    Offline,
}
