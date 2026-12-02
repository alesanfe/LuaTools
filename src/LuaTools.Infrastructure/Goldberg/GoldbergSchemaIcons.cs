using LuaTools.Application.Abstractions;

namespace LuaTools.Infrastructure.Goldberg;

/// <summary>
/// Best-effort staging of achievement icon images: downloads each planned
/// <c>url → filename</c> into a caller-owned directory. Every failure mode — HTTP error,
/// timeout, DNS, cancellation of a single image — skips that file; the writer then emits
/// an empty icon field for it. Icons are cosmetic: a missing one must never fail an apply.
/// </summary>
internal static class GoldbergSchemaIcons
{
    private const int MaxParallel = 8;

    /// <summary>Download every <paramref name="urlToFile"/> entry missing from
    /// <paramref name="destDir"/>. Already-present files are skipped, so re-staging the
    /// same directory is cheap. Partial downloads land in <c>{file}.part</c> and only move
    /// into place on success — a torn file can never be mistaken for a good icon.</summary>
    public static async Task StageAsync(IReadOnlyDictionary<string, string> urlToFile,
        string destDir, HttpClient http, IFileSystem fs, CancellationToken ct = default)
    {
        if (urlToFile.Count == 0) return;
        fs.CreateDirectory(destDir);

        using var gate = new SemaphoreSlim(MaxParallel);
        var jobs = urlToFile.Select(async kv =>
        {
            string dest = Path.Combine(destDir, kv.Value);
            if (fs.FileExists(dest)) return;
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                string tmp = dest + ".part";
                try
                {
                    using var res = await http.GetAsync(kv.Key,
                        HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    if (!res.IsSuccessStatusCode) return;
                    using var src = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    using (var dst = fs.CreateFile(tmp))
                        await src.CopyToAsync(dst, 81920, ct).ConfigureAwait(false);
                    fs.MoveFile(tmp, dest, overwrite: true);
                }
                finally
                {
                    try { if (fs.FileExists(tmp)) fs.DeleteFile(tmp); } catch { /* best effort */ }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { /* icon optional — skip it */ }
            finally { gate.Release(); }
        });
        await Task.WhenAll(jobs).ConfigureAwait(false);
    }
}
