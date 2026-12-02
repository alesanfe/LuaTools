using System.Text;

namespace LuaTools.Domain.AppInfo;

/// <summary>
/// A text-VDF (Valve KeyValues) object: an ORDERED LIST of entries, deliberately not a dictionary —
/// the same contract <see cref="VdfTable"/> gives the binary format. appmanifest_*.acf, config.vdf
/// and libraryfolders.vdf all share this syntax: <c>"key" "value"</c> pairs and <c>"key" { … }</c>
/// nested tables, <c>//</c> line comments, <c>\\</c>/<c>\"</c> escapes.
///
/// Duplicate keys are preserved verbatim (the format permits them), unknown subtrees ride along
/// untouched, and serialization emits Steam's canonical layout so a no-change round-trip rewrites
/// semantically identical content — the property <see cref="AppManifestStore"/> relies on to detect
/// "nothing to do" without writing.
/// </summary>
public sealed class TextVdf
{
    public IList<TextVdfEntry> Items { get; } = [];

    /// <summary>First entry with this name, case-insensitive (ACF keys are conventionally lowercase
    /// but Steam has shipped mixed case). Names keep their original casing on write.</summary>
    public TextVdfEntry? Find(string name) =>
        Items.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    public string? GetText(string name) => Find(name) is { IsTable: false } e ? e.Text : null;

    public TextVdf? GetTable(string name) => Find(name) is { IsTable: true } e ? e.Table : null;

    /// <summary>Get a child table, creating it if absent.</summary>
    public TextVdf EnsureTable(string name)
    {
        if (GetTable(name) is { } existing) return existing;
        var table = new TextVdf();
        Items.Add(TextVdfEntry.Node(name, table));
        return table;
    }

    /// <summary>Set a leaf value, or remove the key when <paramref name="value"/> is empty —
    /// ACF omits unused optionals rather than storing <c>""</c>.</summary>
    public void SetText(string name, string? value)
    {
        if (string.IsNullOrEmpty(value)) { Remove(name); return; }
        if (Find(name) is { IsTable: false } existing) existing.Text = value;
        else Items.Add(TextVdfEntry.Leaf(name, value));
    }

    public void Remove(string name)
    {
        for (int i = Items.Count - 1; i >= 0; i--)
            if (string.Equals(Items[i].Name, name, StringComparison.OrdinalIgnoreCase))
                Items.RemoveAt(i);
    }

    /// <summary>Deep copy — snapshot before mutation so the live tree is never half-edited.</summary>
    public TextVdf Clone()
    {
        var copy = new TextVdf();
        foreach (var e in Items)
            copy.Items.Add(e.IsTable
                ? TextVdfEntry.Node(e.Name, e.Table!.Clone())
                : TextVdfEntry.Leaf(e.Name, e.Text!));
        return copy;
    }

    /// <summary>Deep semantic equality: ordered entries, names OrdinalIgnoreCase, values Ordinal.
    /// What a round-trip must preserve — comments and whitespace are lexical, not semantic.</summary>
    public bool SemanticsEqual(TextVdf? other)
    {
        if (other is null || other.Items.Count != Items.Count) return false;
        for (int i = 0; i < Items.Count; i++)
        {
            var a = Items[i]; var b = other.Items[i];
            if (!string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase)) return false;
            if (a.IsTable != b.IsTable) return false;
            if (a.IsTable ? !a.Table!.SemanticsEqual(b.Table)
                          : !string.Equals(a.Text, b.Text, StringComparison.Ordinal)) return false;
        }
        return true;
    }

    /// <summary>Leaf paths whose value changed between two trees — the preview a write reports.
    /// Aligns by name (LCS-lite) so a key removed or inserted mid-list doesn't misreport every
    /// following entry as changed.</summary>
    public static IReadOnlyList<string> Diff(TextVdf before, TextVdf after, string prefix = "")
    {
        var changes = new List<string>();
        int i = 0, j = 0;
        while (i < before.Items.Count || j < after.Items.Count)
        {
            var a = i < before.Items.Count ? before.Items[i] : null;
            var b = j < after.Items.Count ? after.Items[j] : null;
            if (a is null) { changes.Add($"+ {prefix}{b!.Name}"); j++; continue; }
            if (b is null) { changes.Add($"- {prefix}{a.Name}"); i++; continue; }
            if (!string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase))
            {
                int aLater = FindAhead(after, a.Name, j);
                int bLater = FindAhead(before, b.Name, i);
                if (aLater < 0) { changes.Add($"- {prefix}{a.Name}"); i++; continue; }
                if (bLater < 0) { changes.Add($"+ {prefix}{b.Name}"); j++; continue; }
                if (aLater - j <= bLater - i) { changes.Add($"+ {prefix}{b.Name}"); j++; }
                else { changes.Add($"- {prefix}{a.Name}"); i++; }
                continue;
            }
            string path = prefix + b.Name;
            if (a.IsTable && b.IsTable) changes.AddRange(Diff(a.Table!, b.Table!, path + "."));
            else if (a.IsTable != b.IsTable
                     || !string.Equals(a.Text, b.Text, StringComparison.Ordinal))
                changes.Add($"~ {path}");
            i++; j++;
        }
        return changes;

        static int FindAhead(TextVdf t, string name, int from)
        {
            for (int k = from; k < t.Items.Count; k++)
                if (string.Equals(t.Items[k].Name, name, StringComparison.OrdinalIgnoreCase)) return k;
            return -1;
        }
    }

    // ── Serialization ────────────────────────────────────────────────

    /// <summary>Steam's canonical text layout: tab indentation, key/value separated by two tabs.
    /// Not byte-identical to the source (comments/blank lines are lexical), but semantically equal.</summary>
    public void Write(StringBuilder sb, int depth = 0)
    {
        string indent = new('\t', depth);
        foreach (var e in Items)
        {
            if (e.IsTable)
            {
                sb.Append(indent).Append('"').Append(Escape(e.Name)).Append('"').Append('\n');
                sb.Append(indent).Append('{').Append('\n');
                e.Table!.Write(sb, depth + 1);
                sb.Append(indent).Append('}').Append('\n');
            }
            else
            {
                sb.Append(indent).Append('"').Append(Escape(e.Name)).Append('"')
                  .Append("\t\t\"").Append(Escape(e.Text ?? "")).Append('"').Append('\n');
            }
        }
    }

    public string Write() { var sb = new StringBuilder(); Write(sb); return sb.ToString(); }

    // ── Parsing ──────────────────────────────────────────────────────

    /// <summary>Parse a whole document into a synthetic root table (the file's single top-level
    /// object like "AppState" becomes one entry inside it). Throws <see cref="AcfFormatException"/>
    /// on truncated input, unbalanced braces or an unterminated string.</summary>
    public static TextVdf Parse(string content)
    {
        var p = new Parser(content);
        var root = new TextVdf();
        while (p.Next() is { } key)
        {
            p.SkipTrivia();
            if (p.ReadBrace())
            {
                var node = new TextVdf();
                p.ReadObject(node);
                root.Items.Add(TextVdfEntry.Node(key, node));
            }
            else
            {
                root.Items.Add(TextVdfEntry.Leaf(key, p.ReadToken() ?? ""));
            }
        }
        return root;
    }

    private static string Escape(string s)
    {
        if (!s.Contains('\\') && !s.Contains('"')) return s;
        return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }

    private sealed class Parser(string text)
    {
        private int _pos;

        public void SkipTrivia()
        {
            while (_pos < text.Length)
            {
                char c = text[_pos];
                if (char.IsWhiteSpace(c)) { _pos++; continue; }
                if (c == '/' && _pos + 1 < text.Length && text[_pos + 1] == '/')
                {
                    while (_pos < text.Length && text[_pos] != '\n') _pos++;
                    continue;
                }
                break;
            }
        }

        /// <summary>Consume an opening brace; returns false when the next token is not '{'.</summary>
        public bool ReadBrace()
        {
            SkipTrivia();
            if (_pos < text.Length && text[_pos] == '{') { _pos++; return true; }
            return false;
        }

        /// <summary>Next key token, or null at EOF. The caller decides whether a value or a table
        /// follows (VDF is context-free here: "key" "value" | "key" { }).</summary>
        public string? Next()
        {
            SkipTrivia();
            if (_pos >= text.Length) return null;
            if (text[_pos] == '}')
                throw new AcfFormatException($"unexpected '}}' at offset {_pos}");
            return ReadToken();
        }

        /// <summary>Quoted string or bare token. Bare tokens are leniently accepted — KeyValues
        /// permits them even though Valve's own files always quote.</summary>
        public string? ReadToken()
        {
            SkipTrivia();
            if (_pos >= text.Length || text[_pos] == '}' || text[_pos] == '{') return null;
            if (text[_pos] == '"') return ReadQuoted();
            int start = _pos;
            while (_pos < text.Length && !char.IsWhiteSpace(text[_pos])
                   && text[_pos] != '{' && text[_pos] != '}') _pos++;
            return text[start.._pos];
        }

        private string ReadQuoted()
        {
            _pos++; // opening quote
            var sb = new StringBuilder();
            while (_pos < text.Length)
            {
                char c = text[_pos++];
                if (c == '"') return sb.ToString();
                if (c == '\\' && _pos < text.Length)
                {
                    char e = text[_pos++];
                    // Only the escapes Steam actually writes are decoded; an unknown \x round-trips
                    // verbatim so a foreign-escape file never degrades on re-save.
                    sb.Append(e is '\\' or '"' ? e.ToString() : "\\" + e);
                }
                else sb.Append(c);
            }
            throw new AcfFormatException("unterminated string (truncated file?)");
        }

        /// <summary>Read entries until the closing '}' consumed by this call.</summary>
        public void ReadObject(TextVdf node)
        {
            while (true)
            {
                SkipTrivia();
                if (_pos >= text.Length)
                    throw new AcfFormatException("unbalanced braces — file ends inside an object");
                if (text[_pos] == '}') { _pos++; return; }
                string key = ReadToken()
                    ?? throw new AcfFormatException($"expected key at offset {_pos}");
                SkipTrivia();
                if (ReadBrace())
                {
                    var child = new TextVdf();
                    ReadObject(child);
                    node.Items.Add(TextVdfEntry.Node(key, child));
                }
                else
                {
                    node.Items.Add(TextVdfEntry.Leaf(key, ReadToken() ?? ""));
                }
            }
        }
    }
}


