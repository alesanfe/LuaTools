namespace LuaTools.Domain.AppInfo;

/// <summary>LT-ACF-004: the kind of external change a manifest scan observed.</summary>
public enum ManifestChangeKind
{
    /// <summary>A manifest appeared — Steam installed (or moved in) an app.</summary>
    Added,

    /// <summary>A manifest vanished — the app was uninstalled or the library detached.</summary>
    Removed,

    /// <summary>buildid changed — Steam delivered an update.</summary>
    BuildUpdated,

    /// <summary>installdir changed — the folder under steamapps\common was renamed/moved.</summary>
    InstallDirMoved,

    /// <summary>InstalledDepots gained/lost depots or a depot's manifest gid changed.</summary>
    DepotsChanged,

    /// <summary>StateFlags changed — install/update/verify state transition.</summary>
    StateChanged,
}
