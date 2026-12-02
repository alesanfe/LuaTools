namespace LuaTools.Domain.AppInfo;

/// <summary>Thrown when an ACF/text-VDF file isn't a format we understand (truncated, unbalanced,
/// or a numeric field holding non-numeric data). Never reaches disk silently — the caller decides.</summary>
public class AcfFormatException(string message) : Exception(message);
