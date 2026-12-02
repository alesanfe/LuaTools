using System.IO;
using System.Text;

namespace LuaTools.Domain.AppInfo;


/// <summary>
/// A binary-VDF object: an ORDERED LIST of properties, deliberately not a dictionary.
///
/// <para>
/// The format permits the SAME KEY TWICE inside one object. 15 of the 176,869 apps in a real
/// appinfo.vdf do it (app 46830 lists <c>/silent</c> twice). A dictionary silently collapses those,
/// which shortens the re-serialized blob and corrupts the file. Order also has to be preserved exactly,
/// since the bytes are hashed.
/// </para>
/// </summary>
public sealed class VdfTable
{
    public IList<VdfProperty> Items { get; } = [];

    public VdfProperty? Find(string name) =>
        Items.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    public VdfTable? GetTable(string name) => Find(name)?.AsTable();

    public string? GetText(string name) => Find(name)?.AsText();

    /// <summary>Get a child table, creating it if absent (used when building new launch entries).</summary>
    public VdfTable EnsureTable(string name)
    {
        if (GetTable(name) is { } existing) return existing;
        var table = new VdfTable();
        Items.Add(VdfProperty.Table(name, table));
        return table;
    }

    /// <summary>Set a string value, or remove the key entirely when <paramref name="value"/> is empty.
    /// Real launch entries omit unused optionals rather than storing <c>""</c>.</summary>
    public void SetText(string name, string? value)
    {
        if (string.IsNullOrEmpty(value)) { Remove(name); return; }
        if (Find(name) is { } existing) existing.Value = Encoding.UTF8.GetBytes(value);
        else Items.Add(VdfProperty.Text(name, value));
    }

    public void Remove(string name)
    {
        for (int i = Items.Count - 1; i >= 0; i--)
            if (string.Equals(Items[i].Name, name, StringComparison.OrdinalIgnoreCase))
                Items.RemoveAt(i);
    }

    /// <summary>Deep copy. Used to snapshot a launch table before it's edited.</summary>
    public VdfTable Clone()
    {
        var copy = new VdfTable();
        foreach (var p in Items)
        {
            object value = p.Value switch
            {
                VdfTable t => t.Clone(),
                byte[] b => b.ToArray(),
                var v => v,
            };
            copy.Items.Add(new VdfProperty(p.Name, p.Type, value));
        }
        return copy;
    }
}
