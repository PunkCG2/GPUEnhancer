namespace GpuEnhancer.App.Logic;

// The NVIDIA Optical Flow FRUC libraries that 60/120 fps needs. The package does not include them (NVIDIA's licence
// does not allow it): the user copies them from the Optical Flow SDK next to the application.
public static class FrucDlls
{
    public static IReadOnlyList<string> Names { get; } = ["NvOFFRUC.dll", "cudart64_110.dll"];

    // The names of the libraries missing from the folder, in the order of Names; empty when all are there.
    public static IReadOnlyList<string> Missing(string folder) =>
        Names.Where(name => !File.Exists(Path.Combine(folder, name))).ToArray();
}
