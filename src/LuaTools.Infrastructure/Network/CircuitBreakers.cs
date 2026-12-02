using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;

namespace LuaTools.Infrastructure.Network;


/// <summary>Static accessor mirroring <see cref="Metrics"/> — AppHttp's static pipeline
/// reaches the DI singleton through it.</summary>
public static class CircuitBreakers
{
    public static CircuitBreakerService? Current { get; set; }
}
