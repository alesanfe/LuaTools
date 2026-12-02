using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace LuaTools.Infrastructure.Logging;


/// <summary>
/// JSON-lines file logger with size rotation and age retention.
/// <c>logs\luatools-yyyyMMdd.log</c> → when past MaxBytes it rolls to <c>.1</c>, <c>.2</c>…;
/// files older than RetentionDays are swept at startup.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    public const long MaxBytes = 10 * 1024 * 1024;   // 10 MB per file
    public const int RetentionDays = 7;
    private const int MaxRollFiles = 5;

    private readonly string _dir;
    private readonly IClock _clock = SystemClock.Instance;
    private readonly object _gate = new();
    private StreamWriter? _writer;
    private string? _currentPath;
    private LogLevel _minLevel = LogLevel.Information;

    public FileLoggerProvider()
    {
        _dir = Path.Combine(Platform.AppData.Dir, "logs");
        SweepOldFiles();
    }

    /// <summary>Test-only: write elsewhere (and freeze the clock).</summary>
    internal FileLoggerProvider(string dir, IClock? clock = null)
    {
        _dir = dir;
        _clock = clock ?? SystemClock.Instance;
    }

    /// <summary>Temporary diagnostic level: raise to Debug for a support session, drop back after.</summary>
    public void SetLevel(LogLevel level) => _minLevel = level;

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    private void Write(LogLevel level, string json)
    {
        if (level < _minLevel) return;
        lock (_gate)
        {
            try
            {
                string path = Path.Combine(_dir, $"luatools-{_clock.Now:yyyyMMdd}.log");
                if (!string.Equals(_currentPath, path) || _writer is null || _writer.BaseStream.Length > MaxBytes)
                {
                    _writer?.Dispose();
                    if (string.Equals(_currentPath, path) && File.Exists(path)) Roll(path);
                    Directory.CreateDirectory(_dir);
                    _writer = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
                    { AutoFlush = true };
                    _currentPath = path;
                    WriteSessionHeader();
                }
                _writer.WriteLine(json);
            }
            catch { /* logging must never take the app down */ }
        }
    }

    // Session marker so support logs always carry app/dll identity — OBS-001.
    private void WriteSessionHeader()
    {
        try
        {
            var asm = System.Reflection.Assembly.GetExecutingAssembly();
            var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(asm.Location);
            var bst = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name is "BetterSteamTools" or "OpenSteamTools");
            _writer!.WriteLine(
                $"{{\"ts\":\"{_clock.UtcNow:o}\",\"lvl\":\"INF\",\"cat\":\"app.session\"," +
                $"\"msg\":\"log session\",\"guiVersion\":\"{info.ProductVersion ?? asm.GetName().Version?.ToString() ?? "unknown"}\"," +
                $"\"dllVersion\":\"{(bst?.GetName().Version?.ToString() ?? "not-loaded")}\"," +
                $"\"os\":\"{Environment.OSVersion}\",\"clr\":\"{Environment.Version}\"}}");
        }
        catch { /* never log the logger's own failures — recursion */ }
    }

    private static void Roll(string path)
    {
        try
        {
            for (int i = MaxRollFiles - 1; i >= 0; i--)
            {
                string src = i == 0 ? path : $"{path}.{i}";
                string dst = $"{path}.{i + 1}";
                if (File.Exists(dst)) File.Delete(dst);
                if (File.Exists(src)) File.Move(src, dst);
            }
        }
        catch { /* rotation is best-effort — an old file simply lingers */ }
    }

    private void SweepOldFiles()
    {
        try
        {
            if (!Directory.Exists(_dir)) return;
            var cutoff = _clock.Now.LocalDateTime.AddDays(-RetentionDays);
            foreach (string f in Directory.GetFiles(_dir, "luatools-*.log*").Where(f => File.GetLastWriteTime(f) < cutoff))
                try { File.Delete(f); } catch { /* file may be held by another process — skip it */ }
        }
        catch { /* retention sweep is best-effort */ }
    }

    private sealed class FileLogger(FileLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            var s = new ScopeChain(this, state) { Parent = _scopes };
            _scopes = s;
            return s;
        }

        // A tiny linked list of active scope states per logger instance; Dispose pops.
        private sealed class ScopeChain(FileLogger logger, object state) : IDisposable
        {
            public readonly object State = state;
            public ScopeChain? Parent;
            public void Dispose() { logger._scopes = Parent; }
        }

#pragma warning disable IDISP008 // nodes are owned by the BeginScope caller (the logging framework
        private ScopeChain? _scopes; // disposes them, which pops the chain) — never by this logger.
#pragma warning restore IDISP008

        public bool IsEnabled(LogLevel logLevel) => logLevel >= owner._minLevel;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            string message = LogRedactor.Scrub(formatter(state, exception));

            using var doc = new Utf8JsonWriterHack();
            doc.W.WriteStartObject();
            doc.W.WriteString("ts", owner._clock.UtcNow.ToString("o"));
            doc.W.WriteString("lvl", logLevel.ToString()[..3].ToUpperInvariant());
            doc.W.WriteString("cat", category);
            doc.W.WriteString("msg", message);

            // Structured fields from scope state (correlation id, operation, appid…).
            foreach (var kv in ScopeFields())
                doc.W.WriteString(LogRedactor.Scrub(kv.Key), LogRedactor.Scrub(kv.Value?.ToString() ?? ""));

            if (exception is not null)
            {
                doc.W.WriteString("ex", exception.GetType().Name);
                doc.W.WriteString("exmsg", LogRedactor.Scrub(exception.Message));
            }
            doc.W.WriteEndObject();
            owner.Write(logLevel, doc.ToJson());
        }

        private IEnumerable<KeyValuePair<string, object?>> ScopeFields()
        {
            for (var s = _scopes; s is not null; s = s.Parent)
            {
                if (s.State is IEnumerable<KeyValuePair<string, object?>> fields)
                    foreach (var kv in fields) yield return kv;
                else if (s.State is not null)
                    yield return new("scope", s.State);
            }
        }

        private sealed class Utf8JsonWriterHack : IDisposable
        {
            private readonly MemoryStream _ms = new();
            public readonly Utf8JsonWriter W;
            public Utf8JsonWriterHack() => W = new Utf8JsonWriter(_ms);
            public string ToJson() { W.Flush(); return Encoding.UTF8.GetString(_ms.ToArray()); }
            public void Dispose() { W.Dispose(); _ms.Dispose(); }
        }
    }

    public void Dispose() { lock (_gate) { _writer?.Dispose(); _writer = null; } }
}
