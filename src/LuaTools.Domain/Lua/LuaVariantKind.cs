using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuaTools.Domain.Lua;


/// <summary>How a stored lua came to be. Stored VALUES are English keys used in switch/equality.
/// Never localize them (the display label is localized separately).</summary>
public static class LuaVariantKind
{
    /// <summary>A plain &lt;appid&gt;.lua with no build identity (what everyone had before builds existed).</summary>
    public const string Default = "default";
    /// <summary>Came from a &lt;appid&gt;_&lt;buildid&gt;.lua. Pinned to one Steam build.</summary>
    public const string Build = "build";
    /// <summary>Hand-edited / saved by the user from the Builds page editor.</summary>
    public const string Preset = "preset";
}
