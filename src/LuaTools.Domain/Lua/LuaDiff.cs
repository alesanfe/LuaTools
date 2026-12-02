using System.IO;
using System.Text.RegularExpressions;

namespace LuaTools.Domain.Lua;


/// <summary>Difference between an old and new lua: ids the new one adds and ids it removes.</summary>
public record LuaDiff(IReadOnlyList<LuaEntry> Added, IReadOnlyList<LuaEntry> Removed)
{
    public bool HasChanges => Added.Count > 0 || Removed.Count > 0;
}
