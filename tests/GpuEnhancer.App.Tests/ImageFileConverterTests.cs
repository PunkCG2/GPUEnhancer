using System.Globalization;
using System.Windows.Media.Imaging;
using GpuEnhancer.App;
using Xunit;

namespace GpuEnhancer.App.Tests;

// The picture converter of the Edit tab: a file that has not been written since is not decoded again.
public sealed class ImageFileConverterTests
{
    // A 1 x 1 transparent PNG.
    private const string OnePixelPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==";

    private static string NewFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "GpuEnhancerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static object? Decode(ImageFileConverter converter, string path) =>
        converter.Convert(path, typeof(BitmapSource), null, CultureInfo.InvariantCulture);

    [Fact]
    public void Same_path_not_written_since_returns_the_same_bitmap()
    {
        string folder = NewFolder();
        try
        {
            string path = Path.Combine(folder, "frame.png");
            File.WriteAllBytes(path, Convert.FromBase64String(OnePixelPng));

            StaHost.Run(() =>
            {
                var converter = new ImageFileConverter();

                object? first = Decode(converter, path);
                object? second = Decode(converter, path);

                Assert.IsType<BitmapImage>(first);
                Assert.Same(first, second);
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void File_written_again_gives_a_new_bitmap()
    {
        string folder = NewFolder();
        try
        {
            string path = Path.Combine(folder, "frame.png");
            File.WriteAllBytes(path, Convert.FromBase64String(OnePixelPng));

            StaHost.Run(() =>
            {
                var converter = new ImageFileConverter();
                object? first = Decode(converter, path);

                File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddMinutes(1));
                object? second = Decode(converter, path);

                Assert.NotSame(first, second);
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // A frame that is still being written, or damaged on disk, has no picture: it must not throw out of Convert.
    [Fact]
    public void Zero_length_png_gives_null()
    {
        string folder = NewFolder();
        try
        {
            string path = Path.Combine(folder, "frame.png");
            File.WriteAllBytes(path, Array.Empty<byte>());

            StaHost.Run(() =>
            {
                var converter = new ImageFileConverter();

                Assert.Null(Decode(converter, path));
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Garbage_png_gives_null()
    {
        string folder = NewFolder();
        try
        {
            string path = Path.Combine(folder, "frame.png");
            File.WriteAllBytes(path, System.Text.Encoding.ASCII.GetBytes("this is not a picture"));

            StaHost.Run(() =>
            {
                var converter = new ImageFileConverter();

                Assert.Null(Decode(converter, path));
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Missing_file_gives_null()
    {
        StaHost.Run(() =>
        {
            var converter = new ImageFileConverter();

            Assert.Null(Decode(converter, @"C:\no\such\frame.png"));
        });
    }
}
