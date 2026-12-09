namespace LuaTools.Infrastructure.GameData;

/// <summary>Wire format between the app and its <c>--stats-helper</c> process (one JSON line each way).</summary>
internal sealed record StatsHelperRequest(Dictionary<string, bool> Achievements, Dictionary<string, double> Stats);
