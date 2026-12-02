namespace LuaTools.Domain.Depots;

/// <summary>The chain's merged answer: first-writer-wins keys plus provenance — which source
/// supplied what, so "where did this key come from" is an auditable fact, not a guess.</summary>
public sealed record DepotKeyResult(
    IReadOnlyDictionary<long, string> Keys,
    IReadOnlyList<DepotKeySourceNote> Sources)
{
    /// <summary>Provider ids that actually contributed at least one key, in priority order.</summary>
    public IEnumerable<string> ContributingSources =>
        Sources.Where(s => s.KeyCount > 0).Select(s => s.ProviderId);
}
