using System.IO;
using System.Text.Json;

namespace LuaTools.Infrastructure.Security;


public static class ToolProvenanceStore
{
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    /// <summary>Write <paramref name="info"/> as <c>{tool}.provenance.json</c> inside
    /// <paramref name="toolDir"/>. Best-effort — a provenance write failure must never break an
    /// install that already verified correctly.</summary>
    public static void Write(string toolDir, ToolProvenance info)
    {
        try
        {
            Directory.CreateDirectory(toolDir);
            string path = Path.Combine(toolDir, Sanitize(info.Tool) + ".provenance.json");
            // Same temp+move pattern as SecureCredentialStore — no half-written record.
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(info, Opts));
            File.Move(tmp, path, overwrite: true);
        }
        catch { /* best effort */ }
    }

    /// <summary>Authenticode status of an installed exe, for the provenance record.</summary>
    public static SignatureStatus SignatureOf(string toolDir, string exeRelativePath) =>
        ExecutableInspector.Inspect(toolDir, new[] { exeRelativePath })
            .FirstOrDefault()?.Signature ?? SignatureStatus.Unknown;

    /// <summary>Read the provenance record for <paramref name="toolName"/> in
    /// <paramref name="toolDir"/>, or null when absent/corrupt.</summary>
    public static ToolProvenance? Read(string toolDir, string toolName)
    {
        try
        {
            string path = Path.Combine(toolDir, Sanitize(toolName) + ".provenance.json");
            return File.Exists(path)
                ? JsonSerializer.Deserialize<ToolProvenance>(File.ReadAllText(path))
                : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// SUP-003 run-time check: does the exe on disk still match the binary THIS app installed?
    /// A managed tool dir is under our exclusive control, so a hash mismatch is unambiguous
    /// substitution — the caller must refuse to run it. <see cref="ToolVerification.Unprovenanced"/>
    /// (no record, or a pre-hash record) is reported separately so the caller can warn without
    /// breaking tools installed before this check existed.
    /// </summary>
    public static ToolVerification VerifyManagedExe(string exePath, string? toolName = null)
    {
        if (!File.Exists(exePath)) return ToolVerification.Missing;
        toolName ??= Path.GetFileNameWithoutExtension(exePath);
        if (Read(Path.GetDirectoryName(exePath)!, toolName)?.ExeSha256 is not { Length: > 0 } expected)
            return ToolVerification.Unprovenanced;
        string? actual = FileHash.Sha256(exePath);
        return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)
            ? ToolVerification.Match
            : ToolVerification.Mismatch;
    }

    private static string Sanitize(string name) =>
        string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
}
