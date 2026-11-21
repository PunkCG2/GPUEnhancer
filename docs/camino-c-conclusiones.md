# Camino C (todo en GPU) — Conclusiones de las pruebas de riesgo

Fecha: 2026-11-20. Equipo: RTX 5070 Ti 16 GB, driver 621.14.
Código de las pruebas: `spikes/c_decode`, `spikes/c_encode`, `spikes/c_e2e`. Datos crudos en `spikes/out/` (fuera de git).

## Resumen

**El camino C es viable técnicamente y no da más velocidad que la tubería actual.** Las tres pruebas funcionaron. La versión todo-en-GPU medida va más lenta que la tubería con `ffmpeg.exe` en los tres tamaños. Su ventaja real es otra: el uso de CPU cae de 45–60 % a cerca del 1 %.

Esto corrige lo que se afirmó al cerrar M2 y M4 ("el camino C es donde más se gana"). Esa afirmación venía de la medición de M0 (13 fps con RGBA por tubería), anterior al cambio a NV12 de M2, que ya se llevó casi toda esa ganancia.

## 1. Decodificar con NVDEC y llevar el fotograma a Direct3D 11

**Funciona, y el puente no cuesta casi nada.**

- NVDEC sin el CUDA Toolkit: `nvcuda.dll` del driver cargada en tiempo de ejecución, funciones resueltas dinámicamente; `nvcuvid.lib` enlazada. 300 de 300 fotogramas en los cinco archivos de prueba.
- Orden de presentación correcto con fotogramas B: idéntico bit a bit a ffmpeg en los fotogramas 0, 150 y 299 de cada archivo (solo se compararon esos tres).
- El contexto CUDA debe crearse con `cuD3D11CtxCreate` sobre el dispositivo Direct3D 11. `cuCtxCreate` devuelve `CUDA_ERROR_INVALID_DEVICE` (101) una vez que Direct3D 11 está en uso.
- Puente dentro de la GPU: dos texturas, `DXGI_FORMAT_R8_UNORM` (luminancia) y `DXGI_FORMAT_R8G8_UNORM` (croma, mitad de tamaño), registradas con `cuGraphicsD3D11RegisterResource` y rellenadas con `cuMemcpy2D`.
- Una textura `DXGI_FORMAT_NV12` se registra, pero solo deja acceder a la luminancia; no sirve.
- El plano de croma del fotograma decodificado empieza en `pitch × alto codificado alineado a 16` (1088 para 1080p), no en `pitch × alto visible`.

| Flujo | Solo decodificar | Decodificar + puente a D3D11 | Decodificar + copia a CPU |
|---|---|---|---|
| H.264 1080p | 2453 fps | 2369 fps | 1835 fps |
| H.264 4K | 680 fps | 678 fps | 538 fps |
| HEVC 1080p | 2274 fps | 2268 fps | 1794 fps |
| HEVC 4K | 611 fps | 611 fps | 543 fps |

La decodificación nunca fue el freno: incluso pasando por CPU va cinco veces más rápido que el resto de la cadena.

Observación sin explicar: dos ejecuciones tempranas fallaron con `CUDA_ERROR_INVALID_DEVICE` antes de que hubiera código Direct3D; no se reprodujo en unas veinte posteriores.

## 2. Codificar con NVENC desde Direct3D 11

**Funciona.**

- Sesión sobre nuestro dispositivo (`NV_ENC_DEVICE_TYPE_DIRECTX`), API 13.1. No hace falta ninguna bandera especial en las texturas.
- Texturas NV12: PSNR 48,9 dB (HEVC) y 48,7 dB (H.264) frente al original.
- Texturas RGBA (`R8G8B8A8_UNORM` como `NV_ENC_BUFFER_FORMAT_ABGR`): aceptadas. NVENC convierte a YUV por dentro con BT.709 por defecto y sigue la matriz que se indique en el VUI; rango limitado. Deducido midiendo contra ambas matrices, no confirmado en la documentación.
- Límites: HEVC 8192 por lado, H.264 4096 por lado.
- `ffmpeg.exe` une el flujo comprimido con audio de otro archivo, por archivo y por tubería, con el mismo resultado: 120 fotogramas, 4,000 s de video, de audio y de contenedor.

| Solo codificar | fps |
|---|---|
| HEVC 1080p, NV12 | 465 |
| HEVC 4K, NV12 | 131 |
| HEVC 4K, RGBA | 101 |
| HEVC 8K, NV12 | 34 |
| H.264 4K, NV12 | 80 |

Una pasada por caso, contenido sintético, calidad fija QP 20.

## 3. Recorrido completo en GPU

Un programa: NVDEC → texturas → sombreador NV12→RGBA → VSR → NVENC desde la textura RGBA. Ningún fotograma pasa por memoria de CPU.

Correcto: 300 de 300 fotogramas, PSNR 40,2 dB frente a la entrada escalada con Lanczos, rojo puro en 251 / 0 / 0.

| Caso, calidad 4 | Todo en GPU, temporizador por defecto | Todo en GPU, temporizador de 1 ms | Tubería actual |
|---|---|---|---|
| 720p → 1440p | 64 fps | 153 fps | 181 fps |
| 1080p → 4K | 64 fps | 74 fps | 99 a 116 fps |
| 4K → 8K | 16 fps | 16 a 19 fps | 29 fps |
| 4K sin VSR (solo transporte) | 119 fps | 118 a 122 fps | — |

| Carga en 1080p → 4K | Todo en GPU | Tubería actual |
|---|---|---|
| GPU | 35 % | ~80 % |
| CPU | 0,6 % de 16 núcleos | 45 a 60 % |

Desglose por fotograma en 1080p → 4K, calidad 4: decodificar 0,06 ms; puente 0,46 ms; sombreador 2,2 ms; VSR 7,3 ms; NVENC 8,1 ms. Suma 18,1 ms.

**Por qué va más lento que la tubería:**
- La prueba es en serie: cada fotograma termina del todo en la GPU antes de pasar a NVENC. VSR y NVENC no se solapan. En la tubería actual sí se solapan, porque están en procesos distintos.
- La suma en serie (18 ms) da unos 55 fps; solapando VSR y NVENC el límite sería la etapa más lenta, unos 10 ms, es decir, alrededor de 100 fps. Eso es lo que ya da la tubería.

**Hallazgo lateral, confirmado por medición:** las mesetas de 64 fps son esperas atadas al tic del temporizador de Windows (15,6 ms). Con resolución de 1 ms, 720p → 1440p pasa de 64 a 153 fps. Es el mismo efecto visto en M0. Cualquier espera activa sobre la GPU en esta app debe evitar depender del tic por defecto.

## 4. Qué significa

| Cuestión | Respuesta |
|---|---|
| ¿Se puede construir el camino C con el Video Codec SDK? | Sí. Las tres piezas funcionan sobre un mismo dispositivo Direct3D 11 |
| ¿Dará más fps que la tubería actual? | No en lo medido. Con un diseño solapado, la previsión es igualarla |
| ¿Dónde está hoy el techo? | En la GPU: VSR (~100 fps en 1080p → 4K) y NVENC (34 fps en 8K) |
| ¿Qué ganaría seguro? | CPU casi libre durante el proceso |
| ¿Qué costaría? | Un módulo nuevo en el núcleo: decodificación, puente, sombreador de color, codificación, manejo del flujo comprimido, y la tubería actual como respaldo para códecs que NVDEC no admita |

## 5. Dónde queda margen real, con lo ya medido

1. **Añadir fotogramas a video de alta resolución sin escalar:** 34 fps en 2560×1072, cuando FRUC solo cuesta entre 8 y 23 ms por fotograma. El freno es llevar cada fotograma por tubería al proceso auxiliar.
2. **Arranque de los procesos auxiliares de FRUC:** unos 3 s cada uno, en serie. Un clip corto a 120 fps tarda 13 s, casi todo arranque. Arrancarlos en paralelo y no inicializar VSR en el auxiliar lo reduciría.
3. **8K:** NVENC a 34 fps es el techo. No hay arquitectura que lo suba.

## 6. Lo que no se comprobó

- Un diseño todo-en-GPU con etapas solapadas (anillo de texturas, NVENC asíncrono). La previsión de "igualar la tubería" es una estimación a partir del desglose, no una medición.
- NVENC recibiendo NV12 en lugar de RGBA dentro del recorrido completo (131 frente a 101 fps en 4K, solo codificando).
- Convivencia en un mismo proceso de NVDEC, VSR y FRUC.
- Contenido real, calidad variable, fotogramas B en el recorrido completo.
- Otras GPU.
