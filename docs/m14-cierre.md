# M14 — Cierre: segunda pasada de optimización (escalado generativo)

Fecha: 2026-11-21. Equipo: RTX 5070 Ti 16 GB, driver 621.14, Windows 11.
Sin plan aparte: un cambio acotado al motor, hecho por el modelo principal. Código de la prueba: `spikes\opt2\`.

## Qué se midió

| Etapa | Resultado | Decisión |
|---|---|---|
| Escalado generativo | La mayor parte del tiempo de un fotograma era la inferencia en precisión completa y la copia de la imagen 4x en decimales desde la GPU (177 MB por fotograma a 720×1280) | Cambiado: ver abajo |
| Decodificar por GPU (`-hwaccel d3d11va` o `cuda`) | Más lento que por CPU en los tres videos probados (897 frente a 2205 fps; 303 frente a 458; 2264 frente a 3700) | No se cambia |
| Codificador NVENC | HEVC `p5` a 1440×2560: 162 fps solo; VSR completo va a 132 fps. Parejos. `p1` da 327 fps, con menos calidad | No se cambia: sería una opción de usuario |
| Arranque de NGX | Ya investigado (`ngx-arranque-conclusiones.md`) | Sin solución |

## Qué se hizo

En dos pasos. Las tablas de abajo dan las cifras de cada uno.

**Paso 1: media precisión y salida en bytes.** El modelo generativo se reparte en archivos generados por `tools\make_onnx_fast.py` a partir del modelo de tamaño libre:

- `real_esrgan_general_x4v3_fp16.onnx`: 4x.
- `real_esrgan_general_x4v3_fp16_2x.onnx`: el mismo, seguido de una media de 2×2 en la GPU: 2x.

Calculan en media precisión y entregan bytes RGB ya recortados y redondeados.

**Paso 2: conversión a NV12 dentro del modelo.** Otros dos archivos, para video:

- `real_esrgan_general_x4v3_fp16_nv12.onnx` (4x) y `real_esrgan_general_x4v3_fp16_2x_nv12.onnx` (2x).

Convierten a YUV en la GPU y entregan la luminancia y el croma ya promediado y entrelazado, como los guarda NV12. La matriz de color entra como dato (`yuv_weight`, `yuv_bias`), así que un mismo archivo sirve para BT.709 y BT.601, rango completo o limitado. Esa conversión se hace en precisión simple: en media precisión algunos códigos se moverían en uno.

Los cuatro sustituyen a `real_esrgan_general_x4v3.onnx` y `.data` en el paquete: 10,2 MB frente a 5,0 MB.

En el motor:

- Se usa el archivo de 2x cuando su resultado cubre el tamaño pedido; si no, el de 4x.
- Fotogramas NV12 a 2x o 4x exactos: archivo NV12; el resultado se copia tal cual al fotograma. Imágenes (RGBA) y tamaños intermedios: archivo RGB; un tamaño intermedio se reduce desde el más pequeño de los dos que lo cubre.
- Las conversiones de salida y la reducción por áreas trabajan con bytes.
- Todas las ejecuciones del modelo pasan por un único cerrojo (antes, uno por modelo).

Para regenerar los archivos: `python -I tools\make_onnx_fast.py third_party\realesrgan_model\prepared`. No necesita paquetes.

## Medido

Por fotograma, camino del producto (NV12 de entrada y de salida, sin ffmpeg):

| Entrada | Antes 2x | Paso 1 | Paso 2 | Antes 4x | Paso 1 | Paso 2 |
|---|---|---|---|---|---|---|
| 640×360 | 33,6 ms | 18,5 ms | 16,8 ms | 34,3 ms | 29,1 ms | 20,5 ms |
| 576×1024 | 95,8 ms | 48,6 ms | 42,5 ms | 94,2 ms | 59,8 ms | 48,4 ms |
| 720×1280 | 138,9 ms | 74,6 ms | 62,2 ms | 133,6 ms | 91,1 ms | 68,4 ms |

Videos reales de punta a punta (5 s, HEVC), en fotogramas por segundo:

| Video | Caso | Antes | Paso 1 | Paso 2 |
|---|---|---|---|---|
| asco (640×360) | 2x | 25,9 | 39,0 | 42,0 |
| asco | 4x | 26,4 | 33,6 | 42,3 |
| asco | 2x + 60 fps | 45,3 | 63,7 | 77,7 |
| asign (576×1024) | 2x | 10,6 | 17,7 | 21,2 |
| asign | 4x | 10,9 | 15,0 | 18,9 |
| asign | 2x + 60 fps | 19,4 | 30,4 | 35,0 |
| ivaaaaaa (720×1280) | 2x | 6,9 | 12,5 | 14,1 |
| ivaaaaaa | 4x | 7,1 | 10,2 | 12,6 |
| ivaaaaaa | 2x + 60 fps | 12,3 | 20,6 | 23,4 |
| ivaaaaaa | 2x + 120 fps | 6,9 | 31,5 | 36,7 |

La columna "Antes" es del análisis anterior. En "2x + 120 fps" el salto incluye el cambio de orden a "escalar primero", que es anterior a este hito.

## Calidad

Diferencia entre el resultado anterior y el nuevo, misma entrada:

- Imágenes (PNG): PSNR entre 57,4 y 70,8 dB en seis comparaciones.
- Video (tras codificar en HEVC), con los dos pasos: 51,5 y 52,5 dB (2x) y 49,5 dB (4x), en tres clips.
- Solo el modelo, sobre una imagen sintética: media 0,05 y máximo 3 sobre 255 por la media precisión; la salida en bytes por sí sola da un resultado idéntico.

No se compararon a ojo.

## Lo que empeora

- **Primera ejecución de un proceso:** la primera inferencia en media precisión tarda unos 0,1 s más (327 a 363 ms frente a 244 a 251 ms). En la consola, una imagen pequeña suelta tarda entre 0,1 y 0,2 s más que antes (por ejemplo 1,08 s a 1,25 s). Las grandes ganan (4096×6144: 3,12 s a 2,74 s). En la app el modelo queda abierto. No se midió si ese coste se repite con cada tamaño de entrada nuevo.
- **Paquete:** 4,4 MB más en el ZIP por los dos archivos NV12.
- **Tamaños que no son 2x ni 4x** (por ejemplo 3x): siguen por RGB y CPU, sin la mejora del paso 2. Además la reducción parte ahora de bytes ya recortados y redondeados, no de decimales. Diferencia esperada de menos de un nivel; no medida aparte.

## Pruebas

| Conjunto | Resultado |
|---|---|
| Motor | 369 de 369 |
| Lógica pura de la app | 119 de 119 |
| Consola (GPU real) | 94 de 94 |
| App (GPU real) | 210 de 210 |

Nativas del núcleo y lanzador: sin cambios en su código, no se repitieron.

Nuevas en el motor: elección del archivo de 2x o 4x; el resultado de 2x coincide con la media de 2×2 del de 4x donde nada se recorta; rangos de blanco y negro y media del croma en la conversión de bytes a NV12; redondeo de la reducción por áreas; el NV12 que da el modelo coincide con el resultado RGB convertido en CPU (diferencia media menor de 1 nivel) en los cuatro espacios de color, a 2x y a 4x; los coeficientes de la matriz dan los mismos códigos que la conversión en CPU.

Paquete publicado otra vez: 65,5 MB en carpeta, 38,8 MB el ZIP, 26 archivos (en M13: 60,5 MB, 34,4 MB y 24). La app publicada procesó un video con generativo a 2x y 60 fps.

## Sin hacer

- **Conversión de entrada (NV12 a RGB) dentro del modelo.** Sigue en CPU. Trabaja sobre el fotograma de entrada, 4 o 16 veces más pequeño que el de salida; no se midió cuánto cuesta.
- **`ffprobe` tres veces por video** (tipo, datos y otra al procesar) y análisis sin tope al añadir muchos archivos. Sin medir.
- **Otros motores** (TensorRT, CUDA): exigen descargas grandes; sin probar.
- **Otras GPU:** solo se midió en este equipo. La media precisión puede rendir distinto en otras tarjetas.
