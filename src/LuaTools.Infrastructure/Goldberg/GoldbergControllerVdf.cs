using System.Text;
using System.Text.Json.Nodes;
using LuaTools.Domain.AppInfo;

namespace LuaTools.Infrastructure.Goldberg;

/// <summary>
/// Converts a Steam Input controller-config VDF (the text KeyValues file a game's
/// <c>steamcontrollerconfigdetails</c> published file serves) into the preset
/// <c>Action=BINDING,BINDING</c> text files the Goldberg emulator reads under
/// <c>steam_settings/controller/</c>.
/// </summary>
/// <remarks>
/// Faithful port of SteamAutoCrack's <c>SaveControllerVdfObj</c>/<c>AddInputBindings</c>:
/// presets named after an action category (or "default") get their
/// <c>group_source_bindings</c> walked; each active group's mode decides whether its inputs
/// contribute digital buttons, triggers or joystick bindings. Groups, actions and presets
/// may repeat in the VDF — the JSON view promotes duplicates to arrays, same as SAC's
/// KVSerializer→JsonObject conversion.
/// </remarks>
internal static class GoldbergControllerVdf
{
    // ── SAC's fixed keymaps: VDF button names → emulator binding tokens ──

    private static readonly Dictionary<string, string> KeymapDigital = new(StringComparer.Ordinal)
    {
        ["button_a"] = "A",
        ["button_b"] = "B",
        ["button_x"] = "X",
        ["button_y"] = "Y",
        ["dpad_north"] = "DUP",
        ["dpad_south"] = "DDOWN",
        ["dpad_east"] = "DRIGHT",
        ["dpad_west"] = "DLEFT",
        ["button_escape"] = "START",
        ["button_menu"] = "BACK",
        ["left_bumper"] = "LBUMPER",
        ["right_bumper"] = "RBUMPER",
        ["button_back_left"] = "Y",
        ["button_back_right"] = "A",
        ["button_back_left_upper"] = "X",
        ["button_back_right_upper"] = "B",
    };

    private static readonly Dictionary<string, string> KeymapLeftJoystick = new(StringComparer.Ordinal)
    {
        ["dpad_north"] = "DLJOYUP",
        ["dpad_south"] = "DLJOYDOWN",
        ["dpad_west"] = "DLJOYLEFT",
        ["dpad_east"] = "DLJOYRIGHT",
        ["click"] = "LSTICK",
    };

    private static readonly Dictionary<string, string> KeymapRightJoystick = new(StringComparer.Ordinal)
    {
        ["dpad_north"] = "DRJOYUP",
        ["dpad_south"] = "DRJOYDOWN",
        ["dpad_west"] = "DRJOYLEFT",
        ["dpad_east"] = "DRJOYRIGHT",
        ["click"] = "RSTICK",
    };

    private static readonly HashSet<string> SupportedKeysDigital =
        new(["switch", "button_diamond", "dpad"], StringComparer.Ordinal);
    private static readonly HashSet<string> SupportedKeysTriggers =
        new(["left_trigger", "right_trigger"], StringComparer.Ordinal);
    private static readonly HashSet<string> SupportedKeysJoystick =
        new(["joystick", "right_joystick", "dpad"], StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<string, string> Empty =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Convert VDF text to preset name → file content (one
    /// <c>Action=B1,B2</c> line per action, bindings sorted for stable output).</summary>
    public static IReadOnlyDictionary<string, string> ConvertPresets(string vdfText)
    {
        var doc = TextVdf.Parse(vdfText);
        var root = Unwrap(doc) is { } con ? ToJson(con) : null;
        if (root is null) return Empty;

        var groupsById = BuildGroupIndex(root);
        var supportedActions = CollectActionCategories(root);
        var presetsBindings = new Dictionary<string, Dictionary<string, SortedSet<string>>>(StringComparer.Ordinal);

        foreach (var presetNode in ToArray(GetPath(root, "preset")))
            ProcessPreset(presetNode, groupsById, supportedActions, presetsBindings);

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (presetName, actions) in presetsBindings)
        {
            var sb = new StringBuilder();
            foreach (var (action, bindings) in actions)
                sb.Append(action).Append('=').Append(string.Join(',', bindings)).Append('\n');
            result[presetName] = sb.ToString();
        }
        return result;
    }

    /// <summary>The document's usable root: the single top-level table when the file wraps
    /// everything in one named block ("controller_mappings"), else the document itself.</summary>
    private static TextVdf? Unwrap(TextVdf doc)
    {
        if (doc.Find("controller_mappings") is { IsTable: true } named) return named.Table;
        return doc.Items.Count == 1 && doc.Items[0].IsTable ? doc.Items[0].Table : doc;
    }

    private static Dictionary<uint, JsonObject> BuildGroupIndex(JsonObject root)
    {
        var map = new Dictionary<uint, JsonObject>();
        foreach (var g in ToArray(GetPath(root, "group")))
        {
            if (g is JsonObject go
                && ToNum(GetPath(go, "id")) is { } id
                && double.IsInteger(id) && id is >= 0 and <= uint.MaxValue)
                map[(uint)id] = go;
        }
        return map;
    }

    /// <summary>Action category names uppercased — a preset must name one of these
    /// (or "default") to produce output.</summary>
    private static HashSet<string> CollectActionCategories(JsonObject root)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in ToArray(GetPath(root, "actions")))
            if (a is JsonObject actionsObj)
                foreach (var kv in actionsObj)
                    set.Add(kv.Key.ToUpperInvariant());
        return set;
    }

    private static void ProcessPreset(
        JsonNode? presetNode,
        IReadOnlyDictionary<uint, JsonObject> groupsById,
        IReadOnlySet<string> supportedActions,
        Dictionary<string, Dictionary<string, SortedSet<string>>> presetsBindings)
    {
        var presetObj = ToObj(presetNode);
        if (presetObj is null) return;

        var presetName = ToStr(GetPath(presetObj, "name"));
        if (presetName.Length == 0) return;
        if (!supportedActions.Contains(presetName.ToUpperInvariant())
            && !string.Equals(presetName, "default", StringComparison.OrdinalIgnoreCase))
            return;

        var bindingsMap = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        if (ToObj(GetPath(presetObj, "group_source_bindings")) is { } gsb)
            foreach (var kv in gsb)
                ProcessSourceBinding(kv, presetName, groupsById, bindingsMap);

        presetsBindings[presetName] = bindingsMap;
    }

    /// <summary>One <c>group_source_bindings</c> entry: "groupId source_state" — only
    /// "… active" entries whose source is a supported device type contribute bindings.</summary>
    private static void ProcessSourceBinding(
        KeyValuePair<string, JsonNode?> kv, string presetName,
        IReadOnlyDictionary<uint, JsonObject> groupsById,
        Dictionary<string, SortedSet<string>> bindingsMap)
    {
        if (!uint.TryParse(kv.Key, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out uint groupNumber)
            || !groupsById.TryGetValue(groupNumber, out var group))
            return;

        var elements = ToStr(kv.Value)
            .Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (elements.Length < 2
            || !string.Equals(elements[1], "active", StringComparison.OrdinalIgnoreCase))
            return;

        var btnName = elements[0].ToLowerInvariant();

        if (SupportedKeysDigital.Contains(btnName))
            AddInputBindings(bindingsMap, group, KeymapDigital);

        if (SupportedKeysTriggers.Contains(btnName))
            ProcessModeGroup(bindingsMap, group, presetName,
                bareBinding: string.Equals(btnName, "left_trigger", StringComparison.Ordinal)
                    ? "LTRIGGER" : "RTRIGGER",
                suffix: "=trigger",
                forcedBinding: string.Equals(btnName, "left_trigger", StringComparison.Ordinal)
                    ? "DLTRIGGER" : "DRTRIGGER",
                requiredMode: "trigger");

        if (SupportedKeysJoystick.Contains(btnName))
            ProcessJoystickSource(bindingsMap, group, presetName, btnName);
    }

    /// <summary>SAC's trigger/joystick_move groups share one shape: "gameactions" adds the
    /// bare (or suffixed) pseudo-binding for the action the preset maps, "inputs" runs the
    /// digital keymap with every button forced to the pseudo-binding.</summary>
    private static void ProcessModeGroup(
        Dictionary<string, SortedSet<string>> bindingsMap, JsonObject group, string presetName,
        string bareBinding, string suffix, string forcedBinding, string requiredMode)
    {
        if (!string.Equals(ToStr(GetPath(group, "mode")), requiredMode, StringComparison.OrdinalIgnoreCase))
            return;
        string suffixed = bareBinding + suffix;
        ForEachGroupProp(group,
            gameActions => AddGameActionBinding(bindingsMap, gameActions, presetName, bareBinding, suffixed),
            () => AddInputBindings(bindingsMap, group, KeymapDigital, forcedBinding));
    }

    private static void ProcessJoystickSource(
        Dictionary<string, SortedSet<string>> bindingsMap, JsonObject group,
        string presetName, string btnName)
    {
        var mode = ToStr(GetPath(group, "mode"));
        if (string.Equals(mode, "joystick_move", StringComparison.OrdinalIgnoreCase))
        {
            var bare = btnName switch
            {
                "joystick" => "LJOY",
                "right_joystick" => "RJOY",
                _ => "DPAD",
            };
            // SAC quirk preserved: any non-"joystick" source forces RSTICK on inputs.
            var forced = string.Equals(btnName, "joystick", StringComparison.Ordinal)
                ? "LSTICK" : "RSTICK";
            ProcessModeGroup(bindingsMap, group, presetName,
                bare, "=joystick_move", forced, "joystick_move");

        }
        else if (string.Equals(mode, "dpad", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(btnName, "joystick", StringComparison.Ordinal))
                AddInputBindings(bindingsMap, group, KeymapLeftJoystick);
            else if (string.Equals(btnName, "right_joystick", StringComparison.Ordinal))
                AddInputBindings(bindingsMap, group, KeymapRightJoystick);
        }
    }

    /// <summary>Iterate a group's "gameactions" and "inputs" properties once — SAC inspects
    /// both inside the same prop loop.</summary>
    private static void ForEachGroupProp(JsonObject group, Action<JsonNode?> onGameActions, Action onInputs)
    {
        foreach (var prop in group)
        {
            if (string.Equals(prop.Key, "gameactions", StringComparison.OrdinalIgnoreCase))
                onGameActions(prop.Value);
            else if (string.Equals(prop.Key, "inputs", StringComparison.OrdinalIgnoreCase))
                onInputs();
        }
    }

    /// <summary>SAC's gameactions rule: the action the preset maps gets the bare binding
    /// unless it (or its suffixed variant) is already present; a fresh action starts with
    /// the suffixed form.</summary>
    private static void AddGameActionBinding(
        Dictionary<string, SortedSet<string>> bindingsMap, JsonNode? gameActionsNode,
        string presetName, string bare, string suffixed)
    {
        var actionName = ToStr(GetPath(gameActionsNode, presetName));
        if (bindingsMap.TryGetValue(actionName, out var set))
        {
            if (!set.Contains(bare) && !set.Contains(suffixed)) set.Add(bare);
        }
        else bindingsMap[actionName] = new SortedSet<string>(StringComparer.Ordinal) { suffixed };
    }

    // ── VDF → JsonObject (SAC's ToJsonObj: duplicate keys promote to arrays) ──

    private static JsonObject? ToJson(TextVdf table)
    {
        var obj = new JsonObject();
        foreach (var e in table.Items)
        {
            JsonNode? value = e.IsTable ? ToJson(e.Table!) : JsonValue.Create(e.Text ?? "");
            if (value is null) continue;
            AddEntry(obj, e.Name, value);
        }
        return obj;
    }

    /// <summary>SAC's promotion rule: first occurrence → value; repeat → JsonArray append.</summary>
    private static void AddEntry(JsonObject parent, string name, JsonNode value)
    {
        if (!parent.TryGetPropertyValue(name, out var existing) || existing is null)
        {
            parent[name] = value;
            return;
        }
        if (existing is JsonArray arr) { arr.Add(value.DeepClone()); return; }
        parent[name] = new JsonArray(existing.DeepClone(), value);
    }

    // ── SAC's JsonNode helpers (GetKeyIgnoreCase was exact-match in practice) ──

    private static JsonObject? ToObj(JsonNode? node) => node as JsonObject;

    private static string ToStr(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    private static double ToNum(JsonNode? node)
    {
        if (node is JsonValue v)
        {
            if (v.TryGetValue<string>(out var s)
                && double.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out var d)
                && !double.IsNaN(d)) return d;
            if (v.TryGetValue<double>(out var n)) return n;
            if (v.TryGetValue<bool>(out var b)) return b ? 1 : 0;
        }
        return 0;
    }

    private static JsonArray ToArray(JsonNode? node) => node switch
    {
        JsonArray a => a,
        null => [],
        _ => [node.DeepClone()],
    };

    /// <summary>Case-sensitive path navigation — SAC's GetKeyIgnoreCase uppercases for the
    /// lookup but then demands an exact-case hit, so the net contract is ordinal keys.</summary>
    private static JsonNode? GetPath(JsonNode? node, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (node is not JsonObject obj) return null;
            node = obj[key];
        }
        return node;
    }

    /// <summary>SAC's AddInputBindings: walk inputs → button → activators → press types →
    /// bindings → "binding" strings; each "game_action cat action" / "xinput_button action"
    /// maps the button to an emulator token via <paramref name="keymap"/> (or the forced
    /// binding for trigger/stick pseudo-buttons).</summary>
    private static void AddInputBindings(
        Dictionary<string, SortedSet<string>> bindings,
        JsonObject group,
        IReadOnlyDictionary<string, string> keymap,
        string? forcedBtnMapping = null)
    {
        foreach (var inputObj in ToArray(GetPath(group, "inputs")))
        {
            var input = ToObj(inputObj);
            if (input is null) continue;
            foreach (var btnKv in input)
            {
                var btnName = btnKv.Key;
                foreach (var btnObjNode in ToArray(btnKv.Value))
                {
                    var btnObj = ToObj(btnObjNode);
                    if (btnObj is null) continue;
                    foreach (var activatorKv in btnObj)
                    {
                        foreach (var actObjNode in ToArray(activatorKv.Value))
                        {
                            var actObj = ToObj(actObjNode);
                            if (actObj is null) continue;
                            foreach (var pressKv in actObj)
                            {
                                foreach (var pressObjNode in ToArray(pressKv.Value))
                                {
                                    var pressObj = ToObj(pressObjNode);
                                    if (pressObj is null) continue;
                                    foreach (var propsKv in pressObj)
                                    {
                                        foreach (var propsObjNode in ToArray(propsKv.Value))
                                        {
                                            var propsObj = ToObj(propsObjNode);
                                            if (propsObj is null) continue;
                                            foreach (var bindingKv in propsObj)
                                            {
                                                if (!string.Equals(bindingKv.Key, "binding", StringComparison.OrdinalIgnoreCase))
                                                    continue;
                                                AddBindingStrings(bindings, btnName, keymap, forcedBtnMapping, bindingKv.Value);
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    private static void AddBindingStrings(
        Dictionary<string, SortedSet<string>> bindings,
        string btnName,
        IReadOnlyDictionary<string, string> keymap,
        string? forcedBtnMapping,
        JsonNode? bindingValue)
    {
        foreach (var raw in ToArray(bindingValue))
        {
            var str = ToStr(raw);
            if (str.Length == 0) continue;
            var parts = str.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length <= 1) continue;

            string? actionName = null;
            if (string.Equals(parts[0], "game_action", StringComparison.OrdinalIgnoreCase) && parts.Length >= 3)
                actionName = parts[2];
            else if (string.Equals(parts[0], "xinput_button", StringComparison.OrdinalIgnoreCase) && parts.Length >= 2)
                actionName = parts[1];
            if (actionName is null) continue;
            if (actionName.EndsWith(',')) actionName = actionName[..^1];

            string? btnBinding;
            if (forcedBtnMapping is null)
            {
                if (!keymap.TryGetValue(btnName.ToLowerInvariant(), out btnBinding)) continue;
            }
            else btnBinding = forcedBtnMapping;

            if (!bindings.TryGetValue(actionName, out var set))
                bindings[actionName] = set = new SortedSet<string>(StringComparer.Ordinal);
            set.Add(btnBinding);
        }
    }
}
