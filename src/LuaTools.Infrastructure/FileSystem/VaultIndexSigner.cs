using System.IO;
using System.Text;
using System.Text.Json;
using LuaTools.Application.Abstractions;
using NSec.Cryptography;

namespace LuaTools.Infrastructure.FileSystem;

/// <summary>
/// RES-004/UX-001: Ed25519 tamper-evidence for <c>index.json</c>. The vault is local, so this is
/// NOT authenticity against a malicious local attacker (the private key sits beside the data) —
/// it detects corruption, torn writes and casual edits that would redirect a reinstall to the
/// wrong variant metadata. The payload is the index serialized with <see cref="VaultIndex.Signature"/>
/// cleared, under the same options the file itself uses, so the signature covers every other
/// field byte-for-byte.
/// </summary>
internal sealed class VaultIndexSigner
{
    /// <summary>Domain separator — a signature made for another artifact can never verify here.</summary>
    private static readonly byte[] Domain = "luatools-vaultindex-v1\n"u8.ToArray();

    private readonly IFileSystem _fs;
    private readonly string _keyPath;
    private readonly JsonSerializerOptions _json;
    private byte[]? _seed;

    public VaultIndexSigner(IFileSystem fs, string keyPath, JsonSerializerOptions json)
    {
        _fs = fs;
        _keyPath = keyPath;
        _json = json;
    }

    /// <summary>Sign <paramref name="index"/> in place. Callers wrap in try/catch so a key/IO
    /// failure never blocks a vault save.</summary>
    public void Sign(VaultIndex index)
    {
        using var key = ImportKey(EnsureSeed());
        index.Signature = Convert.ToBase64String(
            SignatureAlgorithm.Ed25519.Sign(key, CanonicalPayload(index)));
    }

    /// <summary>True when the index carries no signature (legacy/unsigned — accepted during the
    /// transition) or when the signature verifies. False = tampered or corrupt.</summary>
    public bool Verify(VaultIndex index)
    {
        if (string.IsNullOrEmpty(index.Signature)) return true;
        byte[] sig;
        try { sig = Convert.FromBase64String(index.Signature); }
        catch (FormatException) { return false; }

        using var key = ImportKey(EnsureSeed());
        return SignatureAlgorithm.Ed25519.Verify(
            key.PublicKey, CanonicalPayload(index), sig);
    }

    private static Key ImportKey(byte[] seed) =>
        Key.Import(SignatureAlgorithm.Ed25519, seed, KeyBlobFormat.RawPrivateKey);

    /// <summary>Serialize the index with Signature cleared — the exact bytes the signature covers.</summary>
    private byte[] CanonicalPayload(VaultIndex index)
    {
        string? saved = index.Signature;
        index.Signature = null;
        try
        {
            var json = JsonSerializer.Serialize(index, _json);
            var payload = new byte[Domain.Length + Encoding.UTF8.GetByteCount(json)];
            Domain.CopyTo(payload, 0);
            Encoding.UTF8.GetBytes(json, payload.AsSpan(Domain.Length));
            return payload;
        }
        finally { index.Signature = saved; }
    }

    /// <summary>Load or generate the install-local Ed25519 seed. Stored raw (32 bytes, hex) in
    /// <c>signing.key</c> at the vault root — same trust boundary as the data it signs: it proves
    /// the index wasn't corrupted/edited, not who wrote it.</summary>
    private byte[] EnsureSeed()
    {
        if (_seed is not null) return _seed;

        if (_fs.FileExists(_keyPath))
        {
            try
            {
                var seed = Convert.FromHexString(_fs.ReadAllText(_keyPath).Trim());
                if (seed.Length == 32) return _seed = seed;
            }
            catch { /* fall through to regeneration */ }
        }

        using var created = Key.Create(SignatureAlgorithm.Ed25519,
            new KeyCreationParameters { ExportPolicy = KeyExportPolicies.AllowPlaintextExport });
        var generated = created.Export(KeyBlobFormat.RawPrivateKey);
        try
        {
            _fs.CreateDirectory(Path.GetDirectoryName(_keyPath)!);
            _fs.WriteAllText(_keyPath, Convert.ToHexString(generated));
        }
        catch { /* key persists only in memory this run — signatures still verify this session */ }
        return _seed = generated;
    }
}
