using System.Globalization;
using LuaTools.Application.Abstractions;
using LuaTools.Domain;

namespace LuaTools.Presentation.Services.Platform;

/// <summary>
/// <see cref="IAppStrings"/> over <see cref="Resources.Strings"/>: resolves the template from the
/// satellite resource for the current UI culture. Missing keys degrade to the key name rather than
/// throwing — a localization gap should never take down the operation that surfaced the message.
/// </summary>
public sealed class ResourcesAppStrings : IAppStrings
{
    /// <summary>Shared instance for the GUI-side static wrappers (display helpers).</summary>
    public static readonly ResourcesAppStrings Instance = new();

    public string Get(StringKey key) => Resources.Strings.Get(key.ToString());

    public string Format(StringKey key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);
}
