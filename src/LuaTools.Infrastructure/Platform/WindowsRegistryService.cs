using Microsoft.Win32;
using LuaTools.Application.Abstractions;

namespace LuaTools.Infrastructure.Platform;

/// <summary>The real implementation: thin, best-effort writes only under the app's own keys.</summary>
public sealed class WindowsRegistryService : IRegistryService
{
    public static readonly WindowsRegistryService Instance = new();

    public string? ReadValue(RegistryHive hive, RegistryView view, string subKey, string valueName)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var key = baseKey.OpenSubKey(subKey);
            return key?.GetValue(valueName) as string;
        }
        catch { return null; }
    }

    public void SetValue(RegistryHive hive, RegistryView view, string subKey, string valueName, string value)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var key = baseKey.CreateSubKey(subKey);
            key?.SetValue(valueName, value);
        }
        catch { /* registry write is best-effort in a non-admin context */ }
    }

    public void DeleteValue(RegistryHive hive, RegistryView view, string subKey, string valueName)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var key = baseKey.OpenSubKey(subKey, writable: true);
            key?.DeleteValue(valueName, throwOnMissingValue: false);
        }
        catch { /* value may already be gone */ }
    }
}
