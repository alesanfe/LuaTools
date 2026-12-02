using System.Text.Json.Serialization;

namespace LuaTools.Domain;


public sealed class GithubAsset
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("browser_download_url")] public string DownloadUrl { get; set; } = "";
    [JsonPropertyName("digest")] public string? Digest { get; set; } // "sha256:<hex>"

    /// <summary>Asset size in bytes. Lets a tool download report real byte counts instead of a bare
    /// fraction, since GithubProxy.DownloadAsync only reports 0..1.</summary>
    [JsonPropertyName("size")] public long Size { get; set; }
}
