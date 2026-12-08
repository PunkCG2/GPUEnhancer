using RtxEnhancer.App.Logic;
using Xunit;

namespace RtxEnhancer.App.Logic.Tests;

public sealed class FrucDllsTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void None_present_reports_both()
    {
        Assert.Equal(["NvOFFRUC.dll", "cudart64_110.dll"], FrucDlls.Missing(_temp.Root));
    }

    [Fact]
    public void Only_first_present_reports_second()
    {
        File.WriteAllText(_temp.File("NvOFFRUC.dll"), "");

        Assert.Equal(["cudart64_110.dll"], FrucDlls.Missing(_temp.Root));
    }

    [Fact]
    public void All_present_reports_none()
    {
        File.WriteAllText(_temp.File("NvOFFRUC.dll"), "");
        File.WriteAllText(_temp.File("cudart64_110.dll"), "");

        Assert.Empty(FrucDlls.Missing(_temp.Root));
    }
}
