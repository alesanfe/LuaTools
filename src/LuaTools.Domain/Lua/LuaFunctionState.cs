namespace LuaTools.Domain.Lua;

/// <summary>
/// LT-UNLOCK-012: compatibility state of one lua function call as LuaTools treats it.
/// Replaces the old binary admitted/rejected classification (LT-LUA-003 corrected): a function
/// LuaTools cannot apply is still recognised and preserved — never silently dropped, never
/// executed by accident. Blocked means "tracked in the backlog behind the LT-UNLOCK-016 gate",
/// not "discarded".
/// </summary>
public enum LuaFunctionState
{
    /// <summary>Fully supported: parsed, editable and applied (addappid, setManifestid).</summary>
    Executable,

    /// <summary>Recognised and shown in the editor; structured editing allowed; not applied.</summary>
    EditableRestricted,

    /// <summary>Recognised and survives round-trips untouched; no editing, no application.</summary>
    ConservedRestricted,

    /// <summary>Exists in the backlog behind LT-UNLOCK-016 governance; must never execute.</summary>
    Blocked,

    /// <summary>Not in the catalogue: preserved verbatim, reported as unknown.</summary>
    Unknown,

    /// <summary>Cannot even be preserved with guarantees (e.g. malformed beyond recognition).</summary>
    Incompatible,
}

/// <summary>
/// LT-UNLOCK-014: ordered permission levels for the LT-UNLOCK epic. Each level needs its own
/// explicit confirmation — a generic "accept" never authorises every operation, and inspection
/// never grants write access. Confirmations never embed full sensitive material.
/// </summary>
public enum UnlockPermission
{
    /// <summary>Read-only inspection of metadata. No write access implied.</summary>
    Inspeccion = 0,

    /// <summary>Editing a local file the user already owns.</summary>
    EdicionLocal = 1,

    /// <summary>Bringing external content into the vault/stores.</summary>
    Importacion = 2,

    /// <summary>Copying sensitive material out (export, clipboard).</summary>
    Exportacion = 3,

    /// <summary>Reading authentication material out of a running environment.</summary>
    Extraccion = 4,

    /// <summary>Producing effects on the system (writing credential stores, patching).</summary>
    Aplicacion = 5,

    /// <summary>Modifying files outside the app's own stores.</summary>
    ModificacionExterna = 6,

    /// <summary>Network operations beyond plain downloads.</summary>
    Red = 7,
}
