using System;

namespace LuaTools.Infrastructure.Security;

/// <summary>The signed fields of a <c>latest.toml</c>-style update manifest, exactly as published.
/// String values are kept raw because they are what the signature covers — reformatting before
/// verification would break the canonical payload.</summary>
public sealed record SignedManifest(
    string Version,
    string FilePath,
    string Sha256,
    string? SchemaVersion,
    string? KeyId,
    string? GeneratedAt,
    string? ExpiresAt,
    string? Signature,
    string? MinLuaToolsVersion = null,
    string? MinBstVersion = null);

