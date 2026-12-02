namespace LuaTools.Infrastructure.Security;

/// <summary>Outcome of checking a signed update manifest (SEC-002). The cases are distinct on
/// purpose: an operator must be able to tell "attacker tampered" from "we rotated keys and this
/// client is stale" from "the manifest is just old".</summary>
public enum ManifestSignatureStatus
{
    /// <summary>No <c>signature</c> field — legacy unsigned manifest. Accepted during the
    /// transition while publishers learn to sign; flip to reject once all sources sign.</summary>
    Unsigned,
    Valid,
    /// <summary><c>keyId</c> is not in the trusted set — never auto-accept an unknown key.</summary>
    UnknownKey,
    /// <summary>Signature does not verify over the canonical payload.</summary>
    BadSignature,
    /// <summary>Signature valid but <c>expiresAt</c> is past.</summary>
    Expired,
    /// <summary>Required signed fields missing or signature not valid base64/64 bytes.</summary>
    Malformed,
    /// <summary><c>schemaVersion</c> newer than this client understands.</summary>
    UnsupportedVersion,
}

