namespace LuaTools.Domain.Lua;

/// <summary>
/// LT-UNLOCK-012/013: the function catalogue — every lua call the epic tracks, with its
/// compatibility state. Case-insensitive because BST registers all names case-insensitively.
/// The UI shows these states in the editor; "blocked" never means "dropped from the backlog".
/// </summary>
public static class LuaFunctionCatalog
{
    /// <summary>State per function. Anything absent reports <see cref="LuaFunctionState.Unknown"/>.</summary>
    private static readonly IReadOnlyDictionary<string, LuaFunctionState> States =
        new Dictionary<string, LuaFunctionState>(StringComparer.OrdinalIgnoreCase)
        {
            // Admitidas y ejecutables — soporte funcional completo.
            ["addappid"] = LuaFunctionState.Executable,
            ["setmanifestid"] = LuaFunctionState.Executable,

            // LT-UNLOCK-017: delivery/configuración — parse tipado con valores, validación
            // kernel-exacta, round-trip. NO son material de credenciales: los tokens de depot
            // se publican abiertos en las luas del vault y los steamids de stats son
            // identificadores públicos. El kernel las aplica; LuaTools las comprende.
            ["addtoken"] = LuaFunctionState.Executable,
            ["setstat"] = LuaFunctionState.Executable,
            ["seteticketurl"] = LuaFunctionState.Executable,

            // Reconocidas en parser, se muestran restringidas; aplicación bloqueada
            // tras la puerta LT-UNLOCK-016 — material de autenticación de cuentas.
            ["setappticket"] = LuaFunctionState.EditableRestricted,
            ["seteticket"] = LuaFunctionState.EditableRestricted,
            ["setlegacycdkey"] = LuaFunctionState.EditableRestricted,

            // Obsoleta upstream (BST README: ya no soportada) — se conserva, no se aplica.
            ["pinapp"] = LuaFunctionState.ConservedRestricted,
        };

    /// <summary>State of one function name, or <see cref="LuaFunctionState.Unknown"/>.</summary>
    public static LuaFunctionState StateOf(string functionName) =>
        States.TryGetValue(functionName, out var s) ? s : LuaFunctionState.Unknown;

    /// <summary>True when the call may produce system effects — currently none beyond the
    /// executable pair; kept as the single choke-point the LT-UNLOCK-016 gate will flip.</summary>
    public static bool MayApply(string functionName) =>
        StateOf(functionName) == LuaFunctionState.Executable;

    /// <summary>Every tracked function and its state, for the editor's compatibility report.</summary>
    public static IReadOnlyDictionary<string, LuaFunctionState> All => States;
}
