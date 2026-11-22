namespace RtxEnhancer.Engine;

/// Crop rectangle in displayed pixels. All four values are even.
public sealed record CropRect(int X, int Y, int Width, int Height);

/// A section of the source file played slower. Start and End are source-file time; Factor is 2 or 4.
public sealed record SlowSection(TimeSpan Start, TimeSpan End, int Factor);

/// How the audio of a slow section is handled.
public enum SlowAudio { Silence, Stretch }
