using System.IO;
using System.Text.Json;

namespace LuaTools.Infrastructure.Security;

/// <summary>
/// SUP-003: provenance record for an externally-downloaded tool binary. Written next to the tool as
/// <c>&lt;tool&gt;.provenance.json</c> so "where did this exe come from, what hash did we verify, is it
/// signed" is answerable from disk without digging through logs.
/// </summary>
public sealed record ToolProvenance(
    string Tool,
    string SourceUrl,
    string? Version,
    string? ArchiveSha256,
    string SignatureStatus,
    DateTimeOffset InstalledAt,
    /// <summary>ARCH-005: contract version. Absent in files written before versioning (= v1).</summary>
    int SchemaVersion = 1,
    /// <summary>SUP-003: sha256 of the installed exe itself — what <see cref="ToolProvenanceStore.VerifyManagedExe"/>
    /// compares the live binary against at run time. Null on records written before run-time
    /// verification existed; those verify as Unprovenanced, not as tampered.</summary>
    string? ExeSha256 = null);

