namespace RtxEnhancer.Engine;

/// How frames are enlarged. Vsr is the native core (NVIDIA VSR); Generative is the ONNX model in GenerativeUpscaler.
public enum UpscaleMethod { Vsr = 0, Generative = 1 }

public static class UpscaleMethods
{
    /// The order of upscaling and frame interpolation that suits a method, for a job that does both.
    /// VSR is cheap and interpolation on small frames is cheaper: interpolate first. The generative model costs far
    /// more per frame than the interpolation does, so it must only see the source frames: upscale first. Measured
    /// on 720x1280 at 2x to 60 fps: 43.6 s interpolating first, 24.4 s upscaling first.
    public static FrameOrder DefaultOrder(UpscaleMethod method) =>
        method == UpscaleMethod.Generative ? FrameOrder.UpscaleFirst : FrameOrder.InterpolateFirst;
}
