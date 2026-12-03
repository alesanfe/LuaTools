using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LuaTools.Domain.Lua;

/// <summary>
/// LT-UNLOCK-009/010/012: one recognised-but-restricted (or unknown) lua function call, as
/// metadata only. The sensitive argument VALUES never live here — only their shape, length and
/// SHA-256 — so logs, diagnostics and the UI can discuss the call without ever exposing key
/// material. The original text survives untouched in the file itself (LuaEditor is line-based),
/// which is what makes round-trip lossless without this record carrying secrets.
/// </summary>
public record RestrictedCall
{
    /// <summary>Function name as written, lower-cased for comparison (lua calls are case-insensitive).</summary>
    public required string Function { get; init; }

    /// <summary>Compatibility state per the LT-UNLOCK-012 catalogue.</summary>
    public required LuaFunctionState State { get; init; }

    /// <summary>AppId first argument when numeric, else null.</summary>
    public long? AppId { get; init; }

    /// <summary>1-based line number in the source file.</summary>
    public required int Line { get; init; }

    /// <summary>True when the call line is commented out.</summary>
    public bool Commented { get; init; }

    /// <summary>Number of string/numeric arguments the call carries.</summary>
    public int ArgCount { get; init; }

    /// <summary>SHA-256 of the concatenated raw argument bytes — identity without disclosure.</summary>
    public string? ArgsSha256 { get; init; }

    /// <summary>Total character length of the sensitive string arguments (shape, not content).</summary>
    public int SecretChars { get; init; }

    /// <summary>Hash a raw argument payload for <see cref="ArgsSha256"/> — hex, lower-case.</summary>
    public static string HashArgs(string rawArgs)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(rawArgs));
        return Convert.ToHexString(hash).ToLower(CultureInfo.InvariantCulture);
    }
}
