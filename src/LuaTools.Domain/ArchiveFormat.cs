namespace LuaTools.Domain;

/// <summary>Archive container formats <see cref="LuaTools.Infrastructure.FileSystem.SafeExtractor"/>
/// knows how to read. Detection is by content (magic bytes), never by extension alone.</summary>
public enum ArchiveFormat
{
    /// <summary>PKWARE zip — .zip.</summary>
    Zip,

    /// <summary>7-Zip — .7z.</summary>
    SevenZip,
}
