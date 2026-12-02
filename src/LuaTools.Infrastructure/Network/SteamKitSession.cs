using System.Collections.Concurrent;
using SteamKit2;
using SteamKit2.CDN;

namespace LuaTools.Infrastructure.Network;

/// <summary>
/// Owns the app's single Steam CM connection for native depot downloads: connects once,
/// logs on anonymously (<see cref="SteamUser.LogOnAnonymous"/> — the same branch DepotDownloaderMod
/// takes), and stays up for the process lifetime. All SteamKit2 job/callback types are handled
/// internally by the client; the only callbacks this class observes are Connected/Disconnected/
/// LoggedOn, pumped on a background task.
/// </summary>
/// <remarks>
/// One shared session is what makes the native engine safe where the external tool needed
/// <c>_runGate</c>: separate DepotDownloaderMod processes each hold their own anonymous login and
/// Steam disconnects them for sharing a LoginID. Here every depot rides the same session, so
/// concurrent depot jobs can't kick each other off CM.
/// </remarks>
public sealed class SteamKitSession : LuaTools.Infrastructure.Downloads.ISteamKitGateway, IAsyncDisposable
{
    private static readonly TimeSpan LogonTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan ServerListTtl = TimeSpan.FromHours(1);
    private const int MaxServers = 40;
    private const string PublicBranch = "public";

    private readonly SteamClient _client = new();
    private readonly Client _cdn;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();

    private CancellationTokenSource? _pumpCts;
    private Task? _pumpTask;
    private TaskCompletionSource<bool>? _logonWait;

    private volatile bool _loggedOn;
    private uint _cellId;

    private DateTime _serversStamp = DateTime.MinValue;
    private IReadOnlyList<Server>? _servers;

    // CDN auth tokens are per (depot, host) and expire server-side; cache until shortly before.
    private readonly ConcurrentDictionary<(uint Depot, string Host), (string? Token, DateTime Exp)> _tokens = new();

    public SteamKitSession() => _cdn = new Client(_client);

    // ── Session lifecycle ────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task EnsureSessionAsync(CancellationToken ct)
    {
        if (_loggedOn) return;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_loggedOn) return;
            EnsurePump();

            var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _logonWait = wait;
            try
            {
                if (!_client.IsConnected)
                    _client.Connect();
                else
                    _client.GetHandler<SteamUser>()?.LogOnAnonymous();

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(LogonTimeout);
                bool ok;
                try { ok = await wait.Task.WaitAsync(timeout.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { ok = false; } // logon timeout

                if (!ok || !_loggedOn)
                    throw new InvalidOperationException("Steam CM anonymous logon failed or timed out");
            }
            finally { _logonWait = null; }
        }
        finally { _gate.Release(); }
    }

    private void EnsurePump()
    {
        lock (_sync)
        {
            if (_pumpTask is not null) return;
            _pumpCts?.Dispose();
            _pumpCts = new CancellationTokenSource();
            _pumpTask = PumpAsync(_pumpCts.Token);
        }
    }

    /// <summary>The only consumer of the callback queue: session-state transitions. API calls
    /// (SteamContent/SteamApps/CDN) complete through SteamKit's internal dispatch and don't need
    /// this loop — it exists so Connect/LogOnAnonymous outcomes are observable.</summary>
    private async Task PumpAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            CallbackMsg cb;
            try { cb = await _client.WaitForCallbackAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch { await Task.Delay(250, ct).ConfigureAwait(false); continue; }

            switch (cb)
            {
                case SteamClient.ConnectedCallback:
                    try { _client.GetHandler<SteamUser>()?.LogOnAnonymous(); }
                    catch { /* connect raced a disconnect; the next Ensure retries */ }
                    break;

                case SteamClient.DisconnectedCallback:
                    _loggedOn = false;
                    _servers = null;
                    _serversStamp = DateTime.MinValue;
                    _tokens.Clear();
                    _logonWait?.TrySetResult(false);
                    break;

                case SteamUser.LoggedOnCallback logon:
                    if (logon.Result == EResult.OK)
                    {
                        _loggedOn = true;
                        _cellId = logon.CellID;
                        _logonWait?.TrySetResult(true);
                    }
                    else
                    {
                        _loggedOn = false;
                        _logonWait?.TrySetResult(false);
                    }
                    break;
            }
        }
    }

    // ── ISteamKitGateway ─────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<IReadOnlyList<Server>> GetCdnServersAsync(CancellationToken ct)
    {
        await EnsureSessionAsync(ct).ConfigureAwait(false);

        lock (_sync)
        {
            if (_servers is not null && DateTime.UtcNow - _serversStamp < ServerListTtl)
                return _servers;
        }

        var content = _client.GetHandler<SteamContent>()
            ?? throw new InvalidOperationException("SteamContent handler unavailable");
        var servers = await content.GetServersForSteamPipe(
                _cellId > 0 ? _cellId : null, MaxServers).ConfigureAwait(false);

        lock (_sync)
        {
            _servers = [.. servers];
            _serversStamp = DateTime.UtcNow;
            return _servers;
        }
    }

    /// <inheritdoc/>
    public async Task<ulong> GetManifestRequestCodeAsync(
        uint depotId, uint appId, ulong manifestId, CancellationToken ct)
    {
        await EnsureSessionAsync(ct).ConfigureAwait(false);
        var content = _client.GetHandler<SteamContent>()
            ?? throw new InvalidOperationException("SteamContent handler unavailable");
        return await content.GetManifestRequestCode(depotId, appId, manifestId, PublicBranch, null)
            .WaitAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<string?> GetCdnAuthTokenAsync(uint appId, uint depotId, string host, CancellationToken ct)
    {
        await EnsureSessionAsync(ct).ConfigureAwait(false);

        var key = (depotId, host);
        if (_tokens.TryGetValue(key, out var cached) && cached.Exp > DateTime.UtcNow.AddMinutes(1))
            return cached.Token;

        string? token = null;
        DateTime exp = DateTime.UtcNow.AddMinutes(30);
        try
        {
            var content = _client.GetHandler<SteamContent>();
            if (content is not null)
            {
                var t = await content.GetCDNAuthToken(appId, depotId, host).WaitAsync(ct).ConfigureAwait(false);
                if (t.Result == EResult.OK && !string.IsNullOrEmpty(t.Token))
                {
                    token = t.Token;
                    if (t.Expiration > DateTime.UtcNow) exp = t.Expiration;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* token-less CDNs are normal; proceed without */ }

        _tokens[key] = (token, exp);
        return token;
    }

    /// <inheritdoc/>
    public async Task<DepotManifest> DownloadManifestAsync(
        uint depotId, ulong manifestId, ulong requestCode, Server server,
        byte[] depotKey, string? authToken, CancellationToken ct) =>
        await _cdn.DownloadManifestAsync(depotId, manifestId, requestCode, server, depotKey, null, authToken)
            .WaitAsync(ct).ConfigureAwait(false);

    /// <inheritdoc/>
    public async Task<byte[]> DownloadChunkAsync(
        uint depotId, DepotManifest.ChunkData chunk, Server server,
        byte[] depotKey, string? authToken, CancellationToken ct)
    {
        var buffer = new byte[chunk.UncompressedLength];
        int written = await _cdn.DownloadDepotChunkAsync(depotId, chunk, server, buffer, depotKey, null, authToken)
            .WaitAsync(ct).ConfigureAwait(false);
        if (written != chunk.UncompressedLength)
            throw new InvalidDataException(
                $"CDN chunk truncated: got {written} of {chunk.UncompressedLength} bytes");
        return buffer;
    }

    /// <inheritdoc/>
    public async Task<string?> TryGetDepotKeyHexAsync(uint appId, uint depotId, CancellationToken ct)
    {
        await EnsureSessionAsync(ct).ConfigureAwait(false);
        var apps = _client.GetHandler<SteamApps>()
            ?? throw new InvalidOperationException("SteamApps handler unavailable");

        var job = apps.GetDepotDecryptionKey(depotId, appId);
        job.Timeout = TimeSpan.FromSeconds(20);
        var cb = await job.ToTask().WaitAsync(ct).ConfigureAwait(false);

        // Anonymous sessions only own free apps — a non-OK result just means "no key here",
        // which the lua/config.vdf providers may still cover. Never an error.
        return cb.Result == EResult.OK && cb.DepotKey is { Length: 32 } key
            ? Convert.ToHexString(key).ToLowerInvariant()
            : null;
    }

    /// <inheritdoc/>
    public async Task<KeyValue?> GetAppInfoAsync(uint appId, CancellationToken ct)
    {
        await EnsureSessionAsync(ct).ConfigureAwait(false);
        var apps = _client.GetHandler<SteamApps>()
            ?? throw new InvalidOperationException("SteamApps handler unavailable");

        try
        {
            var tokens = await apps.PICSGetAccessTokens(appId, null).ToTask().WaitAsync(ct).ConfigureAwait(false);
            tokens.AppTokens.TryGetValue(appId, out ulong accessToken);

            var job = apps.PICSGetProductInfo(
                new SteamApps.PICSRequest(appId, accessToken), null, metaDataOnly: false);
            job.Timeout = TimeSpan.FromSeconds(30);
            var set = await job.ToTask().WaitAsync(ct).ConfigureAwait(false);
            if (!set.Complete) return null;

            // Results may be chunked; the final callback carries the cumulative Apps map.
            var info = set.Results?.LastOrDefault(c => c.Apps.ContainsKey(appId));
            return info is not null && info.Apps.TryGetValue(appId, out var product)
                ? product.KeyValues
                : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; } // PICS is enrichment — any failure means "no appinfo", not an error
    }

    /// <summary>Drop cached state when the connection drops so the next Ensure re-establishes
    /// cleanly (servers/tokens are session-scoped).</summary>
    public async ValueTask DisposeAsync()
    {
        if (_pumpCts is not null) await _pumpCts.CancelAsync().ConfigureAwait(false);
        if (_pumpTask is not null)
        {
#pragma warning disable VSTHRD003 // pump task is owned by this session — started by EnsurePump
            try { await _pumpTask.ConfigureAwait(false); } catch { /* shutdown path */ }
#pragma warning restore VSTHRD003
        }
        _pumpCts?.Dispose();
        _cdn.Dispose();
        try { _client.Disconnect(); } catch { /* already gone */ }
    }
}
