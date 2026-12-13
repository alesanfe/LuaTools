using System;
using NSec.Cryptography;
using LuaTools.Domain;
using LuaTools.Infrastructure.Platform;
using LuaTools.Infrastructure.Security;
using Xunit;

namespace LuaTools.Tests;

/// <summary>SEC-002 recovery mode: an expired-but-validly-signed manifest is rejected by
/// default; LUATOOLS_ALLOW_EXPIRED_MANIFEST=1 lets an operator accept it explicitly.
/// Exercises <see cref="UnlockerService.ParseSignedManifest"/> end-to-end (TOML → verify).</summary>
public class ManifestRecoveryTests : IDisposable
{
    private const string EnvVar = "LUATOOLS_ALLOW_EXPIRED_MANIFEST";
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly Key _signingKey = Key.Create(SignatureAlgorithm.Ed25519,
        new KeyCreationParameters { ExportPolicy = KeyExportPolicies.AllowPlaintextExport });

    public void Dispose() => _signingKey.Dispose();

    private IReadOnlyDictionary<string, byte[]> Trusted() =>
        new Dictionary<string, byte[]> { ["bst-2026-01"] = _signingKey.Export(KeyBlobFormat.RawPublicKey) };

    private string SignedToml(string expiresAt)
    {
        var m = new SignedManifest("1.2.3", "opensteamtool/v1.2.3/OpenSteamTool.dll",
            new string('a', 64), "1", "bst-2026-01", "2026-01-01T00:00:00Z", expiresAt, null);
        m = m with
        {
            Signature = Convert.ToBase64String(
            SignatureAlgorithm.Ed25519.Sign(_signingKey, ManifestSignature.CanonicalPayload(m)))
        };
        return string.Join('\n',
            $"version = \"{m.Version}\"",
            $"path = \"{m.FilePath}\"",
            $"sha256 = \"{m.Sha256}\"",
            $"schemaVersion = \"{m.SchemaVersion}\"",
            $"keyId = \"{m.KeyId}\"",
            $"generatedAt = \"{m.GeneratedAt}\"",
            $"expiresAt = \"{m.ExpiresAt}\"",
            $"signature = \"{m.Signature}\"");
    }

    [Fact]
    public void Expired_Manifest_Rejected_Without_Recovery_Mode()
    {
        var prev = Environment.GetEnvironmentVariable(EnvVar);
        Environment.SetEnvironmentVariable(EnvVar, null);
        try
        {
            var (manifest, status) = UnlockerService.ParseSignedManifest(
                SignedToml("2020-01-01T00:00:00Z"), Now, Trusted());
            Assert.Null(manifest);
            Assert.Equal(ManifestSignatureStatus.Expired, status);
        }
        finally { Environment.SetEnvironmentVariable(EnvVar, prev); }
    }

    [Fact]
    public void Expired_Manifest_Accepted_With_Recovery_Mode()
    {
        var prev = Environment.GetEnvironmentVariable(EnvVar);
        Environment.SetEnvironmentVariable(EnvVar, "1");
        try
        {
            var (manifest, status) = UnlockerService.ParseSignedManifest(
                SignedToml("2020-01-01T00:00:00Z"), Now, Trusted());
            Assert.NotNull(manifest);
            Assert.Equal("1.2.3", manifest!.Version);
            Assert.Equal("OpenSteamTool.dll", manifest.File);
            Assert.Equal(ManifestSignatureStatus.Valid, status);
        }
        finally { Environment.SetEnvironmentVariable(EnvVar, prev); }
    }

    [Fact]
    public void Bad_Signature_Still_Rejected_Even_With_Recovery_Mode()
    {
        // Recovery waives freshness only — a forged manifest must never pass.
        var prev = Environment.GetEnvironmentVariable(EnvVar);
        Environment.SetEnvironmentVariable(EnvVar, "1");
        try
        {
            var toml = SignedToml("2999-01-01T00:00:00Z")
                .Replace("version = \"1.2.3\"", "version = \"9.9.9\""); // tamper after signing
            var (manifest, status) = UnlockerService.ParseSignedManifest(toml, Now, Trusted());
            Assert.Null(manifest);
            Assert.Equal(ManifestSignatureStatus.BadSignature, status);
        }
        finally { Environment.SetEnvironmentVariable(EnvVar, prev); }
    }
}
