using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using LuaTools.Infrastructure.FileSystem;

namespace LuaTools.Infrastructure.Network;

public sealed class CefInjectorService : IHostedService, IDisposable
{
    public void Dispose()
    {
        _http.Dispose();
        foreach (var ws in _sockets.Values) ws.Dispose();
        _cts?.Dispose();
    }

    private readonly ILogger<CefInjectorService> _log;
    private readonly IFileSystem _fs;
    private CancellationTokenSource? _cts;
    private string _luatoolsJs = "";
    private string _polyfillJs = "";
    private readonly HttpClient _http = AppHttp.Create(TimeSpan.FromSeconds(30));

    // Persistent CDP WebSocket per tab (keyed by tab id), reused across calls so the fast RPC-drain
    // loop doesn't pay a connect handshake every tick. Opened lazily, evicted (and reopened next call)
    // on any socket error. Touched only from the single InjectionLoopAsync task (+ StopAsync on shutdown),
    // so no locking is needed. _cdpId hands out unique CDP command ids for response correlation.
    private readonly Dictionary<string, ClientWebSocket> _sockets = new(StringComparer.Ordinal);
    private int _cdpId;

    // CDP is opened by the `.cef-enable-remote-debugging` junction PluginInstallerService manages, not by
    // the loader DLL anymore, and Steam's own internal logic hardcodes this port. Confirmed this can't be
    // changed (file content has no effect on it), so unlike the old hook-based design (which deliberately
    // picked the uncommon 42067 to dodge collisions), this is stuck with 8080. A commonly-occupied port
    // (dev servers, Docker, etc.). PluginInstallerService.IsPort8080BusyAsync() surfaces a best-effort
    // warning for that case (probing /json to rule out Steam's own CDP server before warning. A bare bind
    // test can't tell "someone else has it" from "Steam has it and it's working correctly"); there is no
    // fallback port to switch to.
    // Fixed loopback endpoints: CefDebugUrl is Steam's own -cef-enable-debugging port and
    // BaseUrl must match the local bridge listener — both sides must agree, so making them
    // configurable would only break the pairing.
#pragma warning disable S1075 // fixed loopback protocol endpoints shared with the local bridge
    private const string CefDebugUrl = "http://127.0.0.1:8080/json";
    private const string BaseUrl = "http://127.0.0.1:6767";
#pragma warning restore S1075

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public CefInjectorService(ILogger<CefInjectorService> logger, IFileSystem? fs = null)
    {
        _log = logger;
        _fs = fs ?? PhysicalFileSystem.Instance;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        await ReloadPluginFilesAsync().ConfigureAwait(false);

        _ = Task.Run(() => InjectionLoopAsync(_cts.Token), _cts.Token);
        _log.LogInformation("CEF injector started");
    }

    /// <summary>(Re)reads luatools.js + the polyfill from disk into memory. Called once at startup, and
    /// again by PluginInstallerService right after install/uninstall. The file-finding paths get checked
    /// exactly once otherwise, so a plugin installed/updated/removed after launch would silently never take
    /// effect until the app was restarted (the app is commonly launched by the loader BEFORE anything is
    /// installed, so this isn't just a theoretical edge case). _luatoolsJs/_polyfillJs are plain strings.
    /// Reassignment is atomic, so this is safe to call while InjectionLoopAsync is concurrently reading them; the
    /// next poll cycle (~1s) just picks up the new content, no page reload needed.</summary>
    public async Task ReloadPluginFilesAsync()
    {
        var ct = _cts?.Token ?? CancellationToken.None;

        var jsPath = FindLuaToolsJs();
        if (jsPath is not null && _fs.FileExists(jsPath))
        {
            _luatoolsJs = await _fs.ReadAllTextAsync(jsPath, ct).ConfigureAwait(false);
            _log.LogInformation("Loaded luatools.js ({Length} bytes)", _luatoolsJs.Length);
        }
        else
        {
            _luatoolsJs = "";
            _log.LogWarning("luatools.js not found");
        }

        var polyfillPath = FindPolyfillJs();
        if (polyfillPath is not null && _fs.FileExists(polyfillPath))
        {
            _polyfillJs = await _fs.ReadAllTextAsync(polyfillPath, ct).ConfigureAwait(false);
        }
        else
        {
            _polyfillJs = InlinePolyfill;
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _cts?.Cancel();
        _cts?.Dispose();
        foreach (var ws in _sockets.Values)
            try { ws.Dispose(); } catch { /* best effort on shutdown */ }
        _sockets.Clear();
        return Task.CompletedTask;
    }

    // Loop cadence: tick fast (drain queued RPCs every tick so the page's calls resolve in ~150ms rather
    // than the old ~1s), but only refresh the tab list + re-inject on every Nth tick (~1s). Injection
    // doesn't need to be fast, and the liveness/re-inject logic is unchanged, just decoupled from the drain.
    private const int TickMs = 150;
    private const int InjectEveryTicks = 7; // 7 * 150ms ≈ 1s

    private async Task InjectionLoopAsync(CancellationToken ct)
    {
        // The store tabs to drain each fast tick (id + ws url), refreshed on the ~1s injection cadence.
        List<(string Id, string Ws)> storeTabs = new();
        int tick = 0;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                // ── Slow cadence (~1s): discover store tabs, ensure luatools.js is injected ──
                if (tick % InjectEveryTicks == 0)
                {
                    var live = await DiscoverStoreTabsAsync(ct).ConfigureAwait(false);
                    if (live is not null)
                        storeTabs = live;
                }

                // ── Fast cadence (every tick): drain pending CDP bridge requests ──
                foreach (var (id, ws) in storeTabs)
                    await ProcessSingleTabAsync(id, ws, ct).ConfigureAwait(false);

                tick++;
                await Task.Delay(TickMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "CEF cycle failed");
                try { await Task.Delay(1000, ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    // Inject luatools.js into every store-page tab whose JS context isn't already alive.
    // Steam reuses the same CDP tab ID across SPA-style navigation (Home <-> store pages),
    // but navigating to a different page wipes the JS context entirely, so "already
    // injected by tab ID" is the wrong signal. Check liveness in the CURRENT context every
    // cycle instead (window.__LuaToolsReady, set as the last statement of luatools.js's
    // main IIFE) and re-inject whenever it's gone. Returns null when the debug endpoint
    // had nothing to report (caller keeps the previous tab list).
    private async Task<List<(string Id, string Ws)>?> DiscoverStoreTabsAsync(CancellationToken ct)
    {
        // Millennium may also be present and running its own plugin loader on this same page.
        // That's fine now. The polyfill (InlinePolyfill) only takes over "luatools" calls and
        // passes everything else through to Millennium's real window.Millennium if one exists, so
        // the two no longer need to be mutually exclusive.
        var tabsJson = await _http.GetStringAsync(CefDebugUrl, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(tabsJson))
            return null;

        var tabs = JsonSerializer.Deserialize<List<CefTabInfo>>(tabsJson, JsonOpts) ?? new();
        var script = _polyfillJs + "\n" + _luatoolsJs;
        var live = new List<(string, string)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tab in tabs)
        {
            // Inject into ALL store pages, not just /app/ game pages: the store-wide header
            // icon (and the "games added since last restart" popup, which only fires on the
            // store home) need luatools.js present on the home page too. Steam boots straight
            // to the home page, which has no "/app/" in its URL, so the old "/app/"-only filter
            // meant the icon/popup never appeared there. luatools.js itself gates the per-game
            // "Add via LuaTools" button to /app/ pages internally, so injecting store-wide is safe.
            if (tab.Url?.Contains("store.steampowered.com", StringComparison.OrdinalIgnoreCase) == true
                && !string.IsNullOrEmpty(tab.WebSocketDebuggerUrl)
                && !string.IsNullOrEmpty(tab.Id))
            {
                seen.Add(tab.Id);
                // EvaluateReturnAsync's value.GetString() throws (silently, falling through to
                // the raw response text) for a JSON boolean, so stringify explicitly rather
                // than returning a bare boolean expression.
                var alive = await EvaluateReturnAsync(tab.Id, tab.WebSocketDebuggerUrl, "String(window.__LuaToolsReady === true)", ct).ConfigureAwait(false);
                if (!string.Equals(alive, "true"))
                    await EvaluateAsync(tab.Id, tab.WebSocketDebuggerUrl, script, ct).ConfigureAwait(false);

                live.Add((tab.Id, tab.WebSocketDebuggerUrl));
            }
        }

        // Drop persistent sockets for tabs that have gone away.
        foreach (var stale in _sockets.Keys.Where(k => !seen.Contains(k)).ToList())
            EvictSocket(stale);
        return live;
    }

    private async Task ProcessSingleTabAsync(string tabId, string wsUrl, CancellationToken ct)
    {
        try
        {
            var pendingJson = await EvaluateReturnAsync(tabId, wsUrl,
                "JSON.stringify(Object.values(window.Millennium._pending||{}).map(function(r){return{m:r.method,a:JSON.stringify(r.args)}}))", ct).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(pendingJson) || string.Equals(pendingJson, "[]") || string.Equals(pendingJson, "null"))
                return;

            var pending = JsonSerializer.Deserialize<List<PendingRequest>>(pendingJson, JsonOpts);
            if (pending is null or { Count: 0 }) return;

            var responses = new List<object>();
            foreach (var req in pending)
            {
                try
                {
                    var result = await CallBackendMethodAsync(req.m ?? "", req.a ?? "{}").ConfigureAwait(false);
                    responses.Add(new { v = JsonSerializer.Deserialize<object>(result) ?? result });
                }
                catch (Exception ex)
                {
                    responses.Add(new { e = ex.Message });
                }
            }

            var respArray = JsonSerializer.Serialize(responses);
            await EvaluateReturnAsync(tabId, wsUrl,
                "(function(r){var ks=Object.keys(window.Millennium._pending);for(var i=0;i<ks.length&&i<r.length;i++){var id=ks[i];window.Millennium._readyResponses[id]=r[i];delete window.Millennium._pending[id];}})(" + respArray + ");", ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A failed bridge delivery leaves the plugin poll loop spinning; log it so
            // "no response" reports have a traceable cause. Cancellation on shutdown is normal.
            _log.LogWarning(ex, "CDP response delivery failed");
        }
    }

    private static readonly Dictionary<string, (string HttpMethod, string Path)> MethodMap =
        new(StringComparer.Ordinal)
        {
            ["HasLuaToolsForApp"] = ("GET", "/has/{appid}"),
            ["CheckApisForApp"] = ("POST", "/check-sources/{appid}"),
            ["StartAddViaLuaToolsFromUrl"] = ("POST", "/download/{appid}"),
            ["GetAddViaLuaToolsStatus"] = ("GET", "/download-status/{appid}"),
            ["CancelAddViaLuaTools"] = ("POST", "/cancel/{appid}"),
            ["DeleteLuaToolsForApp"] = ("POST", "/remove/{appid}"),
            // Store-page popup's self-contained add pipeline (PluginAddService-backed).
            // Raw fetch() to these from the page context is blocked as mixed content
            // (HTTPS store page -> HTTP localhost); route through this CDP bridge instead.
            ["StartLuaToolsAdd"] = ("POST", "/add/{appid}"),
            ["GetLuaToolsAddStatus"] = ("GET", "/add-status/{appid}"),
            ["PickLuaToolsAddSource"] = ("POST", "/add-source/{appid}"),
            // Menu actions (Settings, Fixes, Restart Steam). Same mixed-content problem, same fix.
            ["OpenSettings"] = ("POST", "/open/settings"),
            ["OpenFix"] = ("POST", "/open/fix/{appid}"),
            ["RestartSteam"] = ("POST", "/restart-steam"),
            // Open an external URL (Discord link, etc.), and check-for-updates. Also route
            // through the bridge (previously used a dead direct-fetch to a proxy port).
            ["OpenExternalUrl"] = ("POST", "/open-url"),
            ["CheckForUpdatesNow"] = ("POST", "/check-updates"),
            // "Games added since last Steam restart" popup: read the list, then dismiss it.
            ["ReadLoadedApps"] = ("GET", "/loaded-apps"),
            ["DismissLoadedApps"] = ("POST", "/loaded-apps"),
            ["GetApiList"] = ("GET", "/api-list"),
            ["GetIconDataUrl"] = ("GET", "/icon"),
            ["GetGamesDatabase"] = ("GET", "/games-database"),
            ["Logger"] = ("POST", "/log"),
        };

    private async Task<string> CallBackendMethodAsync(string method, string argsRaw)
    {
        if (!MethodMap.TryGetValue(method, out var mapping))
            return """{"success":true}""";

        var path = SubstitutePathArgs(mapping.Path, argsRaw, method);
        var url = BaseUrl + path;
        if (string.Equals(mapping.HttpMethod, "GET"))
        {
            return await _http.GetStringAsync(url, _cts?.Token ?? CancellationToken.None).ConfigureAwait(false);
        }
        else
        {
            using var content = new StringContent(argsRaw ?? "{}", Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync(url, content, _cts?.Token ?? CancellationToken.None).ConfigureAwait(false);
            return await resp.Content.ReadAsStringAsync(_cts?.Token ?? CancellationToken.None).ConfigureAwait(false);
        }
    }

    // {placeholder} tokens in the route template get the named JSON arg, URL-escaped.
    private string SubstitutePathArgs(string path, string? argsRaw, string method)
    {
        if (argsRaw is null)
            return path;
        try
        {
            using var doc = JsonDocument.Parse(argsRaw);
            var root = doc.RootElement;
#pragma warning disable IDISP004 // JsonElement enumerators are value-type no-op disposables; the parent JsonDocument is disposed
            foreach (var prop in root.EnumerateObject())
#pragma warning restore IDISP004
            {
                path = path.Replace($"{{{prop.Name}}}", Uri.EscapeDataString(prop.Value.ToString()));
            }
        }
        catch (Exception ex)
        {
            // Malformed args from the plugin → placeholders stay literal and the call
            // likely 404s downstream; the trace explains it.
            _log.LogWarning(ex, "Backend method '{Method}' args parse failed", method);
        }
        return path;
    }

    /// <summary>Return the reused (or freshly opened) CDP socket for a tab. Throws if the connect fails.
    /// The caller evicts on any exception.</summary>
    private async Task<ClientWebSocket> GetSocketAsync(string tabId, string wsUrl, CancellationToken ct)
    {
        if (_sockets.TryGetValue(tabId, out var existing))
        {
            if (existing.State == WebSocketState.Open) return existing;
            EvictSocket(tabId); // stale (closed/aborted). Drop and reopen below
        }

        var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri(wsUrl), ct).ConfigureAwait(false);
        _sockets[tabId] = ws;
        return ws;
    }

    private void EvictSocket(string tabId)
    {
        if (_sockets.Remove(tabId, out var ws))
            try { ws.Dispose(); } catch { /* best effort */ }
    }

    /// <summary>Send a Runtime.evaluate over the tab's persistent socket and return the evaluated string
    /// value (or the raw response text if there's no plain value). Uses a unique CDP id per call and reads
    /// frames until that id comes back, skipping any interleaved event frames. On any socket error the
    /// connection is evicted so the next call transparently reopens a fresh one (same net behavior as the
    /// old open-per-call code, minus the handshake cost on the happy path).</summary>
    private async Task<string> EvaluateReturnAsync(string tabId, string wsUrl, string expression, CancellationToken ct)
    {
        try
        {
#pragma warning disable IDISP001 // ws is a pooled socket owned by the pool — not ours to dispose.
            var ws = await GetSocketAsync(tabId, wsUrl, ct).ConfigureAwait(false);
#pragma warning restore IDISP001
            int id = ++_cdpId;
            var cmd = new { id, method = "Runtime.evaluate", @params = new { expression, returnByValue = true } };
            var json = JsonSerializer.Serialize(cmd);
            await ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(json)), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);

            var buffer = new byte[65536];
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

            // Each CDP message is one WS message (possibly multi-frame). Read whole messages until we get
            // the one carrying our id. We never enable any CDP domain, so in practice the only traffic is
            // our own responses. The id check is just defensive against any stray event frames.
            while (!linked.Token.IsCancellationRequested)
            {
                var sb = new StringBuilder();
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), linked.Token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close) { EvictSocket(tabId); return ""; }
                    sb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                } while (!result.EndOfMessage);

                var responseText = sb.ToString();
                JsonElement root;
                try { using var doc = JsonDocument.Parse(responseText); root = doc.RootElement.Clone(); }
                catch { continue; } // unparseable frame. Keep reading

                if (!(root.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var rid) && rid == id))
                    continue; // an event or a different id, not our response yet

                if (root.TryGetProperty("result", out var cdpResult) &&
                    cdpResult.TryGetProperty("result", out var evalResult) &&
                    evalResult.TryGetProperty("value", out var value) &&
                    value.ValueKind == JsonValueKind.String)
                {
                    // Only a string value maps cleanly; GetString() throws on e.g. a JSON boolean, so
                    // callers that want a bool stringify it in JS (String(...)). Anything non-string
                    // falls through to the raw response text (same as the old code) rather than throwing.
                    return value.GetString() ?? responseText;
                }
                return responseText; // our response, but no plain string value (e.g. an injection eval)
            }
            return "";
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "EvaluateReturnAsync: CDP call failed");
            EvictSocket(tabId);
            return "";
        }
    }

    /// <summary>Fire-and-forget evaluate (used for injecting the polyfill + luatools.js). Shares the same
    /// persistent socket + id-correlated read path; the return value is ignored.</summary>
    private async Task EvaluateAsync(string tabId, string wsUrl, string script, CancellationToken ct)
    {
        await EvaluateReturnAsync(tabId, wsUrl, script, ct).ConfigureAwait(false);
    }

    private string? FindLuaToolsJs()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        // The frontend is no longer bundled with the app. PluginInstallerService downloads it from
        // GitHub releases into %AppData%\LuaToolsGui\plugin. If it isn't installed yet, nothing injects.
        string[] candidates =
        {
            Path.Combine(appData, "LuaToolsGui", "plugin", "public", "luatools.js"),
            Path.Combine(appData, "LuaToolsGui", "plugin", "luatools.js"),
        };
        return candidates.FirstOrDefault(_fs.FileExists);
    }

    private string? FindPolyfillJs()
    {
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "public", "millennium-polyfill.js"),
            Path.Combine(AppContext.BaseDirectory, "millennium-polyfill.js"),
        };
        return candidates.FirstOrDefault(_fs.FileExists);
    }

    /// <summary>Real Millennium (if present on this page) already defines window.Millennium.callServerMethod
    /// as one shared object used by every Millennium plugin, routed server-side by the pluginName argument.
    /// It is NOT per-plugin namespaced. Blindly overwriting it (the old behavior) broke every other
    /// Millennium plugin on the page whenever both injectors were active, not just LuaTools. This only takes
    /// over "luatools" calls and passes every other pluginName through to the real callServerMethod
    /// unchanged, so this app's CDP injection can coexist with Millennium instead of requiring it be absent.
    /// _pending/_readyResponses are attached directly onto whichever object ends up as window.Millennium
    /// (fake or real) under their original names. ProcessSingleTabAsync's polling reads/writes those regardless
    /// of which case this is.</summary>
    private const string InlinePolyfill = @"
(function(){
var real=window.Millennium;
var pending={},ready={},reqId=0;
function ltCall(p,m,a){
  var i='_ltr_'+(++reqId);
  pending[i]={method:m,args:a,ts:Date.now()};
  return new Promise(function(rv,rj){
    var mx=100;
    function ck(){
      var r=ready[i];
      if(r!==undefined){delete ready[i];if(r.e){rj(new Error(r.e))}else{rv(r.v)}return}
      if(--mx>0){setTimeout(ck,50)}else{delete pending[i];rv({success:true})}
    }
    ck();
  });
}
if(real&&typeof real.callServerMethod==='function'){
  var realCall=real.callServerMethod.bind(real);
  real.callServerMethod=function(p,m,a){return p==='luatools'?ltCall(p,m,a):realCall(p,m,a)};
  real._pending=pending;
  real._readyResponses=ready;
  window.Millennium=real;
}else{
  window.Millennium={_pending:pending,_readyResponses:ready,callServerMethod:function(p,m,a){return ltCall(p,m,a)}};
}
})();
";
}

