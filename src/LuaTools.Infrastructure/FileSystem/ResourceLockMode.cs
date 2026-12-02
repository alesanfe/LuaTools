namespace LuaTools.Infrastructure.FileSystem;

/// <summary>How <see cref="ResourceLockService"/> holds a resource: many concurrent shared readers,
/// or a single exclusive writer.</summary>
public enum ResourceLockMode { Shared, Exclusive }
