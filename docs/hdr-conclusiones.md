# RTX Video HDR (TrueHDR) fuera de un reproductor — conclusiones de la prueba

Fecha: 2026-11-22. RTX 5070 Ti, driver 621.14. Prueba: `spikes\hdr\hdr_spike.cpp` (lee fotogramas RGBA de 8 bits, entrega fotogramas de 10 bits).

## Preguntas y respuestas

| Pregunta | Respuesta |
|---|---|
| ¿Funciona TrueHDR en un programa propio, sin reproductor? | Sí. Usa el mismo sistema (NGX sobre Direct3D 11) que el núcleo ya arranca para VSR |
| ¿Convive con VSR en el mismo proceso? | Sí. Las dos funciones se crean juntas y una sola llamada hace VSR y después HDR |
| ¿El resultado es una imagen coherente? | Sí. Convertido de vuelta a SDR para poder mirarlo, la imagen y los colores son los del original |
| ¿Sale un archivo HDR10 válido? | HEVC Main 10, 10 bits, primarios BT.2020, curva PQ (`smpte2084`), comprobado con ffprobe |
| ¿Se ve bien en una pantalla HDR? | **Sin comprobar.** Solo puede decirlo quien lo mire en una |

## Velocidad

150 fotogramas sintéticos. Cada cifra incluye subir el fotograma a la GPU, procesar y bajar el resultado de 10 bits.

| Caso | ms por fotograma | fps |
|---|---|---|
| HDR solo, 1920×1080 | 2,3 | 427 |
| HDR solo, 3840×2160 | 12,9 | 77 |
| VSR 2x + HDR, 1280×720 → 2560×1440 | 4,4 | 225 |
| VSR 2x + HDR, 1920×1080 → 3840×2160 | 12,0 | 83 |

En 4K manda la bajada del fotograma (33 MB cada uno). Falta sumar la conversión a YUV de 10 bits y la codificación, que en la prueba hizo ffmpeg en CPU.

## Ajustes

Cuatro, todos por fotograma: contraste (0 a 200), saturación (0 a 200), gris medio (10 a 100) y brillo máximo de pantalla (400 a 2000 nits). Valores de la prueba: 100, 100, 50 y 1000.

## Lo que implica para el diseño

- HDR va al final: escalar y añadir fotogramas en SDR, convertir a HDR lo último.
- Con VSR, el núcleo puede hacer las dos cosas en la misma llamada. Con Generativo o Mixto, HDR sería una pasada aparte sobre el fotograma ya escalado.
- La salida necesita HEVC o AV1 a 10 bits; H.264 por NVENC no lo admite.
- La conversión de RGB de 10 bits a YUV debe ir en GPU (en el núcleo o dentro de NVENC); en la prueba fue en CPU.
- El archivo de la prueba no lleva los datos de masterización HDR10 (brillo máximo del contenido). Muchos reproductores no los exigen; falta decidir si se escriben.
- La vista previa de la app es SDR: no puede mostrar el resultado HDR tal cual.

## Sin comprobar

- El aspecto en pantalla HDR, y el efecto real de cada ajuste.
- Reproducción en televisores y móviles.
- TrueHDR junto con FRUC en el mismo proceso.
- GPU distintas de esta.
