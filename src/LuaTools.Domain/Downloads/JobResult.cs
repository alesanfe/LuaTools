namespace LuaTools.Domain.Downloads;


/// <summary>Outcome of a job's install phase.</summary>
/// <param name="Message">User-facing result text, already localized by the factory.</param>
public sealed record JobResult(bool Ok, string? Message, string? InstalledPath = null);
