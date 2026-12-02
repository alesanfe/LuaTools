namespace LuaTools.Application.Abstractions;


/// <summary>No-op tray for hosts with no notification area (tests, CLI, silent services).</summary>
public sealed class NullTrayService : ITrayService
{
    public static readonly NullTrayService Instance = new();

    public void Restore() { }
    public void ShowIcon() { }
    public void Notify(string message, bool error) { }
}
