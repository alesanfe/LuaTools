using System.IO;
using System.Text;

namespace LuaTools.Domain.AppInfo;


/// <summary>
/// One key/value pair. <see cref="Value"/> is a <see cref="VdfTable"/> for <see cref="VdfType.Table"/>,
/// a <c>byte[]</c> for strings (see <see cref="VdfTable"/> for why), and a boxed primitive otherwise.
/// </summary>
public sealed class VdfProperty(string name, VdfType type, object value)
{
    public string Name { get; set; } = name;
    public VdfType Type { get; } = type;
    public object Value { get; set; } = value;

    public VdfTable? AsTable() => Value as VdfTable;

    /// <summary>Decode a string value for display. Lossy for the rare non-UTF-8 blob, which is exactly
    /// why the raw bytes are what's stored, so an untouched value still writes back unchanged.</summary>
    public string AsText() => Value is byte[] b ? Encoding.UTF8.GetString(b) : Value?.ToString() ?? "";

    public static VdfProperty Text(string name, string value) =>
        new(name, VdfType.String, Encoding.UTF8.GetBytes(value));

    public static VdfProperty Table(string name, VdfTable value) => new(name, VdfType.Table, value);
}
