using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace RtxEnhancer.App;

// True shows the element, false hides it. ConverterParameter "invert" reverses the rule.
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool on = value is true;
        if (parameter is string text && text == "invert")
        {
            on = !on;
        }
        return on ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

// Visible when the text is not empty.
public sealed class TextToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string text && text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

// Visible when the value is not null. ConverterParameter "invert" shows it when the value is null.
public sealed class NotNullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool present = value is not null && value != DependencyProperty.UnsetValue;
        if (parameter is string text && text == "invert")
        {
            present = !present;
        }
        return present ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

// Visible when the enum value's name is one of the comma-separated names in the parameter ("Done,Failed").
public sealed class EnumListToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not Enum || parameter is not string names)
        {
            return Visibility.Collapsed;
        }
        string name = value.ToString() ?? string.Empty;
        bool listed = names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Contains(name, StringComparer.Ordinal);
        return listed ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

// The crop frame of the view model (X, Y, W, H) and the rectangle of the crop overlay, both ways.
public sealed class CropRectConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is ValueTuple<int, int, int, int> frame
            ? new Int32Rect(frame.Item1, frame.Item2, frame.Item3, frame.Item4)
            : Int32Rect.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Int32Rect rect
            ? (object)(rect.X, rect.Y, rect.Width, rect.Height)
            : (object)(0, 0, 0, 0);
}

// The picture of a file, read in full at once: the file is not kept open, so it can be written again. Null when
// there is no such file. The last picture is kept: the same path, not written since, gives the same bitmap, so a
// binding that is evaluated again does not decode the file again. Caller: the UI thread.
public sealed class ImageFileConverter : IValueConverter
{
    private string? _lastPath;
    private DateTime _lastWriteUtc;
    private BitmapImage? _lastImage;

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string path || !File.Exists(path))
        {
            return null;
        }

        try
        {
            DateTime writeUtc = File.GetLastWriteTimeUtc(path);
            if (_lastImage is not null && string.Equals(path, _lastPath, StringComparison.OrdinalIgnoreCase)
                && writeUtc == _lastWriteUtc)
            {
                return _lastImage;
            }

            using var stream = File.OpenRead(path);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            _lastPath = path;
            _lastWriteUtc = writeUtc;
            _lastImage = image;
            return image;
        }
        catch (IOException)
        {
            // Being written or removed: no picture for now.
            return null;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
