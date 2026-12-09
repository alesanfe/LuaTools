using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace LuaTools.Infrastructure.GameData;

/// <summary>
/// Launches <c>LuaTools.exe --stats-helper &lt;appid&gt;</c> to save through Steam's own stats API.
/// </summary>
/// <remarks>
/// A separate process because SAM.API's <c>Client.Initialize(appId)</c> sets <c>SteamAppId</c> for the
/// whole process and binds it to that one game — SAM itself runs one <c>SAM.Game.exe</c> per game for the
/// same reason. The main app must never be bound to a game, or Steam would show the user playing it for
/// as long as LuaTools is open.
/// </remarks>
public class StatsHelperClient
{
    /// <summary>Long enough for Steam to answer RequestUserStats + StoreStats on a slow connection.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public async Task<StatsSaveResult> SaveAsync(long appId, GameStatsEdit edit, CancellationToken ct = default)
    {
        string? exe = Environment.ProcessPath;
        if (exe is null) return new(StatsSaveOutcome.Failed, "Can't locate LuaTools.exe.");

        var psi = new ProcessStartInfo(exe, $"--stats-helper {appId}")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
            // Not our install folder: a helper that outlived us would otherwise hold it as its working
            // directory and block the auto-updater from replacing it.
#pragma warning disable S5443 // Deliberate: a helper that outlives us must not hold our install folder as its working directory, or the auto-updater can't replace it.
            WorkingDirectory = Path.GetTempPath(),
#pragma warning restore S5443
        };

        try
        {
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("helper didn't start");
            string request = JsonSerializer.Serialize(
                new StatsHelperRequest(
                    new Dictionary<string, bool>(edit.Achievements, StringComparer.Ordinal),
                    new Dictionary<string, double>(edit.Stats, StringComparer.Ordinal)));
            await proc.StandardInput.WriteLineAsync(request).ConfigureAwait(false);
            proc.StandardInput.Close();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);
            string? line;
            try
            {
                line = await proc.StandardOutput.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                await proc.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); }
                catch
                {
                    // Best effort: the process may already be gone; the timeout result below is what matters.
                }
                if (ct.IsCancellationRequested) throw;
                return new(StatsSaveOutcome.LiveRejected, "Steam didn't answer in time.");
            }

            var resp = line is null ? null : JsonSerializer.Deserialize<StatsHelperResponse>(line);
            return resp is { Ok: true }
                ? new(StatsSaveOutcome.SavedLive)
                : new(StatsSaveOutcome.LiveRejected, resp?.Error ?? "No answer from the helper.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new(StatsSaveOutcome.Failed, ex.Message);
        }
    }
}
