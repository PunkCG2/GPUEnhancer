# Medición por etapas y paralelismo — Conclusiones

Fecha: 2026-11-21. Equipo: RTX 5070 Ti 16 GB, driver 621.14, 16 hilos de CPU, Windows 11.
Código: `spikes\opt2\` (`Parallel.cs`, `stagebench.py`, `instrument_pipeline.py`). Solo medición: el producto no cambió.

## Resumen

| Hallazgo | Ganancia medida | Estado |
|---|---|---|
| Lotes de imágenes: varias a la vez | 6x con 8 a la vez | Sin implementar |
| Codificador: pedir `nv12` en vez de `yuv420p` | Misma velocidad e imagen idéntica; la mitad de CPU en el codificador | Sin implementar |
| Generativo y FRUC a la vez | 1,08x a 1,11x | Sin implementar |
| VSR y FRUC a la vez | 1,00x a 1,03x | Descartado |
| VSR en varios procesos | 1,14x en total | Descartado |
| Dos sesiones del modelo generativo | 1,00x | Descartado |
| Tamaños intermedios (3x) reducidos en GPU | 25 a 47 % menos por fotograma | Sin implementar (medido antes) |
| Conversión de entrada del generativo en GPU | Nula | Descartado (medido antes) |

## 1. Video: dónde se va el tiempo

Tubería instrumentada de forma temporal (`instrument_pipeline.py`, revertido). Clip de 720×1280, 10 s. Milisegundos acumulados.

| Caso | Total | Hilo principal: escalar | interpolar | esperando al decodificador | esperando al codificador | fps |
|---|---|---|---|---|---|---|
| VSR 2x | 2130 | 1591 | — | 67 | 161 | 140,8 |
| VSR 4x | 5677 | 4409 | — | 78 | 466 | 52,8 |
| Solo 60 fps | 2187 | — | 1631 | 69 | 148 | 274,3 |
| Solo 120 fps | 5242 | — | 4056 | 69 | 150 | 228,9 |
| VSR 2x + 60 fps | 5338 | 2766 | 1831 | 88 | 152 | 112,4 |
| VSR 2x + 120 fps | 11195 | 5744 | 4162 | 74 | 144 | 107,2 |
| Generativo 2x | 23232 | 22709 | — | 70 | 3 | 12,9 |
| Generativo 4x | 25608 | 25010 | — | 69 | 3 | 11,7 |
| Generativo 2x + 60 fps | 27727 | 23141 | 3769 | 74 | 3 | 21,6 |

Lectura:

- **El hilo principal (escalar e interpolar) es el freno en todos los casos.** Casi nunca espera al decodificador ni al codificador.
- La excepción es VSR 4x: el hilo que escribe al codificador pasó 4883 de 5677 ms escribiendo. Ahí frena el codificador (2880×5120).
- Escalar e interpolar van uno detrás del otro en el mismo hilo.
- La GPU en generativo: 81 a 87 % de uso. En los casos de VSR el dato de uso no vale: la corrida dura 2 a 5 s y el muestreo incluye el arranque.

CPU usada (núcleos de media durante la tubería, sumando la app y los dos ffmpeg): VSR 2x 3,1; VSR 4x 4,2; solo 60 fps 2,0; generativo 0,5 a 0,8. No incluye los procesos auxiliares de FRUC a 120 fps.

Con un video de 2560×1072 el reparto es el mismo (VSR 2x: 2403 de 3210 ms escalando).

## 2. Etapas de GPU a la vez

Bucles sin ffmpeg, 720×1280 a 1440×2560.

| Prueba | Resultado |
|---|---|
| VSR solo | 3,8 ms por fotograma (262 fps). En la tubería sube a 5,3 ms: comparte GPU con el codificador |
| Dos instancias de VSR en un proceso | Imposible: NGX devuelve `0xBAD00003` al crear la segunda |
| VSR en 1, 2 y 3 procesos a la vez | 267, 304 y 303 fps en total. 1,14x como mucho |
| VSR y FRUC a la vez (FRUC al tamaño de entrada) | 8,46 ms uno tras otro, 8,20 ms a la vez: 1,03x |
| VSR y FRUC a la vez (FRUC al tamaño de salida) | 13,33 ms frente a 13,13 ms: 1,02x |
| Generativo: 2 sesiones en 2 hilos | 14,8 frente a 15,0 fps: 1,01x |
| Generativo y FRUC a la vez | 78,8 ms frente a 71,2 ms: 1,11x (1,08x a 1280×1072) |

Conclusión: **la GPU hace estas tareas en serie.** Repartirlas en hilos o procesos apenas gana. Lo único con algo de margen es generativo con FRUC.

Hallazgo lateral: **FRUC solo funciona en el hilo que lo creó.** Llamado desde otro hilo, `NvOFFRUCProcess` devuelve el estado 16 y la instancia queda inválida. VSR sí admite otro hilo.

## 3. Codificador: formato de entrada

La tubería pide `-pix_fmt yuv420p` al codificador, que recibe NV12. ffmpeg convierte en CPU antes de entregar a NVENC, que acepta NV12 directamente.

| Tamaño | `yuv420p` | `nv12` |
|---|---|---|
| 1440×2560, 150 fotogramas | 167 fps, 1,14 s de CPU | 171 fps, 0,70 s de CPU |
| 2880×5120, 60 fotogramas | 45 fps, 2,08 s de CPU | 46 fps, 1,05 s de CPU |

Imagen decodificada idéntica (PSNR infinito) y el archivo sigue marcado como `yuv420p`. No da velocidad: el límite es NVENC. Libera CPU.

## 4. Imágenes

Una imagen, por etapa (2x, segunda pasada, con el núcleo ya creado):

| Imagen | Analizar | Leer | VSR | Generativo | Escribir PNG | JPG | WebP |
|---|---|---|---|---|---|---|---|
| 286×286 | 140 ms | 61 ms | 4 ms | 8 ms | 81 ms | 65 ms | 73 ms |
| 656×519 | 53 ms | 61 ms | 4 ms | 61 ms | 195 ms | 68 ms | 157 ms |
| 974×415 | 62 ms | 71 ms | 4 ms | 74 ms | 149 ms | 83 ms | 261 ms |
| 1024×1536 | 67 ms | 93 ms | 12 ms | 161 ms | 333 ms | 96 ms | 362 ms |

Con VSR la GPU es menos del 5 % del tiempo de una imagen. El resto es ffmpeg en CPU: analizar, leer y escribir. Cada llamada tiene un suelo de unos 55 ms, que es arrancar el proceso. (Los 140 ms de la primera fila son la primera llamada a `ffprobe` de la corrida.)

Lote: leer y escribir en varios hilos, el paso de GPU de uno en uno.

| Lote | 1 a la vez | 2 | 4 | 8 | 16 |
|---|---|---|---|---|---|
| 32 imágenes de 656×519, VSR | 8,60 s | 4,35 s | 2,26 s | 1,43 s (6,0x) | 1,89 s |
| 32 imágenes de 656×519, generativo | 9,76 s | 4,95 s | 2,54 s | 1,66 s (5,9x) | 8,46 s |
| 16 imágenes de 1024×1536, VSR | 12,51 s | 6,63 s | 3,50 s | 2,05 s (6,1x) | 6,99 s |

Ocho a la vez es lo mejor en este equipo; con 16 empeora. La app procesa hoy la cola de una en una.

## Sin medir

- La vista previa (montaje lado a lado y extracción de fotogramas).
- Añadir muchos archivos a la cola: cada uno lanza su análisis sin tope, y cada video se analiza tres veces.
- Otros equipos: con menos núcleos el número óptimo de imágenes a la vez será otro.
- El lote usó la misma imagen repetida; un lote real mezcla tamaños.
- Por qué 16 a la vez va peor (memoria, disco o GPU): no investigado.
- El uso de GPU en los casos cortos de VSR.
