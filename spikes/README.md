# Spikes

The spikes are throwaway prototypes and benchmarks from development: risk checks and measurements. They are not part of the product build and are not maintained.

- They may have hard-coded local paths (`E:\IA\...`). Change them before you run a script on another machine.
- The C++ and C# spikes need the NVIDIA SDKs in `third_party/`.
- Their results and conclusions are in `docs/`. See [Findings from spikes](../docs/README.md#findings-from-spikes).

| Folder | Purpose |
|---|---|
| `c_decode` | NVDEC decode without the CUDA Toolkit: timing and the copy paths to host and to Direct3D 11 |
| `c_e2e` | Full GPU path: decode, NV12 to RGBA shader, VSR and NVENC; timing and GPU load |
| `c_encode` | NVENC from Direct3D 11 textures: pixel formats, color tags and PSNR checks |
| `export` | Quality table per codec (`-cq`) and export speed and size through the console |
| `ffpipe` | ffmpeg pipe round trip with `hevc_nvenc`: first pipeline check (M0) |
| `fruc` | Does NVIDIA FRUC run on this Direct3D 11 device; timing and output sizes |
| `fruc_frac` | FRUC variant that makes the output frame at a fractional time (`FRUC_FRAC`, default 0.5) |
| `fruc_multi` | FRUC behaviour questions Q1 to Q6: handles, timing, memory, multiple calls |
| `hdr` | RTX Video HDR (TrueHDR) outside a player, alone and with VSR |
| `limpieza` | Washed-out look of the generative model: weight mix of two models, safe reader for `.pth` files, fidelity against an original |
| `ngx_init` | Where the NGX start-up time goes, and whether it can be shorter |
| `opt2` | Second optimization pass: generative model variants, cost of VSR plus generative, stage timing, app start and batch benchmarks |
| `presets` | Speed of each option, for the quality presets (`bench.py`) |
| `sr_onnx` | Generative super-resolution model (realesr-general-x4v3, ONNX) on one picture |
| `vsr_png` | RTX VSR on one frame, over a matrix of inputs, factors and quality levels |

Outputs usually go to `spikes/out/`. That folder is not in git.
