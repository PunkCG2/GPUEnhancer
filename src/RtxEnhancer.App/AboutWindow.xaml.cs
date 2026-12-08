using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using RtxEnhancer.App.Localization;

namespace RtxEnhancer.App;

// The About window: the program, its version, the licences and the NVIDIA terms. The licence files sit one folder
// above the executable in the portable package.
public partial class AboutWindow : Window
{
    private static readonly string LicensesPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "LICENCIAS.txt"));
    private static readonly string NvidiaPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "NVIDIA-EULA.txt"));

    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = Loc.Localizer.Format("About_Version", VersionOf(typeof(AboutWindow).Assembly));

        // A button is enabled only when its file is there; a missing file is said in the note.
        bool licensesFound = File.Exists(LicensesPath);
        bool nvidiaFound = File.Exists(NvidiaPath);
        OpenLicensesButton.IsEnabled = licensesFound;
        OpenNvidiaButton.IsEnabled = nvidiaFound;
        FilesMissingText.Visibility = licensesFound && nvidiaFound ? Visibility.Collapsed : Visibility.Visible;
    }

    // The version without the "+commit" suffix the build adds to the informational version.
    private static string VersionOf(Assembly assembly)
    {
        string? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrEmpty(informational))
        {
            return assembly.GetName().Version?.ToString(3) ?? string.Empty;
        }

        int plus = informational.IndexOf('+');
        return plus >= 0 ? informational[..plus] : informational;
    }

    private void OpenLicenses_Click(object sender, RoutedEventArgs e) => OpenFile(LicensesPath);

    private void OpenNvidia_Click(object sender, RoutedEventArgs e) => OpenFile(NvidiaPath);

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    // Opens the file with its associated program. A failure (no program for .txt) is ignored: the window stays usable.
    private static void OpenFile(string path)
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
        }
    }
}
