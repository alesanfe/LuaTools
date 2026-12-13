using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using LuaTools.Infrastructure.Security;
using Xunit;

namespace LuaTools.Tests;

/// <summary>SEC-002: the shared Ed25519 vectors in contracts/examples must verify identically in
/// every implementation — this is the C# half; BetterSteamTools' AppUpdater self-test is the C++
/// half. A divergence here means the canonical payloads drifted.</summary>
public class SharedManifestVectorTests
{
    private static string RepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, relative);
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException($"Could not locate {relative} above {AppContext.BaseDirectory}");
    }

    public static IEnumerable<object[]> Vectors()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(
            RepoFile(Path.Combine("contracts", "examples", "manifest-signatures.json"))));
        foreach (var v in doc.RootElement.GetProperty("vectors").EnumerateArray())
        {
            var f = v.GetProperty("fields");
            string Get(string n) => f.TryGetProperty(n, out var p) && p.ValueKind == JsonValueKind.String
                ? p.GetString()! : "";
            // INT-002 compat keys: null when absent — an empty string is NOT equivalent, since a
            // present-but-empty field would still append a line to the canonical payload.
            string? GetOrNull(string n) => f.TryGetProperty(n, out var p) && p.ValueKind == JsonValueKind.String
                ? p.GetString() : null;
            yield return new object[]
            {
                v.GetProperty("name").GetString()!,
                new SignedManifest(Get("version"), Get("path"), Get("sha256"),
                    Get("schemaVersion"), Get("keyId"), Get("generatedAt"), Get("expiresAt"),
                    v.TryGetProperty("signatureB64", out var s) ? s.GetString() : null,
                    GetOrNull("minLuaToolsVersion"), GetOrNull("minBstVersion")),
                Convert.FromBase64String(v.GetProperty("publicKeyB64").GetString()!),
                v.GetProperty("expected").GetString()!,
            };
        }
    }

    [Theory]
    [MemberData(nameof(Vectors))]
    public void Shared_Vector_Verifies(string name, SignedManifest manifest, byte[] publicKey,
        string expected)
    {
        var keys = new Dictionary<string, byte[]> { [manifest.KeyId!] = publicKey };
        var status = ManifestSignature.Verify(manifest, DateTimeOffset.UtcNow, keys);
        Assert.True(Enum.TryParse<ManifestSignatureStatus>(expected, out var want) && status == want,
            $"vector '{name}': expected {expected}, got {status}");
    }
}
