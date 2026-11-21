# M9 — Cierre: instancia única y vistas previas más rápidas

Fecha: 2026-11-20. Equipo: RTX 5070 Ti 16 GB, driver 621.14.
Origen: petición de instancia única y bloque 2 del análisis general de optimización. Sin plan aparte; hecho por el modelo principal (los dos trabajos tocan el proyecto de la app y no podían compilarse ni probarse en paralelo).

## 1. Una sola instancia de la app

- La primera app toma un nombre (`Local\RtxEnhancer-<usuario>`) y escucha en una tubería con nombre, abierta solo al usuario actual.
- Una segunda app envía sus archivos a la primera y termina. La primera pasa al frente y los añade a la cola.
- Las rutas recibidas se vuelven a comprobar: solo entran archivos y carpetas que existen.
- `--selftest` no participa (no abre ventana). `--lang` de la segunda app se ignora.

Comprobado en la app real: el segundo arranque terminó con código 0 en 287 ms, quedó un solo proceso y los dos archivos del segundo aparecieron en la cola del primero. Tras cerrar, un arranque nuevo funciona.

La carpeta de vistas previas por proceso de M8 se mantiene: sigue siendo correcta y cubre a `--selftest`.

## 2. Vista previa de video

Antes, cuatro pasos de ffmpeg en serie: procesar el segmento, copiarlo para quitar el audio, sondear su tamaño y codificar el segmento original. Ahora:

- El segmento procesado sale ya sin audio (`VideoJob.IncludeAudio = false`). Desaparece la copia.
- El tamaño se calcula antes de procesar (`FfmpegPipePipeline.EncodedSize`, el mismo cálculo que usa el proceso). Desaparece el sondeo.
- El segmento original se codifica a la vez que el procesado. Si uno falla, el otro se cancela y se borran los dos archivos.

Medido con las pruebas del servicio, tres pasadas cada una:

| Prueba | Antes | Después |
|---|---|---|
| `Preview_video` | 2,07 s | 1,64 s (−21 %) |
| `Preview_15_percent` | 3,92 s | 3,59 s (−9 %) |

Unos 0,4 s menos por vista previa. Comprobado en la app real con `asco.mp4` a 2x: los dos archivos son solo video, ambos de 1280×720, y la comparación se ve alineada.

## 3. Vista previa de imagen

El PNG de vista previa se escribe con compresión ligera (`ImageJob.FastPng`, `-compression_level 1`). Los píxeles son idénticos; el archivo es mayor y vive en la carpeta temporal.

Medido con ffmpeg y el cargador de WPF sobre una imagen de 7680×4320:

| Opción | Escribir | Cargar en WPF | Total |
|---|---|---|---|
| PNG por defecto (antes) | 397 ms | 511 ms | 908 ms |
| PNG nivel 1 (ahora) | 215 ms | 243 ms | 458 ms |
| BMP | 149 ms | 70 ms | 219 ms |

BMP era más rápido, pero se descartó: su transparencia no es fiable al cargar en WPF y ocupa 95 MB por imagen. La imagen de la medición es muy comprimible; con fotografías los tiempos absolutos serán mayores. No se midió con una fotografía.

No se redujo el tamaño de carga en WPF: los modos de zoom 100 % y 200 % necesitan la imagen completa.

## 4. ReadyToRun: descartado

Medido con la consola publicada con y sin `ReadyToRun`, mediana de 7:

| Comando | Normal | ReadyToRun |
|---|---|---|
| `fruc-worker --probe` | 393 ms | 396 ms |
| Orden no válida (solo arranque) | 58 ms | 61 ms |
| `probe` de un video | 123 ms | 118 ms |

Sin diferencia. No se cambió nada. La estimación del análisis ("unos 100 ms por proceso") era errónea.

## Pruebas

| Conjunto | Resultado |
|---|---|
| Nativas del núcleo (GPU real) | 48 de 48 |
| Lógica pura de la app | 104 de 104 |
| Motor | 256 de 256 |
| App (GPU real) | 158 de 158 |
| Consola (GPU real) | 87 de 87 |

Total: 653. Siete pruebas nuevas: cinco de instancia única, una de argumentos sin audio y una de PNG rápido.

## Sin hacer o sin comprobar

- Que la ventana pase de verdad al frente cuando está tapada o minimizada: el código lo pide, no se comprobó a la vista.
- Dos usuarios en la misma máquina a la vez: el nombre lleva el usuario; no probado.
- Vista previa de video con FPS (60 o 120) en la app real tras el cambio: cubierta por pruebas del servicio, no mirada en pantalla.
- Fallo de uno de los dos codificados en paralelo: sin prueba propia.
- Medición de la vista previa de imagen con una fotografía real.

## Pendiente del análisis

Bloque 3 (prueba de riesgo del arranque de NGX, unos 3 s por proceso) y bloque 4 (limpieza de código).
