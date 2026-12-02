using System.IO;
using System.Text.RegularExpressions;

namespace LuaTools.Domain.Lua;


/// <summary>
/// One depot/app entry declared in a lua file via addappid / setManifestid.
/// <para>
/// <paramref name="ManifestId"/> is an ACTIVE version pin. <paramref name="CommentedManifestId"/> is a
/// pin that exists in the file but is commented out, which is the normal state after an install with
/// the "Auto Update Apps" setting on (see <see cref="LuaInstaller"/>). The two must stay distinct: a
/// commented pin means "Steam keeps this updated", not "pinned to this manifest".
/// </para>
/// </summary>
/// <param name="Key">
/// The depot decryption key from <c>addappid(id, 1, "key")</c>, or null for a bare <c>addappid(id)</c>
/// (a DLC entitlement rather than a content depot). Carried, not just counted, because the depot
/// downloader needs the actual key bytes to decrypt CDN chunks.
/// </param>
public record LuaEntry(long Id, string? Key, string? ManifestId, string? CommentedManifestId, string? Comment)
{
    /// <summary>True when this entry carries a decryption key, i.e. it's a content depot.</summary>
    public bool HasKey => Key is not null;

    /// <summary>
    /// Size on disk from <c>setManifestid(id, "gid", size)</c>'s third argument, or null when the line
    /// omits it. The only size available for a depot Steam's app info does not list.
    /// </summary>
    public long? SizeOnDisk { get; init; }
}
