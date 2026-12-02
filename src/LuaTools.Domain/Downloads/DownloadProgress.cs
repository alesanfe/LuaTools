using System.Runtime.InteropServices;

namespace LuaTools.Domain.Downloads;

/// <summary>
/// Byte-level progress from a streaming download. <see cref="TotalBytes"/> is null when the response
/// carried no Content-Length (chunked), in which case the UI shows an indeterminate bar.
/// </summary>
/// <remarks>
/// This replaces the old <c>IProgress&lt;double?&gt;</c> contract for manifest/Denuvo downloads. The
/// byte counts were always available inside the copy loop; they were folded into a fraction and thrown
/// away, which made size/speed/ETA impossible to show. Out-of-scope downloads (everything routed through
/// <see cref="GithubProxy"/>: updates, unlocker, plugin, Steamless, CloudRedirect) still use the old
/// fraction shape.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct DownloadProgress(long BytesRead, long? TotalBytes)
{
    /// <summary>0..1 completion, or null when the total length is unknown.</summary>
    public double? Fraction => TotalBytes is > 0 ? (double)BytesRead / TotalBytes.Value : null;
}

