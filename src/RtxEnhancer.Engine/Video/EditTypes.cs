namespace RtxEnhancer.Engine;

/// Crop rectangle in displayed pixels. All four values are even.
public sealed record CropRect(int X, int Y, int Width, int Height);

/// Who makes the extra frames of a slow section: the FRUC interpolator (Fruc, the default) or ffmpeg's minterpolate on
/// the CPU, done by the decoder (Ffmpeg).
public enum SlowFrames { Fruc, Ffmpeg }

/// A section of the source file played slower. Start and End are source-file time; Factor is 2 or 4.
public sealed record SlowSection(TimeSpan Start, TimeSpan End, int Factor, SlowFrames Frames = SlowFrames.Fruc);

/// How the audio of a slow section is handled: silence, the tape-style pitch drop, or time stretching (rubberband).
public enum SlowAudio { Silence, Pitch, Stretch }
