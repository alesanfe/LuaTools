using System.Text;

namespace LuaTools.Infrastructure.Platform;

/// <summary>
/// Linux depot-key sync: merges decryption keys collected from imported lua files into Steam's
/// <c>config/config.vdf</c> depots block. Pure text transformation — the caller owns all IO
/// (read file, refuse while Steam runs, byte-preserving timestamped backup, atomic write-replace),
/// which keeps the whole matrix testable on any OS and the type inside the platform-neutral target.
/// </summary>
/// <remarks>
/// Semantics ported from nicetrykiddo/LuaToolsLinux (MIT) DepotKeySync — see
/// adr/ADR-0018-incorporacion-ports-linux.md. Invariants worth the bytes they cost:
/// Latin1 round-trip (config.vdf is byte-oriented; UTF-8 re-encoding would corrupt non-ASCII
/// personas), the file's own newline convention is detected and reused, a conflicting existing
/// key aborts the WHOLE merge (partial writes leave the client in a state neither side intended),
/// and the tokenizer tracks brace depth with positions so the insertion lands exactly before the
/// depots block's closing brace.
/// </remarks>
public static class LinuxDepotKeySync
{
    /// <summary>Hard size cap copied from the reference implementation — a config.vdf beyond this
    /// is either corrupt or hostile, and parsing it is not worth the memory.</summary>
    public const int MaxConfigBytes = 16 * 1024 * 1024;

    private sealed record Token(string Value, int Begin, bool Brace);

    /// <summary>Computes the merge. <paramref name="configVdf"/> must be the Latin1-decoded file
    /// content; <paramref name="keys"/> maps depot id (decimal string) → 64-char hex key.</summary>
    public static DepotKeySyncPlan Plan(string configVdf, IReadOnlyDictionary<string, string> keys)
    {
        var section = FindBlock(configVdf, "depots");
        if (section is null)
            return new(0, 0, "The depots block was not found in config.vdf; no changes made.", null);

        var existing = ReadExistingKeys(configVdf, section.Value);
        int already = 0;
        var missing = new List<KeyValuePair<string, string>>();
        foreach (var (id, key) in keys)
        {
            if (!existing.TryGetValue(id, out var present)) missing.Add(new(id, key));
            else if (string.Equals(present, key, StringComparison.OrdinalIgnoreCase)) already++;
            else return new(0, already, "An existing key conflicts for depot " + id + "; nothing changed.", null);
        }
        if (missing.Count == 0) return new(0, already, null, null);

        string newline = configVdf.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var inserted = new StringBuilder();
        foreach (var (id, key) in missing)
        {
            inserted.Append(newline).Append("\t\t\"").Append(id).Append('"').Append(newline)
                .Append("\t\t{").Append(newline)
                .Append("\t\t\t\"DecryptionKey\"\t\"").Append(key).Append('"').Append(newline)
                .Append("\t\t}");
        }
        inserted.Append(newline);

        // Insertion lands immediately before the depots block's closing brace.
        var modified = configVdf.Insert(section.Value.Close, inserted.ToString());
        return new(missing.Count, already, null, modified);
    }

    /// <summary>Extracts depot→DecryptionKey pairs already inside the depots block, using the same
    /// token stream — positions are relative to the full text, values come decoded.</summary>
    private static Dictionary<string, string> ReadExistingKeys(string text, (int Start, int Close) block)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var tokens = Tokens(text).Where(t => t.Begin >= block.Start && t.Begin <= block.Close).ToArray();
        for (int i = 0; i + 3 < tokens.Length; i++)
        {
            // pattern: "<id>" { "DecryptionKey" "<hex>" — flat inside the depots block
            if (tokens[i].Brace || !tokens[i + 1].Value.Equals("{", StringComparison.Ordinal)) continue;
            if (!tokens[i + 2].Value.Equals("DecryptionKey", StringComparison.OrdinalIgnoreCase)) continue;
            if (!tokens[i].Brace && tokens[i].Value.All(char.IsDigit))
                result.TryAdd(tokens[i].Value, tokens[i + 3].Value);
        }
        return result;
    }

    private static (int Start, int Close)? FindBlock(string text, string name)
    {
        var tokens = Tokens(text).ToArray();
        for (int i = 0; i + 1 < tokens.Length; i++)
        {
            if (tokens[i].Brace || !tokens[i + 1].Value.Equals("{", StringComparison.Ordinal) ||
                !tokens[i].Value.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            int depth = 1;
            for (int j = i + 2; j < tokens.Length; j++)
            {
                if (tokens[j].Value.Equals("{", StringComparison.Ordinal)) depth++;
                if (tokens[j].Value.Equals("}", StringComparison.Ordinal)) depth--;
                if (depth == 0) return (tokens[i].Begin, tokens[j].Begin);
            }
            throw new InvalidDataException("Unclosed VDF block.");
        }
        return null;
    }

    private static IEnumerable<Token> Tokens(string input)
    {
        for (int i = 0; i < input.Length;)
        {
            if (char.IsWhiteSpace(input[i])) { i++; continue; }
            if (input[i] == '/' && i + 1 < input.Length && input[i + 1] == '/')
            {
                while (i < input.Length && input[i] != '\n') i++;
                continue;
            }
            int start = i;
            if (input[i] is '{' or '}')
            {
                yield return new(input[i].ToString(), i++, true);
                continue;
            }
            if (input[i] == '"')
            {
                i++;
                var decoded = new StringBuilder();
                bool complete = false;
                while (i < input.Length)
                {
                    char c = input[i++];
                    if (c == '"') { complete = true; break; }
                    if (c == '\\' && i < input.Length && input[i] is '\\' or '"') c = input[i++];
                    decoded.Append(c);
                }
                if (!complete) throw new InvalidDataException("Unterminated VDF string.");
                yield return new(decoded.ToString(), start, false);
                continue;
            }
            while (i < input.Length && !char.IsWhiteSpace(input[i]) && input[i] is not ('{' or '}')) i++;
            yield return new(input[start..i], start, false);
        }
    }
}
