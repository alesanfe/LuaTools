using System.Text.Json.Serialization;

namespace LuaTools.Domain;

// ── lua.tools API DTOs ──────────────────────────────────────────────

public class SteamSearchResult
{
    public long AppId { get; set; }
    public string Name { get; set; } = "";
    public string? Icon { get; set; }

    /// <summary>ADD-003: the query term the UI highlights inside <see cref="Name"/>. Set when the
    /// row is produced; unset/unknown renders the name plain (no false highlight).</summary>
    public string? HighlightTerm { get; set; }

    public string NamePrefix => Split().Prefix;
    public string NameMatch => Split().Match;
    public string NameSuffix => Split().Suffix;

    private (string Prefix, string Match, string Suffix) Split()
    {
        var term = HighlightTerm;
        if (string.IsNullOrEmpty(term)) return (Name, "", "");
        int i = Name.IndexOf(term, StringComparison.OrdinalIgnoreCase);
        return i < 0
            ? (Name, "", "")
            : (Name[..i], Name.Substring(i, term.Length), Name[(i + term.Length)..]);
    }
}

// ── Supabase auth DTOs ──────────────────────────────────────────────

