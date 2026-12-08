# M21 — Cierre: pestaña Editar

Fecha: 2026-11-22. Equipo: RTX 5070 Ti 16 GB, Windows 11.
Diseño: `docs\superpowers\specs\2026-11-22-pestana-editar-design.md`. Plan: `docs\superpowers\plans\2026-11-22-m21-pestana-editar.md`.
Implementado por subagentes Haiku, tarea a tarea. Las tareas sin archivos en común se hicieron en paralelo, cada una en su propio worktree. El modelo principal revisó cada cambio, hizo las mediciones y las pruebas con la GPU, y los commits.

## Qué se hizo

La pestaña Editar abre un video, lo recorta, pone hasta 3 tramos a cámara lenta, recorta el encuadre, ajusta el volumen y exporta. Todo en una sola pasada.

| Pieza | Dónde |
|---|---|
| Planificador de velocidad variable (hermano de `FrameSchedule`) | `Interpolation\SpeedSchedule.cs`, `IFrameSchedule` |
| Encuadre, tramos en CPU (`minterpolate`) y grafo de audio | `FfmpegArguments`, `EditAudioGraph` |
| La tubería ejecuta trabajos de edición | `FfmpegPipePipeline` |
| Consola | `--crop x,y,w,h`, `--slow inicio-fin:factor[:cpu]` (hasta 3), `--slow-audio silence\|pitch\|stretch`, `--volume N` |
| Controles de exportación compartidos con Mejorar | `VideoExportControls`, `CodecRules` |
| Línea de tiempo y encuadre (lógica) | `EditTimeline`, `CropFrame` |
| Exportación en el servicio; una sola GPU para la cola y Editar | `EnhancerService.EditAsync`, `GpuWorkGate` |
| Controles de la línea de tiempo y del rectángulo de encuadre | `EditTimelineBar`, `CropOverlay` |
| Modelo de vista y pestaña | `EditorViewModel`, `EditPanel` |
| Prueba automática | `GpuEnhancer.exe --selftest --edit --out <carpeta> <video>` |

## Cambios respecto al diseño aprobado, tras ver y escuchar los clips

- **Audio del tramo lento:** `atempo` sonaba mal y se quitó. Quedan tres modos: Silencio, Grave (el tono baja, como una cinta lenta) y Estirado (`rubberband`, conserva el tono). `rubberband` viene en el ffmpeg "essentials" que descarga la app, según la lista de bibliotecas publicada. No se ha comprobado sobre el ejecutable descargado.
- **`atempo` acortaba el audio:** 39 ms a 2x y 153 ms a 4x, y desfasaba el audio después de cada tramo. Ahora cada trozo lento se rellena y se corta a su duración exacta (`apad` + `atrim`). Video y audio salen con la misma duración, medido al milisegundo.
- **Fotogramas generados con texto:** FRUC deforma el texto. No es un fallo de la cámara lenta: los fotogramas de un tramo a 4x coinciden con los de pasar a 120 fps en Mejorar (PSNR 48,7 dB). Cada tramo elige entre CPU (`minterpolate` mci) y GPU (FRUC). **CPU es el valor inicial:** el usuario lo eligió como el mejor.
- **Tirones en `ivaaaaaa.mp4`:** el video repite uno de cada 3 o 4 fotogramas (material a unos 24 fps en un archivo de 30). Con `asign.mp4`, sin repetidos, no aparecen.

## Medido

| Caso (1080p, tramo de 2 s a 4x en un clip de 6 s) | Tiempo |
|---|---|
| Tramo con FRUC (GPU) | 5,5 s el clip entero |
| Tramo con CPU (mci) | 90 s |
| Referencia: Mejorar, 2 s de 30 a 120 fps | 3,1 s |

- **Memoria con tramos en CPU:** unos 786 MB en ffmpeg a 1080p, frente a 167 MB de una decodificación normal. No crece con la duración (igual con 60 s que con 180 s).
- **Prueba automática real sobre `asign.mp4`:** recorte de 2 a 6 s, tramo 2x de 3 a 4 s, 9:16, volumen 50, audio grave.
  - Duración: 5,000 s, video y audio iguales.
  - Volumen: −19,7 dB frente a −13,6 dB del original. Son −6,1 dB, lo esperado para el 50 %.
- **Encuadre en video horizontal** (`Fortnite.mp4`, 2560×1072 → 602×1072): tamaño correcto.

## Comprobado

- Suites completas al cierre: motor 542, consola 200, app 339, lógica de la app 162. Todas pasan, 0 fallos.

- Las pruebas de cada pieza: planificador, argumentos exactos de ffmpeg, tubería con FakeCore y NVENC, consola, lógica de línea de tiempo y encuadre, puerta de GPU, servicio, modelo de vista, controles, arrastrar y soltar en las dos pestañas, la pestaña en los tres diseños de ventana, y la prueba automática con el servicio simulado.
- Mejorar sin cambios: sus pruebas pasan sin tocarlas. Un trabajo sin campos de edición da los mismos argumentos de ffmpeg que antes.

## Sin comprobar

- **La pestaña en pantalla.** Nadie la ha mirado todavía:
  - aspecto de la línea de tiempo y del rectángulo de encuadre;
  - arrastres con el ratón;
  - reproducción con ▶. El reproductor de Windows no amplifica: por encima del 100 % el volumen solo se nota en el archivo exportado.
- **`rubberband` en el ffmpeg que descarga la app.**
- **La lista de AV1 en Editar:** se actualiza en el siguiente cambio de estado del editor, no en el momento en que termina la comprobación de AV1 al arrancar.

## Pendiente fuera de este hito

- Quitar fotogramas repetidos antes de interpolar. Sirve también a Mejorar.
- Un interpolador neuronal (tipo RIFE, con ONNX) si mci no basta con texto.
- Exportación rápida sin recodificar cuando solo se recorta.
