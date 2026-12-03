# M23 — Cierre: preajustes de calidad

Fecha: 2026-12-03. Equipo: RTX 5070 Ti 16 GB, Windows 11.
Medición previa: `docs\presets-velocidad-conclusiones.md`.
Implementado por subagentes Haiku (consola y app, en paralelo); el modelo principal hizo la tabla del motor, midió y revisó.

## Qué se hizo

Tres preajustes que fijan solo la calidad de imagen: el método, el nivel de calidad de VSR y la intensidad del mixto. Escala, FPS, HDR, códec, calidad de exportación y audio no cambian (decisión del usuario: los preajustes no tratan de FPS).

| Preajuste | Método | Calidad | Intensidad |
|---|---|---|---|
| Rápido | RTX VSR | 4 | — |
| Equilibrado | Mixto | 4 | 50 |
| Calidad | Generativo | — | — |

| Pieza | Dónde |
|---|---|
| Tabla, coincidencia y lectura del nombre | `QualityPreset`, `QualityPresets` (motor) |
| Consola: `--preset fast\|balanced\|quality`; no se combina con `--method`, `--quality`, `--intensity` ni `--no-upscale` | `CliOptions`, ayuda en `Program` |
| App: fila "Preajuste" encima de "Método" | `QueueItemViewModel` (`PresetOptions`, `SelectedPreset`), `SettingsPanel.xaml` |
| Textos en español, inglés y portugués | `Strings.*` |

Reglas en la app:

- El preajuste marcado se deduce de los tres ajustes; no se guarda. Si el usuario cambia uno a mano y ya no coincide con ninguno, no queda ninguno marcado.
- Cada preajuste sigue el estado de su método: Equilibrado y Calidad se deshabilitan con el mismo motivo que Mixto y Generativo (por ejemplo, entrada de más de 2048 píxeles).
- Una fila nueva no tiene preajuste marcado: la calidad inicial de la app es 3 y los preajustes usan 4.

## Comprobado

- Pruebas: 179 de lógica, 699 del motor, 430 de la app y 230 de consola, todas correctas. Nuevas: 11 del motor, 13 casos de consola, 4 de la app.
- Consola sobre `asign.mp4`, 5 s: `fast` 149,5 fps, `balanced` 20,0 fps, `quality` 20,3 fps, todos a 1152×2048. Imagen `Ceiba.png` con `quality`: 0,75 s. `--preset fast --quality 2` rechazado con su mensaje.
- App real con `asign.mp4`: la fila "Preajuste" aparece sobre "Método" sin ninguno marcado; al elegir Equilibrado pasan a Mixto, intensidad 50 y calidad Máxima, y la cola muestra "2x · Mixto". Capturas en `spikes\out\presets\` (fuera de git).

## Pendiente

- ¿Calidad inicial de la app a 4, para que una fila nueva empiece en Rápido? La diferencia de velocidad entre 3 y 4 es de menos de un 2 % desde 720p.
- `EngineMethod` en el modelo de vista repite el `ToEngineMethod` privado de `EnhancerService`.
