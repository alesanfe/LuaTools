namespace LuaTools.Domain.Lua;

/// <summary>
/// Kernel-reject kinds for lua calls, mirroring the exact validations in BST's LuaConfig.cpp.
/// A call hitting any of these is a SILENT NO-OP in the kernel: it logs one warning line and
/// the call never applies — the user believes the token/stat/pin is active when it is not.
/// </summary>
public enum LuaKernelIssueKind
{
    /// <summary>First argument missing or not an integer literal (kernel: luaL_error, no-op).</summary>
    AppIdNotInteger,

    /// <summary>Integer appid outside 0..4294967295 (kernel range-checks against uint32).</summary>
    AppIdOutOfRange,

    /// <summary>Token argument missing or not a decimal string (kernel: addtoken no-op).</summary>
    TokenNotNumeric,

    /// <summary>Decimal token does not fit uint64 (kernel: ParseUInt64Decimal fails, no-op).</summary>
    TokenOutOfRange,

    /// <summary>SteamId argument missing or not all digits (kernel: setStat no-op).</summary>
    SteamIdNotNumeric,

    /// <summary>Decimal steamid does not fit uint64 (kernel: ParseUInt64Decimal fails, no-op).</summary>
    SteamIdOutOfRange,
}
