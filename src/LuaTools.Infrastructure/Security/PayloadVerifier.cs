using System.IO;
using LuaTools.Domain;

namespace LuaTools.Infrastructure.Security;

/// <summary>
/// The single gate every downloaded payload passes through before it can be installed: size bound,
/// then SHA-256 against the expected hash.
/// </summary>
/// <remarks>
/// Centralizing this is the fix for a class of bugs where one download path verifies and another
/// doesn't (upstream issue #36: manifest-backed installs could place unverified binaries). Rule:
/// a payload with NO expected hash must be rejected at the caller — <see cref="Verify"/> refuses a
/// null expected hash rather than silently passing, so "forgot to fetch the hash" fails closed.
/// </remarks>
public static class PayloadVerifier
{
    /// <summary>Default cap on downloaded payloads: 4 GB. Depot zips can be large.</summary>
    public const long DefaultMaxBytes = 4L * 1024 * 1024 * 1024;

    /// <summary>
    /// Verify <paramref name="path"/> against <paramref name="expectedSha256"/> (hex, required) and
    /// <paramref name="maxBytes"/>.
    /// </summary>
    /// <returns>Null on success; a non-null <see cref="AppFailure"/> describing why it was rejected.</returns>
    public static AppFailure? Verify(
        string path, string? expectedSha256, long maxBytes = DefaultMaxBytes, string? correlationId = null)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256))
            return new AppFailure("verify.no-hash", FailureCategory.Integrity, null,
                $"Refusing to install {path}: no expected hash supplied (fail-closed)", false, correlationId);

        long size;
        try { size = new FileInfo(path).Length; }
        catch (Exception ex)
        {
            return new AppFailure("verify.unreadable", FailureCategory.Storage, null,
                $"Cannot stat {path}: {ex.Message}", false, correlationId);
        }

        if (size > maxBytes)
            return new AppFailure("verify.too-large", FailureCategory.Integrity, null,
                $"{path} is {size} bytes, over the {maxBytes}-byte cap", false, correlationId);

        string? actual = FileHash.Sha256(path);
        if (actual is null)
            return new AppFailure("verify.unreadable", FailureCategory.Storage, null,
                $"Cannot read {path} for hashing", false, correlationId);

        if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
            return new AppFailure("verify.hash-mismatch", FailureCategory.Integrity, null,
                $"SHA-256 mismatch on {path}: expected {expectedSha256}, got {actual}", false, correlationId);

        return null;
    }
}
