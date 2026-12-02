namespace LuaTools.Domain;

/// <summary>Event args carrying a Steam appid (install notifications, vault changes).</summary>
public sealed class AppIdEventArgs : EventArgs
{
    public AppIdEventArgs(long appId) => AppId = appId;

    public long AppId { get; }
}
