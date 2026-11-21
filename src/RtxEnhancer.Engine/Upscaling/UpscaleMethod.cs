namespace RtxEnhancer.Engine;

/// How frames are enlarged. Vsr is the native core (NVIDIA VSR); Generative is the ONNX model in GenerativeUpscaler.
public enum UpscaleMethod { Vsr = 0, Generative = 1 }
