namespace LuaTools.Domain;


public enum SignatureStatus
{
    /// <summary>Signed and the chain verifies.</summary>
    Valid,
    /// <summary>Not signed (or signature does not verify).</summary>
    Unsigned,
    /// <summary>Signature check does not apply (scripts, non-Windows).</summary>
    NotApplicable,
    /// <summary>Check attempted but could not run.</summary>
    Unknown,
}
