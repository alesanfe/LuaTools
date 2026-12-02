using System.IO;
using System.Security.Cryptography;
using System.Text;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.Security;

// ── SEC-005: per-user API keys that never touch plaintext config ─────────────
// DPAPI (ProtectedData, CurrentUser scope): the ciphertext lives under %AppData% but can only
// be decrypted by THIS Windows user on THIS machine. Not in appsettings.json, not in logs,
// not in diagnostic bundles — the store only ever hands back the secret to the service that
// asked, and callers should keep it out of URLs/headers that get logged.

/// <summary>
/// Stores named secrets encrypted with DPAPI at <c>%AppData%\LuaToolsGui\secrets\*.key</c>.
/// One file per secret; delete = delete the file.
/// </summary>
public sealed class SecureCredentialStore : ISecureCredentialStore
{
    private readonly string _dir;

    /// <summary>PORT-001: the directory comes from <see cref="IPlatformPaths"/> so a
    /// portable build redirects every secret in one place.</summary>
    public SecureCredentialStore(IPlatformPaths? paths = null) =>
        _dir = paths?.SecretsDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LuaToolsGui", "secrets");

    /// <summary>Test-only: store elsewhere.</summary>
    /// <summary>Explicit directory — SettingsService's isolated profiles and tests.</summary>
    public SecureCredentialStore(string dir) => _dir = dir;

    private string PathFor(string name) =>
        Path.Combine(_dir, $"{Sanitize(name)}.key");

    private static string Sanitize(string name) =>
        string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));

    public bool IsConfigured(string name) => File.Exists(PathFor(name));

    /// <summary>Slot names with a secret file present (filename minus .key, ordinal-sorted).
    /// Presence only — never decrypts; an undecryptable blob still lists (Get reports it unusable).</summary>
    public IReadOnlyList<string> ConfiguredSlots()
    {
        try
        {
            if (!Directory.Exists(_dir)) return [];
            return Directory.EnumerateFiles(_dir, "*.key")
                .Select(f => Path.GetFileNameWithoutExtension(f))
                .Where(n => !string.IsNullOrEmpty(n))
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();
        }
        catch { return []; }
    }

    /// <summary>Store a secret. Overwrites silently — rotation is just Set again.</summary>
    public void Set(string name, string secret)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        Directory.CreateDirectory(_dir);
        byte[] cipher = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(secret), null, DataProtectionScope.CurrentUser);
        // Atomic-ish: temp file + move, so a crash mid-write can't leave a half blob.
        string path = PathFor(name);
        string tmp = path + ".tmp";
        File.WriteAllBytes(tmp, cipher);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Read the secret, or null if absent/undecryptable.</summary>
    public string? Get(string name)
    {
        string path = PathFor(name);
        if (!File.Exists(path)) return null;
        try
        {
            byte[] plain = ProtectedData.Unprotect(
                File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch (CryptographicException)
        {
            return null; // different user / machine / corrupted blob — treat as "not set"
        }
    }

    public bool Delete(string name)
    {
        string path = PathFor(name);
        if (!File.Exists(path)) return false;
        try { File.Delete(path); return true; } catch { return false; }
    }
}
