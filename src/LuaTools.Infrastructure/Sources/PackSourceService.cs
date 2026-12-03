using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using LuaTools.Application.Abstractions;
using LuaTools.Application.Sources;
using LuaTools.Domain;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Network;
using Microsoft.Extensions.Logging;

namespace LuaTools.Infrastructure.Sources;

/// <summary>
/// Fetches from the manifest sources a pack declared. One service for all of them, because a pack names
/// a SHAPE the app already knows how to consume rather than supplying a routine of its own.
/// </summary>
/// <remarks>
/// Everything goes through <see cref="GithubProxy"/>, the existence probe included: the proxy tries the
/// url directly and only then its mirrors, so a probe that skipped it would answer "this source doesn't
/// have the game" whenever GitHub was blocked, while the download that followed would have succeeded
/// through a mirror.
/// </remarks>
public class PackSourceService(GithubProxy gh, IAppStrings? strings = null, ILogger<PackSourceService>? log = null,
    IProviderSecrets? secrets = null)
    : IPackProber
{
    // Its own client so a probe never inherits a long download timeout.
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>Overall budget for one source's probe. A game that exists nowhere walks every url
    /// and candidate; without a cap a slow proxy (e.g. a download mirror that hangs on HEAD) can
    /// hold the Add page's "Checking…" for minutes. Caller cancellation still propagates; budget
    /// exhaustion degrades to "doesn't have it".</summary>
    private static readonly TimeSpan ProbeBudget = TimeSpan.FromSeconds(60);
    private readonly IAppStrings _strings = strings ?? NullAppStrings.Instance;
    private readonly ILogger<PackSourceService>? _log = log;
    private readonly IProviderSecrets? _secrets = secrets;

    /// <summary>Does this source have the game? <see cref="PackProbeResult.NotFound"/> only when every
    /// url answered a definitive 404 — a single inconclusive url means the game may still live there,
    /// so the result degrades to <see cref="PackProbeResult.Unknown"/>. Never throws.</summary>
    public async Task<PackProbeResult> HasGameAsync(PackSource source, long appId, CancellationToken ct = default)
    {
        try
        {
            var auth = ResolveAuth(source);
            if (auth.Locked) return PackProbeResult.Unknown; // keyed source, no key — can't probe

            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(ProbeBudget);
            var probe = budget.Token;

            bool anyUnknown = false;
            foreach (string url in Urls(source, appId, auth))
            {
                // Mirror candidates exist for reachability, not content: a definitive answer from any
                // one of them (found, or a real 404 — the file is not there upstream, and a proxy
                // can't serve what upstream doesn't have) settles this url. Only an inconclusive
                // answer (timeout, 403/429/5xx, unreachable host) earns the next candidate.
                var outcome = ProbeOutcome.Unknown;
                foreach (string candidate in GithubProxy.Candidates(url))
                {
                    // The credential only ever goes to the host the pack declared — a ghproxy/jsDelivr
                    // mirror candidate of a keyed source must not see it (GithubProxy.DownloadAsync
                    // applies the same own-host rule on the fetch side).
                    string? ownHost = Uri.TryCreate(url, UriKind.Absolute, out var ownUri) ? ownUri.Host : null;
                    var headers = auth.Headers is { Count: > 0 } && ownHost is not null
                        && Uri.TryCreate(candidate, UriKind.Absolute, out var candUri)
                        && string.Equals(candUri.Host, ownHost, StringComparison.OrdinalIgnoreCase)
                        ? auth.Headers : null;
                    try { outcome = await ExistsAsync(candidate, headers, probe).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch { outcome = ProbeOutcome.Unknown; /* this candidate is out; the next one may answer */ }
                    if (outcome != ProbeOutcome.Unknown) break;
                }
                if (outcome == ProbeOutcome.Found) return PackProbeResult.Found;
                if (outcome == ProbeOutcome.Unknown) anyUnknown = true;
            }

            return anyUnknown ? PackProbeResult.Unknown : PackProbeResult.NotFound;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _log?.LogDebug(ex, "Pack source {Source} probe for {AppId} failed", source.Name, appId);
            return PackProbeResult.Unknown;
        }
    }

    /// <summary>Fetch the game to a temp file, for the existing install pipeline to take.</summary>
    public async Task<DownloadedFile> FetchAsync(
        PackSource source, long appId, IProgress<DownloadProgress>? progress, CancellationToken ct = default)
    {
        var auth = ResolveAuth(source);
        if (auth.Locked)
            throw new DownloadAbortedException(_strings.Format(StringKey.Sources_Err_NeedsKey, source.DisplayName));

        string ext = source.Kind is SourceKind.ManifestZip ? "zip" : "lua";
        string path = Path.Combine(Path.GetTempPath(), $"pack-{Sanitize(source.Name)}-{appId}.{ext}");

        // GithubProxy reports 0..1 fractions; scaled to the byte-shaped report the queue's UI speaks, so
        // the bar moves rather than sitting still.
        var sink = progress is null ? null
            : new ProgressRelay<double?>(f => progress.Report(new DownloadProgress((long)((f ?? 0) * 1000), 1000)));

        Exception? last = null;
        foreach (string url in Urls(source, appId, auth))
        {
            try
            {
                await gh.DownloadAsync(url, path, sink, ct, auth.Headers).ConfigureAwait(false);
                if (File.Exists(path) && new FileInfo(path).Length > 0)
                    return new DownloadedFile(path, $"{appId}.{ext}");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { last = ex; }
        }

        _log?.LogDebug(last, "Pack source {Source} could not fetch {AppId}", source.Name, appId);
        throw new DownloadAbortedException(_strings.Get(StringKey.Sources_Err_Fetch));
    }

    /// <summary>
    /// Does this exact url serve something? HEAD first, and on a host that refuses HEAD, a one-byte
    /// ranged GET — a pack's url is any host its author chose, and plenty answer 405 or 501 to a HEAD
    /// while serving the file perfectly well over GET. A 404 on HEAD is trusted as "not there" (it's
    /// the one status GET would agree on anyway); every other refusal — bot protection answering 403
    /// to anything that isn't a browser, included — earns the ranged GET before calling it missing.
    /// </summary>
    /// <summary>Result of probing one candidate url. <see cref="Unknown"/> covers every answer that
    /// does not prove the file absent (timeouts, 403/429/5xx, network errors) — worth trying a mirror.
    /// <see cref="NotFound"/> is a real 404: upstream answered "not there", so no proxy can serve it.</summary>
    private enum ProbeOutcome { Found, NotFound, Unknown }

    private async Task<ProbeOutcome> ExistsAsync(
        string url, IReadOnlyDictionary<string, string>? headers, CancellationToken ct)
    {
        void ApplyAuth(HttpRequestMessage r)
        {
            if (headers is not { Count: > 0 }) return;
            foreach (var (name, value) in headers) r.Headers.TryAddWithoutValidation(name, value);
        }

        using var head = new HttpRequestMessage(HttpMethod.Head, url);
        head.Headers.TryAddWithoutValidation("User-Agent", "LuaTools");
        ApplyAuth(head);
        using var headRes = await _http.SendAsync(head, ct).ConfigureAwait(false);
        if (headRes.StatusCode == HttpStatusCode.OK) return ProbeOutcome.Found;
        if (headRes.StatusCode == HttpStatusCode.NotFound) return ProbeOutcome.NotFound;

        // Range is a request, not a promise: a server may ignore it and start sending the whole file, so
        // the response is disposed without reading the body and only the status is used.
        using var get = new HttpRequestMessage(HttpMethod.Get, url);
        get.Headers.TryAddWithoutValidation("User-Agent", "LuaTools");
        get.Headers.TryAddWithoutValidation("Range", "bytes=0-0");
        ApplyAuth(get);
        using var getRes = await _http.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (getRes.StatusCode is HttpStatusCode.OK or HttpStatusCode.PartialContent) return ProbeOutcome.Found;
        if (getRes.StatusCode == HttpStatusCode.NotFound) return ProbeOutcome.NotFound;
        return ProbeOutcome.Unknown;
    }

    /// <summary>The credential the source's <c>auth</c> block resolves to for this user: either a
    /// same-host header set, a query parameter appended to every url, or nothing at all for a
    /// keyless source. <see cref="SourceAuth.Locked"/> marks a keyed source with no key configured —
    /// that is "cannot try", distinct from "tried and failed".</summary>
    private SourceAuth ResolveAuth(PackSource source)
    {
        if (source.Auth is not { } a) return SourceAuth.None;
        string? key = _secrets?.KeyFor(a.KeyId);
        if (string.IsNullOrWhiteSpace(key)) return SourceAuth.LockedSource;

        return a.Header is { } header
            ? new SourceAuth(new Dictionary<string, string>(StringComparer.Ordinal) { [header] = key }, null, key)
            : new SourceAuth(null, a.Query, key); // query parameter name + value
    }

    private sealed record SourceAuth(
        IReadOnlyDictionary<string, string>? Headers, string? QueryParam, string? Key)
    {
        public static readonly SourceAuth None = new(null, null, null);
        public static readonly SourceAuth LockedSource = new(null, null, null) { Locked = true };
        public bool Locked { get; private init; }
    }

    private static IEnumerable<string> Urls(PackSource source, long appId, SourceAuth auth)
    {
        yield return Fill(source.Url, appId, auth);
        foreach (string m in source.Mirrors) yield return Fill(m, appId, auth);
    }

    private static string Fill(string template, long appId, SourceAuth auth)
    {
        string url = template.Replace("{appid}",
            appId.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
        // The key rides as a query parameter on the source's own urls. Mirrors get it too — a mirror
        // of a keyed source is the same service from another path, which the pack author opted into.
        if (auth is { QueryParam: { } q, Key: { } key })
            url += (url.Contains('?', StringComparison.Ordinal) ? "&" : "?")
                 + $"{Uri.EscapeDataString(q)}={Uri.EscapeDataString(key)}";
        return url;
    }

    /// <summary>Keeps a pack-supplied name fit for a temp file name.</summary>
    private static string Sanitize(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
}
