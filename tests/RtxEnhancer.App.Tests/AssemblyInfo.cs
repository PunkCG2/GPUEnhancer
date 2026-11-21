using Xunit;
using Xunit.Abstractions;

// The GPU tests share one native core and start the application: one test at a time in this assembly.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
// The classes that use the real GPU service run before the ones that open WPF windows (see GpuFirstOrderer).
[assembly: TestCollectionOrderer("RtxEnhancer.App.Tests.GpuFirstOrderer", "RtxEnhancer.App.Tests")]

namespace RtxEnhancer.App.Tests;

// Runs the classes that create VSR on the real GPU first. xunit picks the class order at random, and when a class
// that opens WPF windows in this test process ran first, every later VSR creation failed with NGX 0xBAD0000B
// (measured: 100 % in that order, 0 % in the other). The cause is not known. The running application also opens its
// window before creating VSR and does not fail, so this is a property of the test process, not of the program.
public sealed class GpuFirstOrderer : ITestCollectionOrderer
{
    private static readonly string[] GpuClasses = [nameof(EnhancerServiceTests), nameof(SelfTestEndToEndTests)];

    public IEnumerable<ITestCollection> OrderTestCollections(IEnumerable<ITestCollection> testCollections) =>
        testCollections
            .OrderBy(c => GpuClasses.Any(name => c.DisplayName.EndsWith("." + name, StringComparison.Ordinal)) ? 0 : 1)
            .ThenBy(c => c.DisplayName, StringComparer.Ordinal);
}
