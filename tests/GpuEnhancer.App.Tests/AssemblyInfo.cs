using Xunit;

// The GPU tests share one native core and start the application: one test at a time in this assembly.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
// The class order is fixed (see ClassOrderer).
[assembly: TestCollectionOrderer("GpuEnhancer.App.Tests.ClassOrderer", "GpuEnhancer.App.Tests")]
