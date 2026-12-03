namespace LuaTools.Infrastructure.Platform;

/// <summary>Which Linux Steam installation a candidate path represents.</summary>
public enum LinuxSteamFlavor
{
    /// <summary>Native package install — <c>$XDG_DATA_HOME/Steam</c> or the <c>~/.steam</c> symlinks.</summary>
    Native,

    /// <summary>Flatpak sandbox — lives under <c>~/.var/app/com.valvesoftware.Steam</c>, and every file
    /// write targeting it must go through the sandboxed path, never the native one.</summary>
    Flatpak,

    /// <summary>User-configured path in settings — wins over every autodetected candidate.</summary>
    Manual,
}
