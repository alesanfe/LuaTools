using System.Globalization;

namespace LuaTools.Presentation.Services;

/// <summary>LT-UI-002: one retained notification (toasts vanish after ~3s — these persist).</summary>
public sealed record AppNotification(string Title, string Message, bool IsError, DateTimeOffset At)
{
    public string WhenLabel => At.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);
}
