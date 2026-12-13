using System;
using System.Globalization;
using System.Text;
using NSec.Cryptography;

namespace LuaTools.Infrastructure.Security;

/// <summary>
/// SEC-002: Ed25519 verification for published update manifests. The manifest's own sha256 only
/// proves the payload matches what the publisher claimed — if the manifest host (or a GithubProxy
/// mirror) is compromised, both file and hash are attacker-controlled. The signature anchors trust
/// in a public key compiled into the app, so a tampered manifest fails closed.
/// </summary>
/// <remarks>
/// Canonical payload (must match the C++ implementation byte-for-byte):
/// <c>"luatools-manifest-v1\n" + schemaVersion + '\n' + version + '\n' + path + '\n' + sha256 +
/// '\n' + keyId + '\n' + generatedAt + '\n' + expiresAt + '\n'</c>, UTF-8, LF, values verbatim.
/// </remarks>
public static class ManifestSignature
{
    public const string CanonicalDomain = "luatools-manifest-v1";
    public const int SupportedSchemaVersion = 1;

    /// <summary>Trusted signers: <c>keyId</c> → raw 32-byte Ed25519 public key. Rotation: publish
    /// the new keyId here while manifests still carry the old one; remove the old entry only after
    /// every supported client understands the new keyId (two valid keys during rotation).</summary>
    public static readonly IReadOnlyDictionary<string, byte[]> TrustedPublicKeys =
        new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            // bst-manifest-2026-12 — the release signing key for update manifests. The private
            // half lives outside every repo (release secrets / maintainer custody).
            ["bst-manifest-2026-12"] =
                Convert.FromBase64String("8B9QCulZObsUkeXtKZHnOvaGolt4zXCMiPr2YI7kyC4="),
        };

    public static byte[] CanonicalPayload(SignedManifest m)
    {
        var sb = new StringBuilder(CanonicalDomain).Append('\n');
        sb.Append(m.SchemaVersion ?? "").Append('\n');
        sb.Append(m.Version).Append('\n');
        sb.Append(m.FilePath).Append('\n');
        sb.Append(m.Sha256).Append('\n');
        sb.Append(m.KeyId ?? "").Append('\n');
        sb.Append(m.GeneratedAt ?? "").Append('\n');
        sb.Append(m.ExpiresAt ?? "").Append('\n');
        // INT-002 compat fields: appended only when present, in fixed key order. Because the
        // signature commits to presence itself, an attacker cannot strip a gate (payload changes,
        // signature invalidates) nor inject one into an old manifest. Manifests signed before
        // this feature have neither key, so their payload is byte-identical to the legacy format.
        if (m.MinLuaToolsVersion is not null) sb.Append(m.MinLuaToolsVersion).Append('\n');
        if (m.MinBstVersion is not null) sb.Append(m.MinBstVersion).Append('\n');
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    /// <summary>Verify a parsed manifest. <paramref name="keys"/> overrides the trusted set —
    /// production callers use <see cref="TrustedPublicKeys"/>; tests inject their own keypair.</summary>
    public static ManifestSignatureStatus Verify(
        SignedManifest m, DateTimeOffset now,
        IReadOnlyDictionary<string, byte[]>? keys = null)
    {
        if (m.Signature is null) return ManifestSignatureStatus.Unsigned;
        if (m.KeyId is null || m.SchemaVersion is null || m.GeneratedAt is null || m.ExpiresAt is null)
            return ManifestSignatureStatus.Malformed;

        if (!int.TryParse(m.SchemaVersion, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sv)
            || sv > SupportedSchemaVersion)
            return ManifestSignatureStatus.UnsupportedVersion;

        keys ??= TrustedPublicKeys;
        if (!keys.TryGetValue(m.KeyId, out byte[]? pkBytes) || pkBytes.Length != 32)
            return ManifestSignatureStatus.UnknownKey;

        byte[] sig;
        try { sig = Convert.FromBase64String(m.Signature); }
        catch (FormatException) { return ManifestSignatureStatus.Malformed; }
        if (sig.Length != 64) return ManifestSignatureStatus.Malformed;

        bool ok;
        try
        {
            var pk = PublicKey.Import(SignatureAlgorithm.Ed25519, pkBytes, KeyBlobFormat.RawPublicKey);
            ok = SignatureAlgorithm.Ed25519.Verify(pk, CanonicalPayload(m), sig);
        }
        catch (Exception) { return ManifestSignatureStatus.BadSignature; }
        if (!ok) return ManifestSignatureStatus.BadSignature;

        if (!DateTimeOffset.TryParse(m.ExpiresAt, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out DateTimeOffset expires) || expires < now)
            return ManifestSignatureStatus.Expired;

        return ManifestSignatureStatus.Valid;
    }
}
