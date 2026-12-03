using LuaTools.Domain.Lua;

namespace LuaTools.Domain.Tickets;

/// <summary>
/// LT-UNLOCK-003: safe inspection — builds metadata-only <see cref="TicketRecord"/>s from the
/// restricted calls a lua already declares. Reads, never modifies; surfaces hashes, shapes and
/// linkage to apps/depots; flags duplicates by hash. Values themselves never appear here, so
/// nothing sensitive can leak into UI, logs, clipboard or diagnostics.
/// </summary>
public static class TicketInspector
{
    /// <summary>Inspect the restricted calls of one parsed lua, from <paramref name="origin"/>.</summary>
    public static IReadOnlyList<TicketRecord> Inspect(LuaContents lua, string origin)
    {
        var records = new List<TicketRecord>();
        foreach (var call in lua.Restricted)
        {
            var mechanism = call.Function switch
            {
                "setappticket" => TicketMechanism.SteamOwnership,
                "seteticket" => TicketMechanism.Encrypted,
                "setlegacycdkey" => TicketMechanism.LegacyCdKey,
                _ => TicketMechanism.Unknown,
            };
            if (mechanism == TicketMechanism.Unknown || call.ArgsSha256 is null)
                continue; // not ticket material — nothing to inspect

            records.Add(new TicketRecord
            {
                Mechanism = mechanism,
                AppId = call.AppId,
                DepotId = null,
                Origin = $"{origin}:{call.Line}",
                FormatVersion = null, // hex-in-lua carries no version marker — never guessed
                PayloadSha256 = call.ArgsSha256,
                PayloadBytes = call.SecretChars,
            });
        }
        return records;
    }

    /// <summary>Hashes appearing more than once across the set — duplicate detection (003).</summary>
    public static IReadOnlySet<string> FindDuplicates(IEnumerable<TicketRecord> records) =>
        records.GroupBy(r => r.PayloadSha256)
               .Where(g => g.Count() > 1)
               .Select(g => g.Key)
               .ToHashSet();
}
