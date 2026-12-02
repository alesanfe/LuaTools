namespace LuaTools.Application.Abstractions;

/// <summary>Atomic file replacement: write to a temp file in the same directory, flush,
/// then swap in place — either the old content or the new exists at the destination, never
/// a truncated mix. The Windows implementation lives in Infrastructure.</summary>
public interface IAtomicFileWriter
{
    /// <summary>Write <paramref name="content"/> to <paramref name="destination"/> atomically.</summary>
    Task WriteAsync(string destination, Stream content, CancellationToken cancellationToken = default);

    /// <summary>Write <paramref name="content"/> (text, UTF-8 no BOM) atomically.</summary>
    Task WriteTextAsync(string destination, string content, CancellationToken cancellationToken = default);

    /// <summary>Write <paramref name="content"/> atomically.</summary>
    Task WriteBytesAsync(string destination, byte[] content, CancellationToken cancellationToken = default);
}
