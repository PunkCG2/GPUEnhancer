# Documents index

Start with [PROJECT.md](PROJECT.md). It is the full project document, in English: what GPU Enhancer does, how it is built, what was measured, and what is still open. The other documents in this folder are working documents. They were written in Spanish during development, and they record decisions, measurements and milestone close-outs. The product was called RTX Enhancer until version 1.0.1. These documents were updated to the new name in version 1.1.0.

## Milestone reports

| Milestone | Report | Topic |
|---|---|---|
| M0 | [m0-conclusiones.md](m0-conclusiones.md) | Risk spikes: VSR, FRUC and FRUC resolution limits on the RTX 5070 Ti |
| M1 | [m1-cierre.md](m1-cierre.md) | Core with VSR, engine, and console tool for images |
| M2 | [m2-cierre.md](m2-cierre.md) | Video upscaling through ffmpeg pipes and GPU color conversion |
| M3 | [m3-cierre.md](m3-cierre.md) | Video at 60 and 120 fps with NVIDIA FRUC frame interpolation |
| M4 | [m4-cierre.md](m4-cierre.md) | WPF window: first complete MVP |
| M5 | [m5-cierre.md](m5-cierre.md) | File queue with per-file settings and adaptive layout |
| M6 | [m6-cierre.md](m6-cierre.md) | FRUC fast start and single-lane interpolation |
| M7 | [m7-cierre.md](m7-cierre.md) | Spanish, English and Brazilian Portuguese interface |
| M8 | [m8-cierre.md](m8-cierre.md) | Security fixes and quick speed wins |
| M9 | [m9-cierre.md](m9-cierre.md) | Single instance and faster previews |
| M10 | [m10-cierre.md](m10-cierre.md) | Code cleanup |
| M11 | [m11-cierre.md](m11-cierre.md) | Optional generative upscaling (ONNX Runtime with DirectML) |
| M12 | [m12-cierre.md](m12-cierre.md) | Portable distribution as a zip file, no installer |
| M13 | [m13-cierre.md](m13-cierre.md) | System components used when present; first-run download otherwise |
| M14 | [m14-cierre.md](m14-cierre.md) | Second optimization pass on generative upscaling |
| M15 | [m15-cierre.md](m15-cierre.md) | Parallel image processing and full performance map |
| M16 | [m16-cierre.md](m16-cierre.md) | Remaining speed gains that were measured |
| M17 | [m17-cierre.md](m17-cierre.md) | Export controls (video quality, AV1, lossless WebP, audio) and tab bar |
| M18 | [m18-cierre.md](m18-cierre.md) | Mixed upscaling method: VSR and generative blended by intensity |
| M19 | [m19-cierre.md](m19-cierre.md) | Interlaced sources and non-square pixels |
| M20 | [m20-cierre.md](m20-cierre.md) | SDR to HDR10 conversion with RTX Video HDR |
| M21 | [m21-cierre.md](m21-cierre.md) | Edit tab: trim, slow motion, crop, volume and export |
| M22 | [m22-cierre.md](m22-cierre.md) | Repeated frames are not counted as real frames when frames are generated |
| M23 | [m23-cierre.md](m23-cierre.md) | Quality presets |
| M24 | [m24-cierre.md](m24-cierre.md) | Icon and version 1.0.0 |

## Findings from spikes

Spikes are throwaway risk tests and measurements. See [spikes/README.md](../spikes/README.md).

| File | Topic |
|---|---|
| [camino-c-conclusiones.md](camino-c-conclusiones.md) | Fully GPU path: decode, color conversion, VSR and encode without CPU copies |
| [exportacion-calidad-conclusiones.md](exportacion-calidad-conclusiones.md) | Quality setting per codec (H.264, HEVC, AV1 on NVENC), scored with VMAF and SSIM |
| [hdr-conclusiones.md](hdr-conclusiones.md) | RTX Video HDR (TrueHDR) outside a player, alone and with VSR |
| [limpieza-conclusiones.md](limpieza-conclusiones.md) | The washed-out look of the generative model: two ways to reduce it and how much detail each keeps |
| [ngx-arranque-conclusiones.md](ngx-arranque-conclusiones.md) | NGX start-up time and whether it can be shortened |
| [paralelismo-conclusiones.md](paralelismo-conclusiones.md) | Time per stage and whether GPU stages overlap when run from several threads |
| [presets-velocidad-conclusiones.md](presets-velocidad-conclusiones.md) | Speed of each option, used for the quality presets |
| [sr-generativo-conclusiones.md](sr-generativo-conclusiones.md) | Generative model (realesr-general-x4v3) compared with VSR |
| [pendiente-pestana-editar.md](pendiente-pestana-editar.md) | Notes before the design of the Edit tab (not designed yet at that time) |

## Designs and plans

Designs are in `superpowers/specs/`. Implementation plans are in `superpowers/plans/`. Both lists are sorted by file name.

### Designs

| File | Topic |
|---|---|
| [specs/2026-11-20-cola-y-disposicion-design.md](superpowers/specs/2026-11-20-cola-y-disposicion-design.md) | File queue and adaptive layout (M5) |
| [specs/2026-11-20-distribucion-portable-design.md](superpowers/specs/2026-11-20-distribucion-portable-design.md) | Portable distribution (M12) |
| [specs/2026-11-20-gpu-enhancer-design.md](superpowers/specs/2026-11-20-gpu-enhancer-design.md) | Original design of the whole app |
| [specs/2026-11-21-componentes-del-sistema-design.md](superpowers/specs/2026-11-21-componentes-del-sistema-design.md) | System components and first-run downloads (M13) |
| [specs/2026-11-21-escalado-generativo-design.md](superpowers/specs/2026-11-21-escalado-generativo-design.md) | Optional generative upscaling (M11) |
| [specs/2026-11-21-exportacion-mejorar-design.md](superpowers/specs/2026-11-21-exportacion-mejorar-design.md) | Export controls in the Enhance tab (M17) |
| [specs/2026-11-22-entrelazado-y-pixeles-design.md](superpowers/specs/2026-11-22-entrelazado-y-pixeles-design.md) | Interlaced sources and non-square pixels (M19) |
| [specs/2026-11-22-hdr-design.md](superpowers/specs/2026-11-22-hdr-design.md) | SDR to HDR10 conversion (M20) |
| [specs/2026-11-22-metodo-mixto-design.md](superpowers/specs/2026-11-22-metodo-mixto-design.md) | Mixed upscaling method (M18) |
| [specs/2026-11-22-pestana-editar-design.md](superpowers/specs/2026-11-22-pestana-editar-design.md) | Edit tab (M21) |
| [specs/2026-11-29-fotogramas-repetidos-design.md](superpowers/specs/2026-11-29-fotogramas-repetidos-design.md) | Repeated frames in generated frames (M22) |

### Implementation plans

| File | Topic |
|---|---|
| [plans/2026-11-20-m0-pruebas-de-riesgo.md](superpowers/plans/2026-11-20-m0-pruebas-de-riesgo.md) | M0: risk tests |
| [plans/2026-11-20-m1-imagenes.md](superpowers/plans/2026-11-20-m1-imagenes.md) | M1: core and images |
| [plans/2026-11-20-m2-video.md](superpowers/plans/2026-11-20-m2-video.md) | M2: video with VSR |
| [plans/2026-11-20-m3-fotogramas.md](superpowers/plans/2026-11-20-m3-fotogramas.md) | M3: video at 60 and 120 fps |
| [plans/2026-11-20-m4-interfaz.md](superpowers/plans/2026-11-20-m4-interfaz.md) | M4: WPF interface |
| [plans/2026-11-20-m5-cola-y-disposicion.md](superpowers/plans/2026-11-20-m5-cola-y-disposicion.md) | M5: file queue and adaptive layout |
| [plans/2026-11-20-m6-fruc-arranque-y-carril-interno.md](superpowers/plans/2026-11-20-m6-fruc-arranque-y-carril-interno.md) | M6: FRUC fast start and single lane |
| [plans/2026-11-20-m7-idiomas.md](superpowers/plans/2026-11-20-m7-idiomas.md) | M7: languages |
| [plans/2026-11-21-m11-escalado-generativo.md](superpowers/plans/2026-11-21-m11-escalado-generativo.md) | M11: generative upscaling |
| [plans/2026-11-21-m12-distribucion-portable.md](superpowers/plans/2026-11-21-m12-distribucion-portable.md) | M12: portable distribution |
| [plans/2026-11-21-m13-componentes-del-sistema.md](superpowers/plans/2026-11-21-m13-componentes-del-sistema.md) | M13: system components and first-run downloads |
| [plans/2026-11-21-m17-exportacion-y-pestanas.md](superpowers/plans/2026-11-21-m17-exportacion-y-pestanas.md) | M17: export controls and tab bar |
| [plans/2026-11-22-m18-metodo-mixto.md](superpowers/plans/2026-11-22-m18-metodo-mixto.md) | M18: mixed method |
| [plans/2026-11-22-m19-entrelazado-y-pixeles.md](superpowers/plans/2026-11-22-m19-entrelazado-y-pixeles.md) | M19: interlaced sources and non-square pixels |
| [plans/2026-11-22-m20-hdr.md](superpowers/plans/2026-11-22-m20-hdr.md) | M20: SDR to HDR10 conversion |
| [plans/2026-11-22-m21-pestana-editar.md](superpowers/plans/2026-11-22-m21-pestana-editar.md) | M21: Edit tab |
| [plans/2026-11-29-fotogramas-repetidos.md](superpowers/plans/2026-11-29-fotogramas-repetidos.md) | M22: repeated frames |
