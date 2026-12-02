using System.Text.Json.Serialization;

namespace LuaTools.Domain;


/// <summary>Per-source UI metadata, mirroring src/lib/source-meta.ts on the website.</summary>
public static class SourceMeta
{
    public record Meta(string? DisplayName = null, string? DiscordUrl = null, bool RequiresUserKey = false);

    public static IReadOnlyDictionary<string, Meta> All { get; } = new Dictionary<string, Meta>()
    {
        ["Ryuu"] = new(DiscordUrl: "https://discord.gg/manifests"),
        ["TwentyTwo Cloud"] = new(DiscordUrl: "https://discord.gg/RrukXPyv5b"),
        ["Sushi"] = new(DiscordUrl: "https://discord.gg/hMdv5dQhcN"),
        ["Skyflare"] = new(DiscordUrl: "https://discord.gg/luatools"),
        ["Sadie (Morrenus)"] = new(DisplayName: "Sadie (Hubcap)", DiscordUrl: "https://discord.gg/hubcapsmanifest", RequiresUserKey: true),
        ["ManiLuaHub"] = new(DisplayName: "ManiLuaHub (open registry)"),
        ["SteamTools"] = new(DisplayName: "steamtools.games (open registry)"),

        // UX-001: provenance of a LuaVault apply — local, hash-verified storage, not a remote source.
        ["luavault"] = new(DisplayName: "LuaVault"),

        // PLG-001: plugin lifecycle events (install/update/uninstall) recorded on the shared
        // history feed — provenance "Plugin", not a content source.
        ["plugin"] = new(DisplayName: "Plugin"),

        // The permanent local-folder provider (DataDir\sources\local\{appid}\) — files the user
        // dropped in themselves. Reserving the name means no pack can shadow it.
        ["local-files"] = new(DisplayName: "Local folder"),
    };

    public static Meta Get(string name) => All.TryGetValue(name, out var m) ? m : new Meta();
}
