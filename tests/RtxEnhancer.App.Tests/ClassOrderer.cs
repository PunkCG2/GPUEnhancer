using Xunit;
using Xunit.Abstractions;

namespace RtxEnhancer.App.Tests;

// xunit picks the class order at random. Here it is fixed, so a failure that depends on the order shows on every run
// instead of on some. The window classes run before the GPU classes (RTXENH_TEST_GPU_FIRST=1 reverses it): that order used to
// break every VSR creation (the window tests started the whole program in this process; see
// LayoutPlacementTests.Hosting_the_resources_does_not_start_the_program), so it is the default.
public sealed class ClassOrderer : ITestCollectionOrderer
{
    private static readonly string[] GpuClasses = [nameof(EnhancerServiceTests), nameof(SelfTestEndToEndTests)];

    private static readonly bool GpuFirst = Environment.GetEnvironmentVariable("RTXENH_TEST_GPU_FIRST") == "1";

    public IEnumerable<ITestCollection> OrderTestCollections(IEnumerable<ITestCollection> testCollections) =>
        testCollections
            .OrderBy(c => GpuClasses.Any(name => c.DisplayName.EndsWith("." + name, StringComparison.Ordinal)) == GpuFirst ? 0 : 1)
            .ThenBy(c => c.DisplayName, StringComparer.Ordinal);
}
