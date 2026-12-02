using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace LuaTools.Domain.Manifests;


/// <summary>
/// What a Steam <c>.manifest</c> tells us without contacting Steam: the depot it belongs to, its true
/// uncompressed size, and whether its filenames are encrypted.
/// </summary>
/// <param name="SizeOnDisk">
/// <c>cb_disk_original</c> — the size the depot occupies once installed. This is the authoritative
/// number: app info's size can be absent entirely (a token-gated app returns no depot list at all), and
/// the manifest is already on disk by the time a download is budgeted.
/// </param>
/// <param name="FilenamesEncrypted">
/// Whether the payload's filenames are still encrypted with the depot key. Usually FALSE — Steam stores
/// them decrypted in <c>depotcache</c> — which is exactly why key checking cannot rely on this.
/// </param>
/// <param name="GidManifest">
/// The manifest's own id. Together with <paramref name="DepotId"/> this is the file's self-declared
/// identity, which lets a cached <c>&lt;depot&gt;_&lt;gid&gt;.manifest</c> be checked against its name
/// rather than trusted because it exists.
/// </param>
public readonly record struct ManifestInfo(
    long DepotId, bool FilenamesEncrypted, long SizeOnDisk, ulong GidManifest);
