using System;
using NSec.Cryptography;
using LuaTools.Infrastructure.Security;
using Xunit;

namespace LuaTools.Tests;

/// <summary>SEC-002: Ed25519 verification of signed update manifests. Keys are generated per-test —
/// the production trusted set ships empty until the release keypair is embedded.</summary>
public class SignedManifestTests : IDisposable
{
    private readonly Key _signingKey = Key.Create(SignatureAlgorithm.Ed25519,
        new KeyCreationParameters { ExportPolicy = KeyExportPolicies.AllowPlaintextExport });

    private static readonly DateTimeOffset Now = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    public void Dispose() => _signingKey.Dispose();

    private SignedManifest Unsigned() => new(
        Version: "1.2.3",
        FilePath: "opensteamtool/v1.2.3/OpenSteamTool.dll",
        Sha256: new string('a', 64),
        SchemaVersion: "1",
        KeyId: "bst-2026-01",
        GeneratedAt: "2026-01-01T00:00:00Z",
        ExpiresAt: "2999-01-01T00:00:00Z",
        Signature: null);

    private SignedManifest Signed(SignedManifest m) =>
        m with
        {
            Signature = Convert.ToBase64String(
            SignatureAlgorithm.Ed25519.Sign(_signingKey, ManifestSignature.CanonicalPayload(m)))
        };

    private IReadOnlyDictionary<string, byte[]> Trusted() =>
        new Dictionary<string, byte[]> { ["bst-2026-01"] = _signingKey.Export(KeyBlobFormat.RawPublicKey) };

    [Fact]
    public void Valid_Signature_Verifies()
    {
        var m = Signed(Unsigned());
        Assert.Equal(ManifestSignatureStatus.Valid, ManifestSignature.Verify(m, Now, Trusted()));
    }

    [Fact]
    public void Tampered_Version_Fails()
    {
        var m = Signed(Unsigned()) with { Version = "9.9.9" };
        Assert.Equal(ManifestSignatureStatus.BadSignature, ManifestSignature.Verify(m, Now, Trusted()));
    }

    [Fact]
    public void Tampered_Sha256_Fails()
    {
        var m = Signed(Unsigned()) with { Sha256 = new string('b', 64) };
        Assert.Equal(ManifestSignatureStatus.BadSignature, ManifestSignature.Verify(m, Now, Trusted()));
    }

    [Fact]
    public void Unknown_KeyId_Rejected()
    {
        // Signed correctly but under a keyId the client doesn't trust.
        var forged = Unsigned() with { KeyId = "attacker-key" };
        var signedForged = forged with
        {
            Signature = Convert.ToBase64String(
            SignatureAlgorithm.Ed25519.Sign(_signingKey, ManifestSignature.CanonicalPayload(forged)))
        };
        Assert.Equal(ManifestSignatureStatus.UnknownKey,
            ManifestSignature.Verify(signedForged, Now, Trusted()));
    }

    [Fact]
    public void Expired_Manifest_Rejected()
    {
        var m = Signed(Unsigned() with { ExpiresAt = "2020-01-01T00:00:00Z" });
        Assert.Equal(ManifestSignatureStatus.Expired, ManifestSignature.Verify(m, Now, Trusted()));
    }

    [Fact]
    public void Unsigned_Manifest_Accepted_As_Legacy()
    {
        Assert.Equal(ManifestSignatureStatus.Unsigned, ManifestSignature.Verify(Unsigned(), Now, Trusted()));
    }

    [Fact]
    public void Newer_SchemaVersion_Rejected()
    {
        var m = Signed(Unsigned() with { SchemaVersion = "99" });
        Assert.Equal(ManifestSignatureStatus.UnsupportedVersion,
            ManifestSignature.Verify(m, Now, Trusted()));
    }

    [Fact]
    public void Missing_Signed_Fields_Are_Malformed()
    {
        var m = Signed(Unsigned()) with { KeyId = null };
        Assert.Equal(ManifestSignatureStatus.Malformed, ManifestSignature.Verify(m, Now, Trusted()));
    }

    [Fact]
    public void Garbage_Signature_Is_Malformed()
    {
        var m = Unsigned() with { Signature = "!!!not-base64!!!" };
        Assert.Equal(ManifestSignatureStatus.Malformed, ManifestSignature.Verify(m, Now, Trusted()));
    }

    [Fact]
    public void Signature_From_Wrong_Key_Fails()
    {
        using var other = Key.Create(SignatureAlgorithm.Ed25519,
            new KeyCreationParameters { ExportPolicy = KeyExportPolicies.AllowPlaintextExport });
        var m = Unsigned();
        var forged = m with
        {
            Signature = Convert.ToBase64String(
            SignatureAlgorithm.Ed25519.Sign(other, ManifestSignature.CanonicalPayload(m)))
        };
        Assert.Equal(ManifestSignatureStatus.BadSignature, ManifestSignature.Verify(forged, Now, Trusted()));
    }
}
