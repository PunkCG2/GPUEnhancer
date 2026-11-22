# M17 — Cierre: controles de exportación y barra de pestañas

Fecha: 2026-11-21. Equipo: RTX 5070 Ti 16 GB, driver 621.14, Windows 11.
Diseño: `docs\superpowers\specs\2026-11-21-exportacion-mejorar-design.md`. Plan: `docs\superpowers\plans\2026-11-21-m17-exportacion-y-pestanas.md`.
Implementado por subagentes Haiku, tarea a tarea; el modelo principal midió, revisó cada cambio y corrigió.

## Qué se hizo

| Cambio | Dónde |
|---|---|
| Barra de pestañas Mejorar / Editar; Editar vacía | `MainWindow`, `EditPanel` |
| Calidad de exportación de video, de 10 a 100 en pasos de 10 | `EncoderQuality`, `FfmpegArguments.Encoder`, fila y panel |
| Códec AV1, ofrecido solo si una codificación de prueba funciona | `EncoderProbe`, `IEnhancerService.Av1AvailableAsync` |
| Audio: Original, AAC (96 a 320 kbps) o sin audio | `AudioMode`, fila y panel |
| WebP sin pérdida | `ImageJob.Lossless`, `ImageIo` |
| "Compresión" pasa a "Calidad de exportación", en pasos de 10; inicial 90 | fila y panel |
| Las mismas opciones en la consola | `--encode-quality`, `--codec av1`, `--audio`, `--audio-bitrate`, `--lossless` |

Notas:

- Con los valores iniciales (calidad 80, audio Original, HEVC o H.264), los argumentos de ffmpeg de un video son idénticos a los de antes; lo fija una prueba con la lista escrita a mano.
- El título de los dos deslizadores es "Calidad de exportación", no "Calidad": el panel ya tiene un "Calidad" (el nivel de VSR).
- En la pestaña Editar la cola sigue procesando y soltar archivos no hace nada.
- La tabla de calidad por códec sale de una medición: `docs\exportacion-calidad-conclusiones.md`.

## Medido

20 s de video, VSR 2x y generativo 2x, por consola. Tiempo total con arranque.

| Caso | 576×1024 → 1152×2048 | 2560×1072 → 5120×2144 |
|---|---|---|
| VSR, HEVC, calidad 80 (lo de antes) | 6,0 s · 45,0 MB | 5,9 s · 28,8 MB |
| VSR, H.264, calidad 80 | 6,0 s · 47,8 MB | no cabe (límite de 4096 de H.264) |
| VSR, AV1, calidad 80 | 5,7 s · 29,2 MB | 6,1 s · 24,3 MB |
| VSR, HEVC, calidad 10 | 5,7 s · 2,7 MB | 5,8 s · 1,7 MB |
| VSR, HEVC, calidad 100 | 5,7 s · 49,4 MB | 5,9 s · 29,8 MB |
| VSR, AV1, calidad 100 | 5,8 s · 62,6 MB | 6,0 s · 48,7 MB |
| VSR, HEVC, AAC 128 | 5,8 s · 45,0 MB | 6,0 s · 28,8 MB |
| Generativo, HEVC, calidad 80 | 29,4 s · 42,4 MB | no aplica (entrada mayor que 2048) |
| Generativo, AV1, calidad 80 | 29,5 s · 29,2 MB | no aplica |

- **Velocidad:** ninguna opción la cambia. Los tres códecs y los extremos de calidad tardan lo mismo, dentro de 0,3 s.
- **AV1 a la calidad por defecto:** 35 % y 16 % menos peso que HEVC en estos dos clips, con la misma nota VMAF según la tabla.
- **HEVC de 80 a 100:** solo 3 a 10 % más peso. HEVC toca techo pronto; AV1 a 100 sí crece (más del doble).

## Pruebas

| Conjunto | Resultado |
|---|---|
| Motor | 422 de 422 |
| Lógica pura de la app | 128 de 128 |
| Consola (GPU real) | 132 de 132 |
| App (GPU real) | 249 de 249 |

Una corrida completa de cada una tras el último cambio de código de las opciones. Después solo cambió el color del texto de las pestañas; se repitieron las pruebas de pestañas (6 de 6).

Paquete republicado: 67,9 MB en carpeta, 41,0 MB el ZIP, 27 archivos (sin cambio). La app publicada procesó un video con los valores por defecto.

## Visto

La ventana se renderizó a imagen desde una prueba temporal (servicio de prueba, sin GPU): fila de video con AV1 y AAC, fila WebP con "Sin pérdida", pestaña Editar, y disposición vertical. De ahí salió una corrección: el texto de las pestañas salía negro sobre fondo oscuro.

## Sin comprobar

- La app real en pantalla, a mano: clics en las pestañas, arrastre de los deslizadores, aparición de AV1 tras el arranque.
- AV1, AAC y WebP sin pérdida a través de la app publicada: `--selftest` no tiene esas opciones. Sí pasan por el servicio real de la app en las pruebas con GPU.
- Que el ffmpeg 9.1 "essentials" que descarga la app liste `av1_nvenc`. En este equipo se usa el ffmpeg del sistema (9.0.2 completo). Si no lo lista, AV1 no aparece.
- GPU sin AV1 (RTX 30 y anteriores): la ruta "no se ofrece" está probada con una lista de codificadores simulada, no con una GPU real.
- Calidad a ojo de cada paso; la tabla es por VMAF, con los valores impares de `-cq` interpolados.
- En disposición vertical el número del deslizador queda pegado a la barra de desplazamiento; visto solo en la imagen renderizada.
- Reproducción de AV1 en otros reproductores.

## Qué sigue en Mejorar

Generativo por baldosas, limpieza de video viejo y HDR, cada uno con su diseño. Después, la pestaña Editar.
