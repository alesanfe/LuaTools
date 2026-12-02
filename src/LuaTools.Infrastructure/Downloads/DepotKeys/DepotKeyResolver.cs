using LuaTools.Domain.Depots;
using Microsoft.Extensions.Logging;

namespace LuaTools.Infrastructure.Downloads.DepotKeys;

/// <summary>
/// The LT-KEYS-002 chain: every registered <see cref="IDepotKeyProvider"/> in
/// <see cref="IDepotKeyProvider.Priority"/> order, first value wins per depot id. The merged map
/// is what the downloader needs; the <see cref="DepotKeySourceNote"/> list is the audit trail
/// (counts and statuses only — never key material).
/// </summary>
public sealed class DepotKeyResolver(
    IEnumerable<IDepotKeyProvider> providers,
    ILogger<DepotKeyResolver>? log = null)
{
    public DepotKeyResult Resolve(long appId)
    {
        var keys = new Dictionary<long, string>();
        var notes = new List<DepotKeySourceNote>();

        foreach (var provider in providers.OrderBy(p => p.Priority))
        {
            DepotKeyResolution res;
            try { res = provider.Resolve(appId); }
            catch (Exception ex)
            {
                // A provider that breaks its no-throw contract becomes an Unavailable note,
                // not a failed download.
                res = DepotKeyResolution.Empty(DepotKeySourceStatus.Unavailable,
                    $"provider threw {ex.GetType().Name}");
            }

            int contributed = 0;
            foreach (var (depotId, key) in res.Keys)
            {
                if (keys.ContainsKey(depotId)) continue; // earlier priority already owns it
                keys[depotId] = key;
                contributed++;
            }
            notes.Add(new DepotKeySourceNote(provider.Id, res.Status, contributed, res.Diagnostic));

            log?.LogDebug("depot keys {Provider}: {Status}, {Count} contributed{Note}",
                provider.Id, res.Status, contributed,
                res.Diagnostic is { } d ? $" ({d})" : "");
        }

        return new DepotKeyResult(keys, notes);
    }
}
