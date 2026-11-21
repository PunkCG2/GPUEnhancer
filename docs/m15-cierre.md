# M15 — Cierre: imágenes en paralelo y mapa completo de rendimiento

Fecha: 2026-11-21. Equipo: RTX 5070 Ti 16 GB, driver 621.14, 16 procesadores lógicos, Windows 11.
Sin plan aparte; hecho por el modelo principal. Código de las mediciones: `spikes\opt2\`. Mediciones anteriores de esta pasada: `docs\m14-cierre.md` y `docs\paralelismo-conclusiones.md`.

## Qué se hizo

**1. La cola procesa varias imágenes a la vez.**

- La app lanza hasta 8 imágenes a la vez (la mitad de los procesadores lógicos, 8 como máximo). Leer y escribir van en paralelo; el paso de GPU, de una en una.
- Un video siempre va solo: espera a que terminen las imágenes en curso, y las imágenes que le siguen esperan a que termine él.
- Los nombres de salida se siguen fijando en el orden de las filas.
- Una imagen grande ocupa más sitio: un cupo por cada 32 megapíxeles de resultado. Una de 8192×8192 ocupa 3 de los 8.
- Cancelar detiene todas las que estén en curso. Una que falla no detiene a las demás.
- Una imagen añadida durante el lote empieza en cuanto hay sitio (se mira cada 100 ms).

Piezas: `WeightedGate` (puerta con cupos, lógica pura), `EnhancerService` (video, vista previa, arranque y cierre toman todos los cupos; una imagen toma los suyos), `ImageProcessor` (cerrojo en el paso de GPU), `QueueViewModel` (reparto de filas).

**2. Tope de análisis simultáneos al añadir archivos.** Uno por procesador lógico. Sin tope, cada archivo bloqueaba un hilo del grupo compartido y analizar 120 archivos tardaba unos 9,7 s; ahora, unos 1,7 s.

## Lotes reales en la app

Tiempo total de `RtxEnhancer.exe --selftest`, que incluye unos 3,5 s de arranque.

| Lote | Antes | Ahora | Mejora | Memoria máxima antes | ahora |
|---|---|---|---|---|---|
| 1 imagen pequeña, VSR 2x | 4,36 s | 3,81 s | — | 228 MB | 287 MB |
| 36 imágenes mezcladas, VSR 2x | 16,64 s | 6,51 s | 2,6x | 452 MB | 990 MB |
| 36 imágenes mezcladas, generativo 2x | 16,82 s | 7,66 s | 2,2x | 765 MB | 984 MB |
| 120 imágenes pequeñas, VSR 2x | 36,44 s | 9,53 s | 3,8x | 349 MB | 438 MB |
| 12 imágenes de 1024×1536, VSR 4x | 31,39 s | 9,23 s | 3,4x | 1116 MB | 2706 MB |
| 12 imágenes de 1024×1536, generativo 4x | 23,32 s | 8,43 s | 2,8x | 1292 MB | 2941 MB |

Solo la fase de proceso, sin arranque ni análisis: 120 pequeñas en 3,6 s (30 ms cada una); 36 mezcladas en 1,7 s (47 ms cada una).

La memoria es la suma de la app y sus procesos de ffmpeg. Sube porque hay más imágenes en vuelo.

## Mapa de rendimiento: dónde está cada cosa y cuánto queda

### Imágenes

| Medida | Resultado |
|---|---|
| Una imagen de 656×519 a 2x | analizar 53 ms, leer 61 ms, VSR 4 ms, escribir PNG 195 ms |
| Parte de GPU con VSR | menos del 5 % |
| Suelo de cada llamada a ffmpeg o ffprobe | 41 a 56 ms: es arrancar el proceso |
| Analizar un archivo | dos llamadas a `ffprobe`: 52 ms y 51 ms |
| Solo leer y escribir, 8 y 12 a la vez | 5,4x y 6,1x |
| 16 a la vez | 1,1x: se agota el grupo de hilos (cada trabajo bloquea hilos mientras ffmpeg corre). No es memoria ni GPU: pasa igual sin GPU |
| 12 a la vez dentro de la app | peor e irregular (36 mezcladas: 5,8 s de proceso frente a 2,0 s con 8). Se dejó en 8 |

Queda por ganar, sin implementar:

- **Una sola llamada a `ffprobe` por archivo** en vez de dos: la mitad del tiempo de análisis.
- **Más de 8 a la vez** con hilos propios en lugar del grupo compartido: la prueba suelta dio 7,1x con 12 frente a 5,9x con 8. Sin comprobar en la app.
- **Leer y escribir sin arrancar ffmpeg** (códecs de Windows): quitaría el suelo de unos 50 ms por llamada. Sin medir.

### Video con VSR

En régimen estable (clip de 107 s, 720×1280), sin contar el arranque:

| Caso | fps | Uso de GPU | Codificador | Potencia |
|---|---|---|---|---|
| VSR 2x | 208,0 | 76 % | 43 % | 175 W |
| VSR 4x | 59,5 | 46 % | 50 % | 102 W |
| Solo 60 fps | 356,5 | 53 % | 18 % | 73 W |
| Solo 120 fps | 302,1 | 61 % | 14 % | 78 W |
| VSR 2x + 60 fps | 139,5 | 65 % | 25 % | 138 W |
| VSR 2x + 120 fps | 126,1 | 69 % | 22 % | 135 W |

- El hilo que escala e interpola es el freno; decodificador y codificador casi no hacen esperar (salvo VSR 4x, donde frena el codificador).
- **El techo está cerca.** VSR solo, sin tubería: 262 fps. Tres procesos de VSR a la vez: 303 fps en total. La tubería da 208. Lo máximo que queda son unos 95 fps (1,45x) y exigiría rehacer el transporte; la prueba todo en GPU (`camino-c-conclusiones.md`) no lo consiguió.
- VSR y FRUC a la vez: 1,00x a 1,03x. NGX no admite dos instancias de VSR en un proceso. FRUC solo funciona en el hilo que lo creó.
- **Los clips cortos rinden menos:** el mismo caso VSR 2x dio 141 fps en un clip de 10 s y 208 en uno de 107 s.

### Video con el modelo generativo

| Caso | fps | Uso de GPU | Potencia |
|---|---|---|---|
| Generativo 2x | 13,7 | 91 % | 247 W |
| Generativo 2x + 60 fps | 23,2 | 84 % | 221 W |

La GPU es el límite. Queda, sin implementar:

- Generativo y FRUC a la vez: 1,08x a 1,11x.
- Tamaños intermedios (3x) reducidos en la GPU: 25 a 47 % menos por fotograma.
- Otros motores de inferencia (TensorRT, CUDA): sin probar; exigen descargas grandes.

### Codificador

Pedir `nv12` en vez de `yuv420p`: imagen idéntica y misma velocidad, con la mitad de CPU en el proceso del codificador (2,08 s frente a 1,05 s a 2880×5120). Sin implementar.

### Vista previa

| Caso | Tiempo |
|---|---|
| Imagen pequeña, VSR | 240 ms |
| Imagen de 1024×1536, VSR | 323 ms |
| Imagen de 1024×1536, generativo | 387 ms (1000 ms la primera vez) |
| Video 640×360, VSR, clip de 5 s | 1,5 s |
| Video 720×1280, VSR, clip de 2,7 s | 1,8 s |
| Video 720×1280, VSR + 60 fps | 3,2 s |
| Video 720×1280, VSR + 120 fps | 6,1 s |
| Video 720×1280, generativo | 7,0 s |
| Video 2560×1072, VSR + 60 fps, clip de 0,8 s | 2,5 s |
| Extraer un fotograma de un video | 224 ms |

La vista previa de video hace tres trabajos: la mitad original y la procesada (a la vez), y después un montaje lado a lado que vuelve a codificar todo. Medido con ffmpeg solo, al tamaño real de la vista previa (1080×1920): mitad original 623 ms, montaje 909 ms. Con el preset más rápido el montaje baja a 513 ms. Sin implementar.

### Arranque

| Medida | Tiempo |
|---|---|
| Ventana visible | 0,77 a 0,91 s |
| Lista para procesar | 3,6 a 3,7 s |
| Arranque del servicio (núcleo, comprobación de FRUC y de ffmpeg) | 2,98 s |

De esos 3 s, unos 2,4 son NGX y no dependen de la app (`ngx-arranque-conclusiones.md`).

## Resumen del alcance

| Área | Estado | Lo que queda, medido |
|---|---|---|
| Lotes de imágenes | Hecho: 2,2x a 3,8x | Una llamada de análisis en vez de dos; más de 8 a la vez con hilos propios |
| Añadir muchos archivos | Hecho: 9,7 s a 1,7 s en 120 archivos | Una llamada de análisis en vez de dos |
| Generativo en video | Hecho en M14: 1,6x a 2x | 3x en GPU (25–47 %); con FRUC a la vez (8–11 %) |
| VSR en video | Cerca del techo | Hasta 1,45x teórico, con un rediseño que ya se probó sin éxito |
| Interpolación | Cerca del techo | Nada medido que gane |
| Codificador | Sin cambio | Media CPU menos con `nv12` |
| Vista previa de video | Sin cambio | Unos 0,4 s menos con un montaje más rápido |
| Arranque | Sin cambio | Nada: lo fija NGX |

## Hallazgo sobre la prueba inestable

`FrucLaneInterpolatorTests.Cancel_during_startup` llevaba dos fallos sin causa. Al añadir una prueba que bloqueaba hilos del grupo compartido, falló junto con `Lanes_start_in_parallel` (2,3 s y 7,0 s). Al pasar esa prueba a hilos propios, el conjunto pasó tres veces seguidas. **Causa probable: el grupo de hilos saturado por otras pruebas que corren a la vez.** Reproducido una vez; no es una demostración.

## Pruebas

| Conjunto | Resultado |
|---|---|
| Motor | 370 de 370 (tres corridas) |
| Lógica pura de la app | 128 de 128 |
| Consola (GPU real) | 94 de 94 |
| App (GPU real) | 224 de 224 |

Nativas del núcleo y lanzador: su código no cambió; no se repitieron.

Nuevas: puerta con cupos (9); cola con varias imágenes a la vez (7: arranque conjunto y relevo, video solo, cancelar, fallo aislado, nombres, progreso, fila añadida); servicio con GPU real (lote de 12 mezclando métodos, mismo archivo que procesando sola, cancelar sin dejar restos, cupos por tamaño); motor (el paso de GPU nunca se solapa).

## Sin medir o sin comprobar

- Otros equipos. Con menos procesadores el número de imágenes a la vez baja solo (la mitad de los lógicos), pero no se probó.
- Memoria con 8 imágenes muy grandes a la vez: lo más pesado medido fueron 12 de 1024×1536 a 4x (2,9 GB). Los cupos por tamaño no se ejercitaron con imágenes reales de más de 32 megapíxeles.
- La cola con imágenes y videos mezclados en la app real: solo en pruebas con el servicio simulado.
- La interfaz durante un lote en paralelo (varias filas "en proceso" a la vez): no vista en pantalla.
- La consola (`rtxenh`) procesa un archivo por orden: no cambia.
- La comprobación de filas añadidas cada 100 ms: funciona en la prueba; su coste no se midió.
