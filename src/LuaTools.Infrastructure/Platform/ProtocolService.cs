using System.IO;
using Microsoft.Win32;

using System.Globalization;
using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.Logging;
namespace LuaTools.Infrastructure.Platform;

public static class ProtocolService
{
    internal const string ProtocolName = IProtocolRegistrationService.ProtocolName;

    private static readonly string PendingFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LuaToolsGui", "protocol_url.tmp");

    /// <summary>Kept for the caller that only wants side effects without DI (Program.Main runs
    /// before the host exists). New code should inject <see cref="IProtocolRegistrationService"/>.</summary>
    public static void Register() => new WindowsProtocolRegistrationService().Register();

    public static (string? Action, long? AppId, bool Silent) Parse(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return (null, null, false);
        Uri uri;
        try { uri = new Uri(url); }
        catch { return (null, null, false); }

        if (!uri.Scheme.Equals(ProtocolName, StringComparison.OrdinalIgnoreCase))
            return (null, null, false);

        string action = uri.Authority.ToLowerInvariant();
        if (action is not ("game" or "install" or "manage" or "fix"))
            return (null, null, false);

        string id = uri.AbsolutePath.TrimStart('/');

        // luatools://install/silent/<appid> → run the install headless (tray only + a balloon when done).
        bool silent = false;
        if (string.Equals(action, "install") && id.StartsWith("silent/", StringComparison.OrdinalIgnoreCase))
        {
            silent = true;
            id = id["silent/".Length..];
        }

        if (!long.TryParse(id, CultureInfo.InvariantCulture, out long appId)) return (null, null, false);

        return (action, appId, silent);
    }

    public static void WritePending(string url, IFileSystem? fs = null)
    {
        fs ??= PhysicalFileSystem.Instance;
        try
        {
            fs.CreateDirectory(Path.GetDirectoryName(PendingFile)!);
            fs.WriteAllText(PendingFile, url);
        }
        catch (Exception ex)
        {
            // The deep link is dropped if this write fails — the running app never hears
            // about it. Silent would look like "the browser button does nothing".
            PluginLog.Log($"ProtocolService: could not persist pending url: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public static string? TryReadPending(IFileSystem? fs = null)
    {
        fs ??= PhysicalFileSystem.Instance;
        try
        {
            if (fs.FileExists(PendingFile))
            {
                string url = fs.ReadAllText(PendingFile).Trim();
                fs.DeleteFile(PendingFile);
                return string.IsNullOrEmpty(url) ? null : url;
            }
        }
        catch (Exception ex) { PluginLog.Log($"ProtocolService: pending url read failed: {ex.GetType().Name}: {ex.Message}"); }
        return null;
    }
}
