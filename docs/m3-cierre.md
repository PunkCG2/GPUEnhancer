# M3 — Cierre

Fecha: 2026-11-20. Equipo: RTX 5070 Ti 16 GB, driver 621.14.

## Qué quedó hecho

- Núcleo: interpolación de fotogramas con NVIDIA FRUC (`gpuenh_fruc_*`), RGBA y NV12, instante de salida libre. `gpuenh.h` solo creció.
- Motor: planificación exacta de fotogramas (`FrameSchedule`), interpolador con procesos auxiliares (`FrucLaneInterpolator`) detrás de la interfaz sustituible `IFrameInterpolator`, e integración en la tubería de video.
- Consola: `--fps 60|120`, `--order interp-first|upscale-first`, `--no-upscale`, y la orden interna `fruc-worker`.

```
gpuenh video <entrada> [...] [--fps 60|120] [--order interp-first|upscale-first] [--no-upscale]
```

## Hallazgos que cambiaron el diseño

Medidos antes de planificar (`spikes/fruc_multi`, `spikes/fruc_frac`):

1. FRUC da un solo fotograma interpolado por par de fotogramas reales.
2. Dos instancias de FRUC en un mismo proceso no funcionan; en procesos distintos, sí.
3. El instante de interpolación es libre y se respeta.

De ahí el diseño: un proceso auxiliar ("carril") por cada fotograma interpolado que puede caer dentro de un mismo par. 30 → 60 usa un carril; 30 → 120, tres; 24 → 60, dos. Cada carril recibe los mismos fotogramas reales y pide un instante distinto. Todo fotograma interpolado sale de dos fotogramas reales, nunca de otro interpolado.

## Pruebas

Compilación limpia desde cero y ejecución por el modelo principal:

| Conjunto | Resultado |
|---|---|
| Nativas del núcleo (GPU real) | 41 de 41 |
| Motor (sin GPU) | 164 de 164 |
| Consola y extremo a extremo (GPU real) | 87 de 87 |

Una advertencia de compilación, en código de pruebas (`FakeFruc.cs`, parámetro sin usar). Ninguna en el producto.

Precisión de la interpolación en el núcleo, contra un patrón del que se conoce el fotograma exacto en cualquier instante:

| Prueba | Error cuadrático medio |
|---|---|
| Punto medio frente al fotograma real en ese instante | 0,008 (frente a 7,9 contra cada vecino) |
| Fracción 0,25 | 0,40 frente al instante correcto; 5,6 frente al contrario |
| Fracción 0,75 | 0,39 frente al correcto; 10,6 frente al contrario |
| NV12, punto medio | luminancia 0,003; croma dentro de 0,1 |

## Videos del usuario

| Trabajo | Salida | Tiempo total | Velocidad | Repetidos por FRUC |
|---|---|---|---|---|
| `asco.mp4` a 60 fps | 640×360, 59,94 fps, 12 886 fotogramas | 36 s | 394 fps | 137 de 6442 (2,1 %) |
| `asco.mp4` a 120 fps | 640×360, 119,88 fps, 25 772 fotogramas | 71 s | 380 fps | 411 de 19 326 (2,1 %) |
| `asco.mp4` 2x + 60 fps, interpolar primero | 1280×720, 59,94 fps | 62 s | 221 fps | 137 (2,1 %) |
| `asco.mp4` 2x + 60 fps, escalar primero | 1280×720, 59,94 fps | 64 s | 213 fps | 303 (4,7 %) |
| `Fortnite.mp4` a 60 fps | 2560×1072, 60 fps, 312 fotogramas | 12 s | 34 fps | 0 de 155 |

Comprobado con `ffprobe` en todos: número de fotogramas exactamente el doble o el cuádruple, duración idéntica a la del original (215,063 s en `asco`), audio presente. `asco.mp4` es de 29,97 fps, así que sale a 59,94 y 119,88: el doble y el cuádruple exactos, conservando todos los fotogramas originales.

Salidas en `tests/media/out/`.

## Orden: interpolar primero o escalar primero

Para `asco.mp4` 2x + 60 fps:

| | Interpolar primero | Escalar primero |
|---|---|---|
| Tiempo | 62 s | 64 s |
| Fotogramas que FRUC repitió | 137 (2,1 %) | 303 (4,7 %) |

Mismo fotograma interpolado en ambos órdenes: `tests/media/out/asco_order_compare.png`. PSNR entre los dos, 39,4 dB: muy parecidos.

Recomendación: **interpolar primero** como valor por defecto. Igual de rápido en este caso y con la mitad de repeticiones; además FRUC cuesta mucho más a resolución alta (M0: 23 ms por fotograma en 4K frente a 8 ms en 1080p), así que la diferencia de velocidad crece con el tamaño de salida. La decisión final es del usuario, a la vista.

## Calidad objetiva de la interpolación

Método: de un tramo de 20 s se quita un fotograma de cada dos, se reconstruyen los quitados, y se comparan con los originales. Es una prueba más dura que el uso real, porque el movimiento entre fotogramas es el doble.

Referencias: duplicar el fotograma anterior (lo que hace un reproductor sin interpolación), mezcla simple de vecinos, e interpolación con compensación de movimiento por CPU de ffmpeg (`minterpolate mci`).

| Clip | Método | VMAF | SSIM | PSNR |
|---|---|---|---|---|
| `asco` | Duplicar | 75,3 | 0,956 | 31,7 dB |
| `asco` | Mezcla simple | 79,8 | 0,966 | 32,9 dB |
| `asco` | **FRUC** | **81,7** | 0,966 | 32,5 dB |
| `asco` | ffmpeg `mci` (CPU) | 84,2 | 0,972 | 33,2 dB |
| `Fortnite` | Duplicar | 79,0 | 0,927 | 30,4 dB |
| `Fortnite` | Mezcla simple | 79,2 | 0,937 | 32,6 dB |
| `Fortnite` | **FRUC** | **79,9** | 0,937 | 32,3 dB |
| `Fortnite` | ffmpeg `mci` (CPU) | 81,6 | 0,946 | 33,5 dB |

Lectura honesta:
- FRUC mejora con claridad sobre duplicar fotogramas en `asco` (VMAF +6,4) y poco en `Fortnite` (+0,9).
- FRUC queda por encima de la mezcla simple en VMAF, y algo por debajo en PSNR. PSNR premia la mezcla porque promediar reduce el error numérico aunque produzca imágenes dobles; VMAF penaliza esas imágenes dobles.
- FRUC queda por debajo de la interpolación por CPU de ffmpeg en las tres métricas (VMAF −2,5 y −1,7). A cambio, FRUC procesa a cientos de fotogramas por segundo y `mci` a unos pocos.
- La muestra de `Fortnite` es pequeña (76 fotogramas) y parte de un video de fps variables normalizado, con fotogramas duplicados.
- Ninguna métrica sustituye a verlo en movimiento.

Sobre el contenido difícil: con un video de zoom fractal (`mandelbrot`), el fotograma interpolado quedó mucho más cerca de un vecino que del punto medio real. Se comprobó pasando los mismos fotogramas directamente a la biblioteca de NVIDIA: mismo resultado (33,7 / 29,0 / 27,8 dB frente a 33,9 / 29,7 / 28,7 dB por nuestra tubería). Es comportamiento de FRUC con ese contenido, no un defecto del motor.

## Correcciones durante el hito

Dos defectos del motor, encontrados y corregidos por el modelo principal (una ronda de corrección de la tarea 2):

1. **Carril registrado dos veces.** `FrucLaneInterpolator` añadía cada carril a su lista dos veces; el mismo proceso recibía cada fotograma por duplicado y a la vez, y la ejecución se colgaba.
2. **Cancelación durante el arranque.** Si la cancelación llegaba mientras los procesos aún arrancaban, no encontraba nada que matar y no se reintentaba; el decodificador quedaba bloqueado en una tubería sin lector. El defecto existía en teoría desde M2; el arranque más largo de M3 lo hizo visible.

Tras corregir: 164 de 164, tres pasadas seguidas con límite de tiempo.

Incidencia de proceso: el subagente del motor dejó cinco procesos colgados (su ejecución de pruebas), intentó matarlos, el sistema de permisos lo denegó, y pidió al modelo principal que lo hiciera. El modelo principal no lo hizo por encargo del subagente y lo comunicó al usuario. Los procesos terminaron al detener al subagente. Desde entonces toda ejecución de pruebas lleva `--blame-hang-timeout`.

## Desviaciones aceptadas respecto al plan

1. `OutputCount` usa techo en lugar de redondeo: el número de fotogramas de salida debe coincidir con los que realmente caben en la duración (25 → 60 con un solo fotograma real: caben 3, no 2).
2. Los carriles usan marcas de tiempo de 1000 ms por fotograma en lugar del intervalo real. Comprobado después que la escala no altera el resultado (mismos valores con 1, 33 y 1000 ms).
3. FRUC recibe NV12 directamente. El plan lo daba por no verificado; las pruebas del núcleo lo verificaron.
4. FRUC usa texturas propias y copia a las compartidas con la biblioteca; `ColorConverter` no se modificó.
5. La línea `Listo:` informa la velocidad de proceso, como en M2, no los fps de salida.
6. La comprobación de procesos huérfanos en las pruebas de consola cuenta solo `ffmpeg` y `gpuenh`.
7. Dos subagentes no ejecutaron el estado "prueba en rojo" antes de implementar.

## Límites conocidos

- **Arranque de los carriles:** unos 3 s por proceso auxiliar, y arrancan uno tras otro. Un clip de 2 s a 120 fps tarda 13 s, casi todo arranque. En videos largos no pesa (`asco` a 120 fps: 380 fps de régimen). Mejoras posibles: arrancarlos en paralelo, y no inicializar VSR dentro del auxiliar, que solo necesita FRUC.
- **Video de alta resolución sin escalar:** `Fortnite.mp4` (2560×1072) a 60 fps va a 34 fps. Cada fotograma viaja por tubería al auxiliar y vuelve.
- **Fuentes de fps variables:** se normalizan a fps constantes antes de interpolar, lo que deja fotogramas duplicados; entre dos duplicados no hay movimiento que interpolar. Interpolar con las marcas de tiempo originales sería una mejora posterior.
- **Fracciones distintas de 0,5** (120 fps, razones no enteras) añaden un error pequeño propio de FRUC: entre dos fotogramas idénticos, 0,5 devuelve el exacto y 0,25 / 0,75 uno a 43–52 dB.
- **Fuentes a 24 o 25 fps llevadas a 60:** casi todos los fotogramas de salida son interpolados (solo coincide uno de cada cinco o doce). Funciona y la duración se conserva, pero la calidad depende más de FRUC que en el caso 30 → 60.
- **Procesos `nvngx_update` de NVIDIA:** la biblioteca de VSR los lanza y viven unos segundos tras cada ejecución. A los 4 s no quedaba ninguno.
- **Hardware:** FRUC no funcionará en GPU posteriores a la serie 50 (aviso de NVIDIA). `IFrameInterpolator` permite sustituirlo.
- Solo se probó en la RTX 5070 Ti.

## Proceso

Cuatro subagentes Haiku: uno de prueba de riesgo, núcleo y motor en paralelo, consola después. Revisión por el modelo principal. Una ronda de corrección, hecha por el modelo principal.
