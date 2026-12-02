namespace LuaTools.Infrastructure.Security;

/// <summary>SUP-003: verdict of <see cref="ToolProvenanceStore.VerifyManagedExe"/>.</summary>
public enum ToolVerification
{
    /// <summary>The exe on disk hashes to exactly what was recorded at install.</summary>
    Match,
    /// <summary>The exe's hash differs from the provenance record — substituted binary.</summary>
    Mismatch,
    /// <summary>No provenance record, or one written before exe hashes existed — cannot judge.</summary>
    Unprovenanced,
    /// <summary>The exe is not on disk at all.</summary>
    Missing,
}
