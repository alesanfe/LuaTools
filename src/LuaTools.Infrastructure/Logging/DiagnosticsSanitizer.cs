using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Network;
using LuaTools.Infrastructure.Platform;
using LuaTools.Infrastructure.Caching;
using LuaTools.Infrastructure.Configuration;
using LuaTools.Domain.Depots;

namespace LuaTools.Infrastructure.Logging;


/// <summary>
/// Removes anything identifying or secret before it reaches a diagnostic artifact:
/// user profile paths → <c>%USERPROFILE%</c>, absolute paths reduced to tails when they
/// contain the username, plus everything <see cref="LogRedactor"/> strips.
/// </summary>
public static class DiagnosticsSanitizer
{
    public static string Scrub(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile))
            text = text.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        // Any other place the username shows up (non-profile paths, UNC, temp…).
        if (!string.IsNullOrEmpty(Environment.UserName))
            text = text.Replace(Environment.UserName, "<user>", StringComparison.OrdinalIgnoreCase);
        return LogRedactor.Scrub(text);
    }
}
