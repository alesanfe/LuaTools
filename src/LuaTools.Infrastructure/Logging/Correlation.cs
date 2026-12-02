using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace LuaTools.Infrastructure.Logging;

// ── OBS-001: structured logging to file ─────────────────────────────────────
// JSON-lines under %AppData%\LuaToolsGui\logs\, rotated by size+age, secrets redacted.
// Fields travel as scope state (see Correlation.Scope) so each line carries CorrelationId /
// Operation / AppId / JobId without string-interpolating them into the message.

/// <summary>Scopes a correlation context for the duration of a using block.</summary>
public static class Correlation
{
    private static readonly AsyncLocal<string?> _current = new();

    /// <summary>Current correlation id for this async flow, or null.</summary>
    public static string? CurrentId => _current.Value;

    /// <summary>New correlation id + logger scope with the given structured fields.</summary>
    public static IDisposable Scope(ILogger logger, string operation, params (string Key, object? Value)[] fields)
    {
        string id = Guid.NewGuid().ToString("N")[..8];
        string? parent = _current.Value;
        _current.Value = id;
        var state = new List<KeyValuePair<string, object?>>
        {
            new("CorrelationId", id),
            new("Operation", operation),
        };
        if (parent is not null) state.Add(new("ParentCorrelationId", parent));
        foreach (var (k, v) in fields) state.Add(new(k, v));
        var scope = logger.BeginScope(state);
        return new Pop(() => { scope?.Dispose(); _current.Value = parent; });
    }

    private sealed class Pop(Action restore) : IDisposable
    {
        private Action? _restore = restore;
        public void Dispose() { _restore?.Invoke(); _restore = null; }
    }
}

