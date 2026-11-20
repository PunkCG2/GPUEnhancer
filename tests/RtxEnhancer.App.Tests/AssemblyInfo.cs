using Xunit;

// The GPU tests share one native core and start the application: one test at a time in this assembly.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
