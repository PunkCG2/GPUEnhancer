namespace RtxEnhancer.App.Controls;

// Icons of the window, as characters of the Segoe Fluent Icons font (Segoe MDL2 Assets on older systems).
// They live here, not in the XAML: an icon is not a text to translate, and the XAML holds no literal text.
// Written as code points, so that the source shows which icon each one is.
public static class Glyphs
{
    public static readonly string Add = char.ConvertFromUtf32(0xE710);
    public static readonly string Remove = char.ConvertFromUtf32(0xE738);
    public static readonly string RemoveFinished = char.ConvertFromUtf32(0xEA99);   // broom
    public static readonly string RemoveAll = char.ConvertFromUtf32(0xE74D);        // bin
    public static readonly string Play = char.ConvertFromUtf32(0xE768);
    public static readonly string Pause = char.ConvertFromUtf32(0xE769);
    public static readonly string Warning = char.ConvertFromUtf32(0xE7BA);      // warning triangle
    public static readonly string Info = char.ConvertFromUtf32(0xE946);         // info circle
}
