# M2 — Cierre

Fecha: 2026-11-20. Equipo: RTX 5070 Ti 16 GB, driver 621.14.

## Qué quedó hecho

- Núcleo: fotogramas NV12 con conversión de color NV12 ↔ RGBA dentro de la GPU (procesador de video de Direct3D 11), BT.709 y BT.601, rango limitado y completo. `gpuenh.h` solo creció.
- Motor: sondeo de video (`VideoProbe`) y tubería `FfmpegPipePipeline` detrás de `IVideoPipeline`: decodificador ffmpeg → VSR → codificador NVENC, tres etapas con colas acotadas y búferes reutilizados.
- Consola: órdenes `video` y `probe`.

```
gpuenh video <entrada> [-o <salida.mp4>] [--scale 1|1.5|2|3|4 | --size <ancho>x<alto>]
             [--quality 1-4] [--codec hevc|h264] [--start <segundos>] [--duration <segundos>] [--overwrite]
gpuenh probe <entrada>
```

Cubre: MP4, AVI, MKV y FLV de entrada; salida MP4 con HEVC o H.264; audio copiado o recodificado a AAC cuando el MP4 no admite el códec; video sin audio; video vertical de móvil; fotogramas por segundo variables normalizados a constantes; proceso de un tramo con inicio y duración; rechazo de HDR con mensaje.

## Pruebas

Ejecutadas por el modelo principal tras recompilar:

| Conjunto | Resultado |
|---|---|
| Nativas del núcleo (GPU real) | 25 de 25 |
| Motor (sin GPU, ffmpeg real) | 102 de 102 |
| Consola y extremo a extremo (GPU real) | 58 de 58 |

0 advertencias de compilación.

Salvedad: el borrado previo de `tests\GpuEnhancer.Cli.Tests\bin` falló porque otro proceso tenía la carpeta abierta. El resto se borró y todo se recompiló, pero para ese proyecto la compilación no partió de carpeta vacía.

## Videos del usuario

| Entrada | Salida | Tiempo | Velocidad |
|---|---|---|---|
| `asco.mp4` 640×360, 29,97 fps, 215 s | 1280×720 (2x) | 13,8 s | 468 fps (15,6× tiempo real) |
| `asco.mp4` | 2560×1440 (4x) | 26,3 s | 245 fps (8,2× tiempo real) |
| `Fortnite.mp4` 2560×1072, fps variables | 5120×2144 (2x) | 2,4 s | 65 fps |

Calidad 4, HEVC. Salidas en `tests/media/out/`.

Comprobado con `ffprobe`:
- `asco`: 6443 fotogramas de entrada y de salida, 30000/1001 fps, duración idéntica (215,063 s), audio AAC presente.
- `Fortnite`: declaraba 120 fps y promediaba 30,34; se normalizó a 30 fps constantes con aviso. 156 fotogramas, duración 5,200 s frente a 5,192 s (8 ms de diferencia), audio presente.

Color: mismo fotograma (segundo 60 de `asco.mp4`) antes y después, lado a lado en `tests/media/out/asco_compare_60s.png`. Media RGB del original 90/82/67, del procesado 92/82/68. Sin desplazamiento de color ni cambio de contraste a la vista; el lado procesado tiene más detalle en pelo y logotipo.

## Rendimiento

Extremo a extremo, clips sintéticos de 10 s, escala 2x:

| Caso | Calidad 1 | Calidad 4 | Techo de VSR (M1, calidad 4) |
|---|---|---|---|
| 720p → 1440p | 193 fps | 181 fps | 230 fps |
| 1080p → 4K | 105 fps | 99 fps | 100 fps |
| 4K → 8K | 29 fps | 29 fps | 24 fps |

En 1080p → 4K con un clip de 30 s: 116 fps. Uso durante el proceso: GPU ≈ 80 %, codificador NVENC ≈ 47 %, CPU 45 a 60 %.

Comparación con M0: la tubería RGBA daba 13 fps en 4K. Con NV12 y conversión en GPU, 1080p → 4K va a 99–116 fps: entre 7 y 9 veces más.

Lectura:
- En 720p y 1080p el enfoque A ya trabaja al ritmo de VSR. La tubería dejó de ser el freno.
- En 4K → 8K quedan 29 fps. Cada fotograma de salida pesa 50 MB en NV12; ahí el transporte por tubería y la lectura de GPU a CPU vuelven a dominar. Es el caso donde el camino C (todo en GPU) más aporta.
- La cifra de 4K → 8K supera el "techo" medido en M1 porque aquel medía entrada y salida RGBA (más datos por fotograma que NV12).

Probado y descartado: quitar el `-pix_fmt yuv420p` forzado en el codificador. 66 fps frente a 68 fps en 4K; diferencia dentro del ruido. Se deja como está.

## Desviaciones aceptadas respecto al plan

1. **Sondeo de fps en MKV.** `ffprobe` informa `avg_frame_rate` 0/0 en algunas grabaciones MKV. La regla del plan las habría tratado como constantes, con duración de salida errónea. Ahora, solo en ese caso, se cuentan paquetes para calcular el promedio.
2. **Textura NV12 de entrada** con `D3D11_BIND_DECODER`: sin esa bandera el procesador de video la rechaza con `E_INVALIDARG`.
3. **Prueba `Real_not_nearest` de video.** El plan pedía más de 320 valores de luminancia distintos en una fila, imposible con 8 bits. Cambiada a "más valores distintos que la misma fila del original" (111 frente a 65). Error del plan.
4. **`FramesTotal`** del último informe de progreso es el número real de fotogramas, no la estimación.
5. **Precedencia de errores:** si un proceso ffmpeg falla por sí mismo, se informa ese error antes que los derivados.

## Límites conocidos

- Subtítulos no se copian.
- HDR se rechaza. 10 bits SDR se baja a 8 bits.
- Parámetros de NVENC fijos (`-preset p5 -rc vbr -cq 20`); sin control de bitrate desde la consola.
- `Ctrl+C` y el modo de progreso en la misma línea están implementados, sin prueba automática.
- Un audio cuyo inicio no coincide con el del video (desfase en el contenedor) no se trató de forma específica.
- Durante el desarrollo del núcleo, al subagente se le quedó colgado un `core_tests.exe` con CPU alta en un estado intermedio de su código. No se ha reproducido con el código final (25 pruebas pasan en segundos en Release; en Debug tardan unos 2 minutos).
- Solo se probó en la RTX 5070 Ti.

## Proceso

Tres subagentes Haiku (núcleo y motor en paralelo, consola después). Revisión por el modelo principal. Ninguna tarea necesitó ronda de corrección.
