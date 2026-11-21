# M16 — Cierre: lo que quedaba con ganancia medida

Fecha: 2026-11-21. Equipo: RTX 5070 Ti 16 GB, driver 621.14, 16 procesadores lógicos, Windows 11.
Sin plan aparte; hecho por el modelo principal. Mapa del que sale esta lista: `docs\m15-cierre.md`.

## Qué se hizo

| # | Cambio | Dónde |
|---|---|---|
| 1 | Un solo `ffprobe` por archivo al añadirlo (antes dos) | `MediaProbe.Inspect`, usado por el servicio de la app |
| 2 | Generativo en video a tamaños que no son 2x ni 4x: la reducción y la conversión a NV12 pasan a la GPU | Quinto archivo de modelo, `real_esrgan_general_x4v3_fp16_nv12_any.onnx`; `GenerativeUpscaler` |
| 3 | Escalar e interpolar a la vez cuando se escala primero (el orden del generativo) | Etapa propia de escalado en `FfmpegPipePipeline` |
| 4 | El codificador recibe NV12 tal cual (antes ffmpeg lo convertía a `yuv420p` en CPU) | `FfmpegArguments.Encoder` |
| 5 | Montaje lado a lado de la vista previa con el preset más rápido | `EnhancerService.PreviewVideo` |

Notas:

- **2.** El archivo nuevo toma un dato más, `out_size`, y reduce la imagen 4x con filtro lineal con suavizado antes de convertir. Las imágenes (RGBA) a esos tamaños siguen reduciéndose en CPU: en imágenes el tiempo se va en leer y escribir.
- **3.** FRUC se queda en el hilo que lo creó (solo funciona ahí); el escalador pasa a otro hilo. Se aplica también a VSR cuando se pide "escalar primero", aunque ahí no gana (1,02x medido).
- **4.** El archivo de salida sigue siendo 4:2:0 (`yuv420p`), comprobado en una prueba.

## Medido, antes y después

Clip de 107 s, 720×1280, por consola.

| Caso | Antes | Ahora | CPU antes | CPU ahora |
|---|---|---|---|---|
| Generativo 3x (20 s) | 9,4 fps | 13,1 fps (1,39x) | 194,3 s | 20,7 s |
| Generativo 3x + 60 fps (20 s) | 15,0 fps | 23,3 fps (1,55x) | 228,0 s | 51,3 s |
| Generativo 2x + 60 fps (20 s) | 23,2 fps | 26,1 fps (1,13x) | — | — |
| VSR 4x (30 s) | 58,8 fps | 59,2 fps | 60,7 s | 29,1 s |
| VSR 2x | 199,7 fps | 203,9 fps | 57,2 s | 48,1 s |

"CPU" es el tiempo de procesador de la consola más sus procesos de ffmpeg, leído por sondeo. En generativo 2x + 60 fps el uso de GPU subió de 84 a 93 %.

Análisis y vista previa, mejor de tres:

| Medida | Antes | Ahora |
|---|---|---|
| Analizar una imagen pequeña | 91 ms | 43 ms |
| Analizar un video de 720×1280 | 103 ms | 58 ms |
| Vista previa, video 640×360, VSR | 1474 ms | 1132 ms |
| Vista previa, video 720×1280, VSR | 1791 ms | 1373 ms |
| Vista previa, 720×1280, VSR + 60 fps | 3134 ms | 2370 ms |
| Vista previa, 720×1280, generativo | 6897 ms | 6487 ms |
| Vista previa, 720×1280, generativo + 60 fps | 8753 ms | 7279 ms |
| Vista previa, 2560×1072, VSR + 60 fps | 2477 ms | 1992 ms |

La vista previa gana por tres de los cambios a la vez (montaje, codificador y, con generativo y fotogramas, la etapa de escalado); no se separó cuánto aporta cada uno.

Lotes de imágenes en la app (total, con arranque): 120 pequeñas en 8,97 s (9,53 s en M15); 36 mezcladas en 6,09 s (6,51 s). La mejora es el análisis único.

## Calidad

- **2 (3x en GPU):** el filtro es distinto del de CPU (lineal con suavizado frente a media por áreas). Sobre una imagen sintética suave, a 720×1280: diferencia media de 0,19 niveles en luminancia y 0,08 en croma, máximo 2 de 255. En la prueba automática, con una imagen pequeña de rampas bruscas, la diferencia media queda por debajo de 4 niveles en luminancia y 2 en croma. No comparado a ojo ni con video real.
- **4 (NV12 al codificador):** imagen decodificada idéntica a la de antes (PSNR infinito), medido en M15.
- **5 (preset del montaje):** calidad fija (`cq 18`), así que cambia el tamaño del clip temporal, no se midió cuánto. No comparado a ojo.

## Coste

- Un archivo de modelo más: 2,5 MB. El paquete pasa a 67,9 MB en carpeta y 41,0 MB el ZIP, 27 archivos (antes 65,5 MB, 38,8 MB y 26). La app publicada procesó un video con generativo a 3x y 60 fps: 1920×1074, 60 fps, `yuv420p`.

## Pruebas

| Conjunto | Resultado |
|---|---|
| Motor | 383 de 383 en 6 de 7 corridas |
| Lógica pura de la app | 128 de 128 |
| Consola (GPU real) | 94 de 94 |
| App (GPU real) | 224 de 224 |

En una de las siete corridas del motor falló `FrucLaneInterpolatorTests.Lanes_start_in_parallel` (tardó 1,31 s; el límite es 1,1 s). Es una prueba de tiempos; corría justo después de un lote de medición. No se reprodujo en las cuatro corridas siguientes. Causa sin confirmar.

Nuevas en el motor (13): el análisis único da lo mismo que los dos análisis separados, en imágenes y videos, y rechaza lo mismo; el codificador recibe `nv12` y nunca `yuv420p`, y el archivo sale 4:2:0; NV12 a 3x, 1,5x, 1x y un tamaño no entero sale de la GPU con el tamaño exacto y cerca de la reducción en CPU; la etapa de escalado nombra el fotograma que falla, no deja restos al fallar ni al cancelar, y da el mismo número de fotogramas.

Nativas del núcleo y lanzador: su código no cambió; no se repitieron.

## Qué queda

| Área | Lo que queda |
|---|---|
| Imágenes | Más de 8 a la vez exige no bloquear el grupo de hilos (prueba suelta: 7,1x con 12 frente a 5,9x con 8). Leer y escribir sin arrancar ffmpeg: sin medir |
| VSR e interpolación | Cerca del techo (`m15-cierre.md`) |
| Generativo | La GPU es el límite (92–93 %). Otros motores de inferencia: sin probar |
| Arranque | Lo fija NGX |

## Sin comprobar

- Nada de esto se vio en pantalla dentro de la app: se midió por consola, por `--selftest` y por las pruebas.
- Calidad a ojo de los tres cambios que tocan la imagen (3x en GPU, preset del montaje).
- Otros equipos y otras GPU.
- Los procesos de ffmpeg pueden terminar entre dos sondeos, así que las cifras de CPU son algo menores que las reales, en "antes" y en "ahora" por igual.
