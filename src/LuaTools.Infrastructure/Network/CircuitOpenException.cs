using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;

namespace LuaTools.Infrastructure.Network;


/// <summary>Thrown when the circuit is open — callers see a fast, typed "host is down"
/// instead of waiting for the full timeout.</summary>
public sealed class CircuitOpenException(string host, TimeSpan retryAfter)
    : Exception($"Circuit open for {host}; retry in {retryAfter.TotalSeconds:F0}s")
{
    public string Host { get; } = host;
    public TimeSpan RetryAfter { get; } = retryAfter;
}
