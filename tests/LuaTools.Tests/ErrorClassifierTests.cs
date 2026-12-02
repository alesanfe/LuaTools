using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using LuaTools.Presentation.Errors;
using Xunit;

namespace LuaTools.Tests;

/// <summary>UX-ERR-001: exception → AppErrorKind taxonomy drives which localized
/// message and recovery action a failure gets.</summary>
public class ErrorClassifierTests
{
    [Theory]
    [InlineData(typeof(HttpRequestException), AppErrorKind.Network)]
    [InlineData(typeof(SocketException), AppErrorKind.Network)]
    [InlineData(typeof(TimeoutException), AppErrorKind.Network)]
    [InlineData(typeof(OperationCanceledException), AppErrorKind.Cancelled)]
    [InlineData(typeof(TaskCanceledException), AppErrorKind.Cancelled)]
    [InlineData(typeof(UnauthorizedAccessException), AppErrorKind.Io)]
    [InlineData(typeof(IOException), AppErrorKind.Io)]
    [InlineData(typeof(FormatException), AppErrorKind.Validation)]
    [InlineData(typeof(InvalidOperationException), AppErrorKind.Unknown)]
    public void Classify_Maps_Known_Types(Type type, AppErrorKind expected)
    {
        var ex = (Exception)Activator.CreateInstance(type)!;
        Assert.Equal(expected, ErrorClassifier.Classify(ex));
    }

    [Fact]
    public void Classify_Unwraps_AggregateException()
    {
        var agg = new AggregateException(new HttpRequestException("dns"));
        Assert.Equal(AppErrorKind.Network, ErrorClassifier.Classify(agg));
    }

    [Fact]
    public void Classify_Unwraps_InnerException()
    {
        var ex = new InvalidOperationException("outer", new SocketException());
        Assert.Equal(AppErrorKind.Network, ErrorClassifier.Classify(ex));
    }

    [Fact]
    public void Detail_Carries_Type_And_Stack_For_Support()
    {
        var ex = new InvalidOperationException("boom");
        var detail = ErrorClassifier.Detail(ex);
        Assert.Contains(nameof(InvalidOperationException), detail);
        Assert.Contains("boom", detail);
    }
}
