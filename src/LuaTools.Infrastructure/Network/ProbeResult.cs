using System.Net.Http;

namespace LuaTools.Infrastructure.Network;


/// <summary>Internal probe outcome — finer-grained than a bool so an open circuit or a
/// 5xx (backend fault evidence) isn't confused with "the cable is out".</summary>
internal enum ProbeResult { Reachable, Unreachable, ServerFault, CircuitOpen }
