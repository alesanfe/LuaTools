namespace LuaTools.Domain.AppInfo;

/// <summary>One entry inside a <see cref="TextVdf"/>: either a leaf string or a nested table.
/// <see cref="Text"/> is settable — the appmanifest model edits leaf values in place; tables are
/// only ever navigated or rebuilt via <see cref="TextVdf.EnsureTable"/>.</summary>
public sealed class TextVdfEntry
{
    private TextVdfEntry(string name, string? text, TextVdf? table)
    {
        Name = name;
        Text = text;
        Table = table;
    }

    public string Name { get; }
    public string? Text { get; set; }
    public TextVdf? Table { get; }
    public bool IsTable => Table is not null;

    public static TextVdfEntry Leaf(string name, string text) => new(name, text, null);
    public static TextVdfEntry Node(string name, TextVdf table) => new(name, null, table);
}
