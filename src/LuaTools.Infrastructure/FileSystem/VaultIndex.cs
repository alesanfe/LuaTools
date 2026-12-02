using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuaTools.Infrastructure.FileSystem;


/// <summary>On-disk shape of a game's index.json.</summary>
internal class VaultIndex
{
    /// <summary>ARCH-005: contract version of index.json. A reader that finds a HIGHER number than
    /// <see cref="CurrentSchemaVersion"/> must not touch the file — a newer app owns its fields.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>Written on every save; absent in files written before ARCH-005 (= v1-compatible).</summary>
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public long AppId { get; set; }
    public List<LuaVariant> Variants { get; set; } = [];

    /// <summary>
    /// The variant the live lua was last based on, recorded the moment an edit made it diverge. This is
    /// what an in-place Save overwrites. Persisted (not just held in memory), so closing the page, or the
    /// app. Doesn't turn "Save" into "Save as new" behind the user's back. Null when the live lua
    /// matches a stored variant, i.e. there's nothing pending.
    /// </summary>
    public string? EditBaseHash { get; set; }

    /// <summary>REL-005: bumped on every save — a reader can detect "index changed" without
    /// comparing the whole document.</summary>
    public int Revision { get; set; }

    /// <summary>RES-004/UX-001: base64 Ed25519 over the index serialized with this field cleared.
    /// Absent in files written before signing existed — readers accept unsigned during the
    /// transition and reject a signature that doesn't verify.</summary>
    public string? Signature { get; set; }
}
