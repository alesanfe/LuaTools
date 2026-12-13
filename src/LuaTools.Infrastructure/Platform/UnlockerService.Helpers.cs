using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using LuaTools.Domain;
using LuaTools.Infrastructure.Security;

using System.Globalization;
namespace LuaTools.Infrastructure.Platform;

public partial class UnlockerService
{
    // ── Helpers ──────────────────────────────────────────────────────

    private async Task<GithubRelease?> FetchReleaseAsync(ModeDefinition def, bool forceRefresh, CancellationToken ct)
    {
        // Serve from cache within the TTL unless a forced refresh is requested.
        if (!forceRefresh
            && _releaseCache.TryGetValue(def.Mode, out var cached)
            && _clock.UtcNow.UtcDateTime - cached.fetchedAt < CacheTtl)
            return cached.release;

        // SUP-003: per-mode pins key on the mode name; Custom manages its own.
        string? pinKey = def.Mode is UnlockerMode.Bst
            ? def.Mode.ToString().ToLowerInvariant() : null;
        string? tag = def.FixedTag ?? (pinKey is null ? null : _pins.GetPin(pinKey));
        string url = tag is not null
            ? $"https://api.github.com/repos/{def.Owner}/{def.Repo}/releases/tags/{tag}"
            : $"https://api.github.com/repos/{def.Owner}/{def.Repo}/releases/latest";
        try
        {
            // Routed via GithubProxy: direct, then mirrors (for blocked/throttled regions).
            using var res = await gh.SendAsync(url, ct).ConfigureAwait(false);
            if (res is null || !res.IsSuccessStatusCode) return null;
            var release = JsonSerializer.Deserialize<GithubRelease>(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false), JsonOpts);
            if (release is not null) _releaseCache[def.Mode] = (release, _clock.UtcNow.UtcDateTime);
            return release;
        }
        catch
        {
            return null; // offline / rate-limited / parse error → caller maps to Unknown
        }
    }

    /// <summary>
    /// Fetch a mode's <c>latest.toml</c> update manifest. Version + payload filename + sha256.
    ///
    /// This is deliberately NOT an api.github.com call: it's a raw-hosted file, so a manifest-backed
    /// mode never spends any of the 60 req/hr unauthenticated GitHub API budget. It also gives a real
    /// per-file hash, which is the problem the "ost-" mirror repo exists to work around for the
    /// release-API modes. Routed through GithubProxy all the same. IsGithub covers
    /// raw.githubusercontent.com, so blocked regions still fall through to the mirrors.
    ///
    /// Shares the release cache's TTL, keyed by mode.
    /// </summary>
    private async Task<UpdateManifest?> FetchUpdateManifestAsync(ModeDefinition def, bool forceRefresh, CancellationToken ct)
    {
        if (def.UpdateManifestUrl is null) return null;
        if (!forceRefresh
            && _manifestCache.TryGetValue(def.Mode, out var cached)
            && _clock.UtcNow.UtcDateTime - cached.fetchedAt < CacheTtl)
            return cached.manifest;

        try
        {
            using var res = await gh.SendAsync(def.UpdateManifestUrl, ct).ConfigureAwait(false);
            if (res is null || !res.IsSuccessStatusCode) return null;
            var (manifest, sigStatus) = ParseSignedManifest(
                await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false), _clock.UtcNow);
            // SEC-002: a bad/expired/unknown-key signature fails closed exactly like an
            // unparsable manifest — the update is simply not offered. Unsigned is accepted
            // during the signing rollout (publishers haven't all signed yet).
            if (manifest is null || sigStatus is not (ManifestSignatureStatus.Valid or ManifestSignatureStatus.Unsigned))
                return null;
            if (manifest is not null) _manifestCache[def.Mode] = (manifest, _clock.UtcNow.UtcDateTime);
            return manifest;
        }
        catch
        {
            return null; // offline / parse error → caller maps to Unknown
        }
    }

    /// <summary>
    /// Read the keys we care about out of a flat <c>key = "value"</c> TOML. Hand-rolled on
    /// purpose. The file has no tables, arrays or nesting, so a TOML package would be a dependency
    /// bought for three lines of parsing. v2 adds the SEC-002 signature envelope
    /// (<c>schemaVersion</c>/<c>keyId</c>/<c>generatedAt</c>/<c>expiresAt</c>/<c>signature</c>) —
    /// unknown keys are ignored, so v1 manifests still parse.
    /// </summary>
    internal static (UpdateManifest? Manifest, ManifestSignatureStatus Status) ParseSignedManifest(
        string toml, DateTimeOffset now, IReadOnlyDictionary<string, byte[]>? keys = null)
    {
        string? version = null, path = null, sha = null;
        string? schemaVersion = null, keyId = null, generatedAt = null, expiresAt = null, signature = null;
        foreach (string raw in toml.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            int eq = line.IndexOf('=');
            if (eq < 0) continue;

            string key = line[..eq].Trim();
            string value = line[(eq + 1)..].Trim().Trim('"');
            switch (key)
            {
                case "version": version = value; break;
                case "path": path = value; break;
                case "sha256": sha = value; break;
                case "schemaVersion": schemaVersion = value; break;
                case "keyId": keyId = value; break;
                case "generatedAt": generatedAt = value; break;
                case "expiresAt": expiresAt = value; break;
                case "signature": signature = value; break;
            }
        }

        ParseCompatKeys(toml, out string? minLuaTools, out string? minBst);

        if (version is null or "" || path is null or "" || sha is null or "")
            return (null, ManifestSignatureStatus.Malformed);

        var signed = new SignedManifest(version, path, sha, schemaVersion, keyId, generatedAt, expiresAt, signature, minLuaTools, minBst);
        var status = ManifestSignature.Verify(signed, now, keys);

        // SEC-002 recovery mode: an expired-but-validly-signed manifest is rejected by
        // default, but LUATOOLS_ALLOW_EXPIRED_MANIFEST=1 lets an operator accept it
        // explicitly (publisher key rotation lag, offline signing host, etc.). The
        // signature itself was still verified — only freshness is waived.
        if (status == ManifestSignatureStatus.Expired && AllowExpiredManifests())
            status = ManifestSignatureStatus.Valid;

        if (status is not (ManifestSignatureStatus.Valid or ManifestSignatureStatus.Unsigned))
            return (null, status);

        // `path` is repo-relative ("opensteamtool/v1.0.0/OpenSteamTool.dll"); only the filename matters
        // to us, since that's what gets compared in the Steam root.
        return (new UpdateManifest(version, Path.GetFileName(path), sha.ToLowerInvariant(), minLuaTools, minBst), status);
    }

    /// <summary>INT-002: scan the optional version-compat keys. Kept out of the main parse
    /// loop because unknown-key tolerance means they are never required, and the main method
    /// sits at the analyzer's statement cap.</summary>
    private static void ParseCompatKeys(string toml, out string? minLuaTools, out string? minBst)
    {
        minLuaTools = null;
        minBst = null;
        foreach (string raw in toml.Split('\n'))
        {
            string line = raw.Trim();
            int eq = line.IndexOf('=');
            if (eq < 0) continue;
            string value = line[(eq + 1)..].Trim().Trim('"');
            switch (line[..eq].Trim())
            {
                case "minLuaToolsVersion": minLuaTools = value; break;
                case "minBstVersion": minBst = value; break;
            }
        }
    }

    /// <summary>Explicit recovery escape for SEC-002: accept expired (but still
    /// signature-valid) manifests. Off by default — set the env var to opt in.</summary>
    private static bool AllowExpiredManifests() =>
        string.Equals(Environment.GetEnvironmentVariable("LUATOOLS_ALLOW_EXPIRED_MANIFEST"), "1",
            StringComparison.Ordinal);

    /// <summary>Find the small Release zip (matches the pattern, excludes any Debug build).</summary>
    private static GithubAsset? FindZipAsset(ModeDefinition def, GithubRelease release)
    {
        string wanted = (def.ZipAssetPattern ?? "").Replace("{version}", release.TagName);
        return release.Assets.FirstOrDefault(a =>
                   a.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase) &&
                   !a.Name.Contains("Debug", StringComparison.OrdinalIgnoreCase))
               ?? release.Assets.FirstOrDefault(a =>
                   a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                   a.Name.Contains("Release", StringComparison.OrdinalIgnoreCase) &&
                   !a.Name.Contains("Debug", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Extract just the wanted files from an archive into <paramref name="destDir"/>
    /// (flattened). Goes through ArchiveReader — same format detection and bounded copies as
    /// every other archive consumer; destination names come from the trusted wanted list,
    /// never from entry paths.</summary>
    private static Dictionary<string, string> ExtractWanted(string zipPath, string[] wanted, string destDir)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var reader = ArchiveReader.Open(zipPath);
        foreach (var entry in reader.Entries)
        {
            if (entry.IsDirectory || entry.LinkTarget is not null) continue;
            string? match = wanted.FirstOrDefault(w => w.Equals(entry.LeafName, StringComparison.OrdinalIgnoreCase));
            if (match is null || result.ContainsKey(match)) continue;
            string dest = Path.Combine(destDir, match);
            ArchiveEntryIO.CopyToFile(entry, dest);
            result[match] = dest;
        }
        return result;
    }

    // Asset download routed via GithubProxy: direct, then mirrors (for blocked/throttled regions).
    private Task DownloadToFileAsync(string url, string destPath, IProgress<double?>? progress, CancellationToken ct) =>
        gh.DownloadAsync(url, destPath, progress, ct);

    private void StampNow(string path, DateTimeOffset now)
    {
        try
        {
            _fs.SetCreationTime(path, now.LocalDateTime);
            _fs.SetLastWriteTime(path, now.LocalDateTime);
        }
        catch { /* cosmetic */ }
    }
}
