# M20 — Cierre: conversión a HDR

Fecha: 2026-11-22. Equipo: RTX 5070 Ti 16 GB, driver 621.14, Windows 11.
Diseño: `docs\superpowers\specs\2026-11-22-hdr-design.md`. Plan: `docs\superpowers\plans\2026-11-22-m20-hdr.md`. Prueba previa: `docs\hdr-conclusiones.md`.
El núcleo nativo lo hizo el modelo principal; el resto, subagentes Haiku tarea a tarea, con revisión del modelo principal.

## Qué se hizo

Un video se puede convertir a HDR10 con RTX Video HDR (TrueHDR) como último paso de su proceso.

| Pieza | Dónde |
|---|---|
| Convertidor SDR a HDR10 en GPU: NV12 de 8 bits entra, P010 de 10 bits sale | `src\core\hdr.cpp`, `gpuenh_hdr_*` |
| Conversión en el escritor de la tubería; codificador de 10 bits con las marcas HDR10 | `FfmpegPipePipeline`, `FfmpegArguments.Encoder` |
| Consola | `--hdr`, `--hdr-contrast`, `--hdr-saturation`, `--hdr-middle-gray`, `--hdr-max-nits` |
| Servicio y autoprueba de la app | `EnhancerService`, `SelfTest` |
| Casilla HDR, cuatro deslizadores y reglas en la ventana | `QueueItemViewModel`, `SettingsPanel` |
| Biblioteca en el paquete y en las licencias | `publicar.ps1`, `LICENCIAS.plantilla.txt` |

Comportamiento:

- HDR vale con los tres métodos, con cualquier escala (también sin escalar) y con fotogramas añadidos. Solo video.
- Ajustes: contraste y saturación de 0 a 200 (inicial 100), gris medio de 10 a 100 (50), brillo máximo de 400 a 2000 nits (1000).
- Con HDR, H.264 queda deshabilitado con su motivo y la fila pasa a HEVC.
- La vista previa no aplica HDR y lo dice junto a la casilla. Una fila que solo tiene HDR no tiene vista previa.
- HDR se deshabilita con su motivo si falta `nvngx_truehdr.dll` o el driver no lo admite.
- El nombre de salida termina en `_hdr`; la fila de la cola muestra "HDR".
- Un video sin HDR no cambia: mismos argumentos de ffmpeg (prueba con la lista escrita).

## El riesgo previsto y cómo quedó

El último paso, pasar el RGB de 10 bits a YUV de 10 bits, falló por las dos vías cómodas:

| Vía | Resultado medido |
|---|---|
| Convertidor de video de Direct3D 11 | Copia los tres canales a Y, Cb y Cr sin convertir (negro en código 0 en vez de 64; croma igual a la luminancia) |
| NVENC con RGB empaquetado | Convierte siempre con la matriz BT.601, aunque el flujo se marque BT.2020. Rojo puro: Y 243 donde BT.2020 da 222 |
| **Sombreador propio en el núcleo (lo que quedó)** | Negro 64, gris neutro con croma 512 exacto, blanco 722 con 1000 nits y 635 con 400 |

Comprobación de color sobre un clip real: la salida de la app frente a la referencia de la prueba (TrueHDR y conversión de ffmpeg con BT.2020) da PSNR de 49,3 dB en luminancia y 46,8 y 52,8 dB en croma. Las matrices coinciden.

## Velocidad

15 s de video por consola, HEVC.

| Caso | Salida | Sin HDR | Con HDR |
|---|---|---|---|
| VSR 2x | 1440×2560 | 177 fps | 100 fps |
| VSR 2x | 5120×2144 | 60 fps | 34 fps |
| VSR 4x + 60 fps | 2560×1440 | 195 fps | 111 fps |
| Solo 60 fps | 2560×1072 | 149 fps | 98 fps |
| Generativo 2x | 1440×2560 | 14,3 fps | 14,4 fps |
| Solo HDR | 2560×1072 | — | 109 fps |
| Solo HDR | 720×1280 | — | 332 fps |

- Con VSR, HDR quita en torno a un 43 % de velocidad: cada fotograma sube y baja de la GPU una vez más, y el fotograma de 10 bits pesa el doble.
- Con el generativo no cuesta nada: el límite es el modelo.
- Mejora posible, no hecha: que VSR y HDR compartan la misma llamada en la GPU cuando no hay fotogramas añadidos después (lo permite el SDK; ahorra una subida y una bajada).

## Pruebas

| Conjunto | Resultado |
|---|---|
| Núcleo nativo | 55 de 55 |
| Motor | 500 de 500, seis corridas seguidas |
| Lógica pura de la app | 129 de 129 |
| Consola (GPU real) | 169 de 169 |
| App (GPU real) | 291 de 291 |

**Prueba inestable resuelta.** `Lanes_start_in_parallel` y `Cancel_during_startup` (pruebas de tiempos de arranque de procesos) fallaban a ratos: una vez en M16, una en M18, y 2 de 4 corridas al añadir las pruebas de HDR con GPU a la suite del motor. Corrían en paralelo con el resto. Ahora su grupo no corre en paralelo con ningún otro; seis corridas seguidas limpias.

Paquete republicado: 71,7 MB en carpeta, 43,0 MB el ZIP, 28 archivos (antes 67,9 MB, 41,0 MB y 27). La app publicada procesó un video con `--hdr`: HEVC Main 10, `bt2020`, `smpte2084`, `bt2020nc`.

## Visto

La ventana renderizada a imagen con HDR marcado: casilla, nota de la vista previa, los cuatro deslizadores con sus valores, nombre de salida `clip_2x_hdr.mp4`, y "2x · HDR" en la fila.

## Sin comprobar

- **El aspecto en una pantalla HDR.** Es lo principal y solo lo puede decir el usuario. Los rangos e iniciales de los deslizadores pueden cambiar después.
- Datos de masterización HDR10 (brillo máximo del contenido): el archivo no los lleva.
- Reproducción en televisores y móviles.
- AV1 con HDR a ojo; la prueba comprueba que sale en 10 bits con las marcas.
- GPU anteriores a la serie 40 y drivers viejos.
- La app real a mano.
- Las pruebas de HDR con GPU pasan sin hacer nada en un equipo sin TrueHDR; aquí sí corrieron.
