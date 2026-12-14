using LuaTools.Application.Abstractions;
using LuaTools.Presentation.Services;
using Xunit;

namespace LuaTools.Tests;

public class ToastServiceTests
{
    [Fact]
    public void Show_BeforePresenterAttach_IsANoOp()
    {
        var toast = new ToastService(new InlineUiMarshaller());

        var ex = Record.Exception(() => toast.Show("title", "message"));

        Assert.Null(ex);
    }
}
