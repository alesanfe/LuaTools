using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;

namespace LuaTools.Infrastructure.Network;

// ── RES-003: circuit breaker per origin ─────────────────────────────────────
// A host that fails 5 times in a row is short-circuited for 60 s; one probe
// request (HalfOpen) decides whether it recovers. Success closes it again.
// 404s and other 4xx are VALID answers — they never count as service faults.

public enum CircuitState { Closed, Open, HalfOpen }

