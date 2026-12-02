using System.Runtime.InteropServices;

namespace LuaTools.Domain.Downloads;


/// <summary>
/// A minimal <see cref="IProgress{T}"/> that invokes its callback synchronously on the reporting thread.
/// </summary>
/// <remarks>
/// Deliberately NOT <see cref="Progress{T}"/>: that type captures the creating SynchronizationContext and
/// posts every single report to it. A download reports once per 80 KB chunk, so a 2 GB file would post
/// ~25,000 messages to the WPF dispatcher and flood the UI thread. The queue does its own time-throttled
/// marshalling instead, so reports must stay on the calling thread and be cheap.
/// </remarks>
public sealed class ProgressRelay<T>(Action<T> onReport) : IProgress<T>
{
    public void Report(T value) => onReport(value);
}
