using System.IO;
using System.Text.Json;

namespace LuaTools.Domain.AppInfo;


/// <summary>One game's launch-option edit, plus the snapshot needed to undo it.</summary>
public sealed class LaunchOptionEdit
{
    public int AppId { get; set; }

    /// <summary>appinfo's changeNumber when the snapshot was taken. If Steam later ships a different
    /// one, the app has been updated and the snapshot is re-based rather than trusted.</summary>
    public uint ChangeNumber { get; set; }

    /// <summary>The app's launch entries BEFORE we touched them. A whole snapshot, not a diff. A diff
    /// against a file Steam rewrites at will is worthless.</summary>
    public IReadOnlyList<LaunchOption> Original { get; set; } = [];

    /// <summary>What the entries should look like.</summary>
    public IReadOnlyList<LaunchOption> Desired { get; set; } = [];

    public DateTime SavedAt { get; set; } = DateTime.UtcNow;
}
