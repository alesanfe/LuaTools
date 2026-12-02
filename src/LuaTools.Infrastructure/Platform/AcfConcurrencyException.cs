using System.IO;

namespace LuaTools.Infrastructure.Platform;

/// <summary>Thrown when the file changed between our read and our write — Steam rewrote it under
/// us. The safe response is to re-read and retry, which is exactly what the caller should do.</summary>
public sealed class AcfConcurrencyException(string path)
    : IOException($"\"{path}\" was modified by another process during the update");
