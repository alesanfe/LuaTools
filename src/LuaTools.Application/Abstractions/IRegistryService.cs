using Microsoft.Win32;

namespace LuaTools.Application.Abstractions;

/// <summary>
/// PORT-001: seam over the Windows Registry. Services that detect Steam (and anything else
/// future) depend on this instead of <see cref="RegistryKey.OpenBaseKey"/> so tests can feed
/// canned values and a non-Windows port has exactly one file to reimplement. Writes are
/// limited to <c>HKCU\Software\Classes</c>-style keys owned by the app (protocol registration).
/// </summary>
public interface IRegistryService
{
    /// <summary>Read a string-ish value, or null when the key/value is absent or unreadable.
    /// Never throws — callers treat null as "not present".</summary>
    string? ReadValue(RegistryHive hive, RegistryView view, string subKey, string valueName);

    /// <summary>Create-or-update a string value. Never throws — callers treat registry writes
    /// as best-effort (protocol registration degrades to "URL scheme not registered").</summary>
    void SetValue(RegistryHive hive, RegistryView view, string subKey, string valueName, string value);

    /// <summary>Delete a value if present. Never throws — same best-effort contract as SetValue.</summary>
    void DeleteValue(RegistryHive hive, RegistryView view, string subKey, string valueName);
}
