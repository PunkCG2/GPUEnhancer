# M22 — Fotogramas repetidos: cierre

Fecha: 2026-11-29. Rama `m22-fotogramas-repetidos`, sin unir a `main`. Diseño: `docs\superpowers\specs\2026-11-29-fotogramas-repetidos-design.md`. Plan: `docs\superpowers\plans\2026-11-29-fotogramas-repetidos.md`.

## Qué cambia

Donde la app genera fotogramas, las copias de un fotograma ya no cuentan como fotogramas reales. Esto vale para los tramos lentos de Editar, por CPU y por FRUC, y para Mejorar a 60 o 120 fps. Los fotogramas del hueco se generan entre el último fotograma real y el siguiente, en su instante correcto. Es automático y no tiene ajuste.

- **Detector** (`CopyDetector`): el criterio de `mpdecimate` sobre NV12, con bloques de 8×8 en Y, U y V, y `hi = 768`, `lo = 320`, `frac = 0.33`. Compara con el último fotograma conservado. Como mucho cuenta 2 copias seguidas (`CopyGaps.MaxCopies`). Marca los mismos fotogramas que `ffmpeg -vf mpdecimate=max=2` en un clip sintético y en `ivaaaaaa.mp4`.
- **FRUC:** la copia se salta. El fotograma real siguiente pide de una vez todas las fases del hueco (`CopyGaps.Outputs`). Las fases cuentan desde el último fotograma enviado, no desde el anterior.
- **Carriles:** el carril 0 interpola dentro de la app, como antes de M22. Los carriles extra solo se usan en los huecos: un carril sin fase no recibe nada, y se prepara con el último fotograma cuando vuelve a hacer falta.
- **CPU:**
  - En los tramos de 9 fotogramas o más, `mpdecimate=max=2` va antes de `minterpolate`.
  - Cada tramo lee 6 fotogramas más allá de su final, que luego se recortan. Así sus últimos fotogramas se interpolan y no salen clonados. Esto arregla también el fotograma clonado al final de cada tramo que ya existía antes de M22.
- **Consola:** la línea dice `Fotogramas interpolados: I (R repetidos por baja confianza, C copias del original sustituidas)`. Sale también con tramos lentos.

## Medido (RTX 5070 Ti, 16 GB)

**Carriles** (tarea 1):

| Caso | Arranque | Memoria de GPU |
|---|---|---|
| 1080p, 3 carriles | 0,5 s | +1,3 GB |
| 1080p, 11 carriles | 1,1 s | +4,8 GB |
| 4K, 11 carriles, con VSR abierto | 1,35 s | 12,5 de 16 GB |

El peor caso cabe y el arranque añade unos 0,8 s, así que se queda el límite de 2 copias. **Con una tarjeta de 8 GB, 4K con fotogramas añadidos no cabría.** No se ha probado.

**Detector:** en el peor caso, con dos fotogramas iguales que se recorren enteros, tarda 2,7 ms a 1080p y 12,8 ms a 4K. Corre en el hilo de lectura, a la vez que la GPU.

**`ivaaaaaa.mp4`** (30 fps, repite 2 de cada 7). Copias que quedan en las partes generadas (`mpdecimate` sobre la salida):

| Caso | Antes | Ahora |
|---|---|---|
| Mejorar a 60 fps, todo el video | 297 de 1062 | 6 de 1062 |
| Tramo 2x, FRUC | 15 de 60 | 0 |
| Tramo 4x, FRUC | 10 de 120 | 0 |
| Tramo 2x, CPU | 19 de 60 | 0 |
| Tramo 4x, CPU | 39 de 120 | 0 |

El número de fotogramas de salida es el mismo que antes en todos los casos.

**Velocidad** (consola, sin escalado):

| Caso | Antes | Ahora |
|---|---|---|
| `asign.mp4` a 60 fps (576×1024, 2022 fotogramas) | 8,1–9,3 s | 9,4–9,7 s |
| `asign.mp4` a 120 fps | 19,0 s | 19,8 s |
| 1 s de `asign.mp4` a 60 fps (como una vista previa) | 1,1 s | 1,8 s (arranque de los carriles) |
| `ivaaaaaa.mp4` a 60 fps | 3,4 s | 5,3 s (hay más fotogramas que generar) |

**Primer intento:** todos los carriles en procesos auxiliares, uno por carril. `asign.mp4` a 60 fps pasó a 11,9 s (+30 %). Se arregló volviendo a interpolar el carril 0 dentro de la app (tarea 8).

**Video sin copias** (`testsrc2` 1280×720 a 60 fps): la salida es idéntica a la de antes (PSNR de Y infinito).

**`asign.mp4`:** `mpdecimate` toma 51 de sus 2022 fotogramas por copias, aunque el original no repite fotogramas. Son instantes casi quietos. El diseño lo acepta: se genera un fotograma entre dos casi iguales.

## Comprobado

- Suites en Release al cierre: motor 688, consola 213, app 426, lógica 179. Todas pasan, 0 fallos.
- Pruebas nuevas:
  - el detector frente a `mpdecimate`;
  - el planificador de huecos;
  - las fases a través de fotogramas saltados;
  - los carriles alimentados solo con fase;
  - la tubería: copias saltadas, clip limpio igual que antes, bordes de tramo, hueco abierto al final, plano fijo y corte, escalar primero;
  - tramos por CPU sin copias y sin clones al final;
  - el corte que sigue siendo un corte;
  - el intérprete híbrido.

## Sin comprobar

- **Que el usuario vea los clips:** `tests\media\out\m22\`, cada uno en versión `_before` y `_after`:
  - `ivaaaaaa_60`: Mejorar a 60 fps.
  - `ivaaaaaa_slow_fruc`: tramos 1–2 s a 2x y 3–4 s a 4x por FRUC, los primeros 6 s.
  - `ivaaaaaa_slow_cpu`: lo mismo por CPU.
- La app en pantalla con estos cambios. La vista previa tarda unos 0,7 s más en empezar.
- Una tarjeta de 8 GB a 4K.
- `CopiesReplaced` no se muestra en la app, solo en la consola. El diseño no pedía interfaz nueva.

## Pendiente

- El escalado de las copias, con "escalar primero", se sigue haciendo aunque la copia se descarte. Ahorraría tiempo con el generativo.
