using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace RtxEnhancer.App.Controls;

// The one way a picture file becomes a bitmap in the UI. The file is read in full and not kept open, so it can be
// written again. Null when the file cannot be read or decoded (missing, empty, damaged, or a format without a decoder
// installed): a picture that cannot be shown must not close the program. Call from the UI thread or from a task.
internal static class ImageLoader
{
    internal static BitmapSource? Load(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or UnauthorizedAccessException
                                       or ArgumentException or UriFormatException or FileFormatException
                                       or COMException or InvalidOperationException)
        {
            return null;
        }
    }
}
