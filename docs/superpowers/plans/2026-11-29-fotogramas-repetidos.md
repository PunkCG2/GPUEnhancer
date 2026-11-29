# Fotogramas repetidos — plan de implementación

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Objetivo:** donde la app genera fotogramas (tramos lentos de Editar, Mejorar a 60/120 fps), las copias de un fotograma no cuentan como fotogramas reales; los fotogramas del hueco se generan entre los dos reales que lo rodean.

**Arquitectura:** un detector puro (`CopyDetector`, el criterio de `mpdecimate` sobre NV12) y un planificador puro de huecos (`CopyGaps`) en `Interpolation\`. La etapa de lectura marca las copias; el bucle principal de `FfmpegPipePipeline` llama a `Skip()` en las copias y, al llegar el siguiente fotograma real, pide de una vez todas las fases del hueco. Por CPU, `mpdecimate` va antes de `minterpolate` en cada tramo.

**Tecnología:** C#/.NET 10, xUnit, ffmpeg (rawvideo NV12 por tuberías), FRUC en procesos auxiliares.

**Spec:** `docs\superpowers\specs\2026-11-29-fotogramas-repetidos-design.md`. Quien implemente lee la spec y este plan.

## Restricciones globales

- Copia = criterio de `mpdecimate` por defecto: `hi = 64*12`, `lo = 64*5`, `frac = 0.33`, bloques 8×8, planos Y, U y V, contra el **último fotograma conservado**.
- Como mucho `CopyGaps.MaxCopies` copias seguidas (2, o 1 si la tarea 1 lo decide). El mismo valor en FRUC y en CPU (`mpdecimate=max=N`).
- Número de fotogramas de salida, duración y audio: iguales que hoy.
- Sin tramos por CPU, un video sin copias da los mismos argumentos de ffmpeg y los mismos fotogramas que hoy.
- Sin interfaz nueva ni textos nuevos en la app.
- Comentarios en inglés, frases cortas, mismo estilo que el archivo. No borrar comentarios que sigan siendo ciertos.
- Pruebas en Release: `dotnet test tests\RtxEnhancer.Engine.Tests -c Release` (y Cli.Tests, App.Tests si se tocan). Clips sintéticos en una carpeta temporal propia, nunca bajo `tests\media`.
- Los subagentes no usan git; el modelo principal revisa y hace los commits.

## Puntos que vigilar en la revisión

1. Copias en los bordes de un tramo FRUC (primer fotograma, último, hueco que tocaría el final): la copia del primero se queda; ningún hueco pasa del final. Pruebas en las tareas 4 y 5.
2. Video que termina dentro de un hueco abierto: los fotogramas que faltan son copias del último real, y la cuenta de salida es la de hoy. Prueba en la tarea 5.
3. Plano fijo de 3 s seguido de un corte: el corte sigue siendo un corte (nada de transición lenta). Pruebas en las tareas 5 y 6.
4. Video sin copias por FRUC: mismas llamadas a `Push`/`Skip` con las mismas fases que hoy. Prueba en la tarea 5.
5. Orden "escalar primero": el detector compara los fotogramas decodificados (tamaño de entrada), no los escalados. Prueba en la tarea 5.

---

### Tarea 1: Medir el coste de los carriles (modelo principal, sin código que se quede)

Decide `MaxCopies`.

- [ ] **Paso 1:** prueba temporal (no se sube), o un programa de usar y tirar, que arranque `FrucLaneInterpolator.Start` con 11 carriles a 3840×2160 y a 1920×1080, con el trabajador real (`WorkerCommand` como lo construye la consola), y empuje 60 fotogramas pidiendo 11 fases por par. A 4K, con una sesión de escalado VSR abierta en el mismo proceso a la vez (escalar primero, 4x).
- [ ] **Paso 2:** anotar: tiempo de arranque de 3 frente a 11 carriles, memoria de GPU máxima (`nvidia-smi --query-gpu=memory.used --format=csv -lms 200`), memoria de los procesos, ms por par.
- [ ] **Paso 3:** decidir. `MaxCopies = 2` si el peor caso termina sin quedarse sin memoria y el arranque añade como mucho 2 s; si no, `MaxCopies = 1`. Medir también el arranque de una vista previa (1080p, 60 fps) con carriles frente al interpolador interno de hoy. Los números van al informe de cierre (tarea 7).

### Tarea 2: Las fases cuentan desde el último fotograma enviado

Hoy el instante pedido es `(_index - 1 + fase)`: relativo al fotograma anterior aunque se haya saltado. Con huecos, la fase tiene que ser relativa al último fotograma enviado con `Push`.

**Archivos:**
- Modificar: `src\RtxEnhancer.Engine\Interpolation\IFrameInterpolator.cs` (comentario de `Push` y `Skip`)
- Modificar: `src\RtxEnhancer.Engine\Interpolation\FrucLaneInterpolator.cs:226-262`
- Modificar: `src\RtxEnhancer.Engine\Interpolation\InProcessFrameInterpolator.cs:60-83`
- Pruebas: `tests\RtxEnhancer.Engine.Tests\FrucLaneInterpolatorTests.cs`, `InProcessFrameInterpolatorTests.cs`

**Interfaces:**
- Produce: `Push(frame, phases, destinations)`: cada fase en (0, 1) es la fracción del intervalo entre el último fotograma enviado y este. El instante de salida es `last + fase × (index − last)`, con `last` el índice del último `Push`. Sin `Skip` entre medias, es lo de hoy.

- Produce (`FrucLaneInterpolator`, añadido tras la medición de la tarea 1): un `Push` solo envía el fotograma a los carriles que tienen fase: el carril `i` se usa si `i < phases.Count`. Los demás no reciben nada. Un carril que se va a usar y cuyo último fotograma recibido no es el último enviado con `Push` se prepara primero. Se le manda la copia guardada de ese fotograma, con su marca de tiempo y sin salida (`outTimestampMs = NaN`, como hoy en los carriles sin fase). El interpolador guarda una copia del último fotograma enviado. Motivo medido: hoy cada carril recibe todos los fotogramas, y 11 carriles con 3 fases pedidas tardan 51,8 ms por par, frente a 20,4 ms con 3 carriles.

- [ ] **Paso 1: pruebas que fallan.**
  - `Phase_spans_the_skipped_frames`: `Push(f0, [])`, `Skip()`, `Skip()`, `Push(f3, [0.5])` → el trabajador falso recibe `outTimestampMs == 1500` (hoy 2500). La misma idea en el interpolador interno, con `FakeCore` registrando el instante que recibe.
  - `Phase_without_skips_is_unchanged`: `Push(f0)`, `Push(f1, [0.5])` → 500.
  - `Only_lanes_with_a_phase_get_the_frame`: 5 carriles; `Push(f0, [])`, `Push(f1, [0.5])`, `Push(f2, [0.5])` → solo el carril 0 recibe fotogramas (f0, f1, f2). Los carriles 1 a 4 no reciben ninguno.
  - `Idle_lane_is_primed_with_the_previous_frame`: lo mismo y después `Push(f3, [0.25, 0.5, 0.75])`. Los carriles 1 y 2 reciben primero f2 (marca de tiempo 2000, salida NaN) y luego f3 con su fase. El carril 0 recibe solo f3. Los bytes del fotograma de preparación son los de f2, aunque quien llama haya reutilizado ese buffer.
- [ ] **Paso 2:** ejecutar; fallan.
- [ ] **Paso 3:** implementar.
  - Guardar `_lastPushedIndex` en los dos interpoladores (se fija en cada `Push`, no en `Skip`) y calcular con él el instante de salida.
  - En `FrucLaneInterpolator`:
    - una copia del último fotograma enviado;
    - por carril, el índice de su último fotograma;
    - el envío y la preparación descritos arriba.
- [ ] **Paso 4:** suite del motor completa en Release; todo pasa.

### Tarea 3: `CopyDetector`

**Archivos:**
- Crear: `src\RtxEnhancer.Engine\Interpolation\CopyDetector.cs`
- Modificar: `tests\RtxEnhancer.Engine.Tests\VideoTestMedia.cs` (clips con copias)
- Pruebas: `tests\RtxEnhancer.Engine.Tests\CopyDetectorTests.cs`

**Interfaces:**
- Produce: `public static class CopyDetector { public static bool IsCopy(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> reference, int width, int height); }`. Ambos NV12 de `width × height` (pares), sin relleno.
- Produce en `VideoTestMedia`:
  - `string CopiesClip(string name, int seconds = 4)`: `testsrc2=size=320x240:rate=150/7` seguido de `fps=30`, libx264 `-crf 18`, yuv420p, con audio `sine`. Patrón de copias como el de `ivaaaaaa.mp4`.
  - `string StillThenCutClip(string name)`: 3 s de un fotograma fijo (`color` o `testsrc2` con `trim=end_frame=1,loop`) y luego 2 s de `testsrc2` en movimiento, a 30 fps.

Algoritmo, el de `libavfilter\vf_mpdecimate.c`:

```
para cada plano (Y: w×h; U y V: w/2×h/2, tomados del plano UV entrelazado de NV12, bytes pares y nones):
    t = (pw/16) * (ph/16) * 0.33        // entero, truncado
    c = 0
    para y = 0; y < ph-7; y += 4
        para x = 8; x < pw-7; x += 4      // x empieza en 8, como en ffmpeg
            d = SAD 8x8 en (x, y)
            si d > 768: devolver false    // no es copia
            si d > 320: c++; si c > t: devolver false
devolver true
```

- [ ] **Paso 1: pruebas que fallan.**
  - `Same_frame_is_a_copy`.
  - `One_block_over_hi_is_not_a_copy`: un bloque 8×8 de Y desplazado +13 por píxel (SAD 832 > 768).
  - `Chroma_change_alone_is_not_a_copy`: solo cambia V.
  - `Matches_mpdecimate_on_a_clip_with_copies`: sobre `CopiesClip`, los índices conservados por `ffmpeg -vf mpdecimate=max=2,showinfo` (pts → índice a 30 fps) coinciden con los de recorrer los fotogramas NV12 decodificados aplicando `IsCopy` contra el último conservado, con un máximo de 2 seguidas.
  - La misma comprobación sobre los 6 primeros segundos de `tests\media\ivaaaaaa.mp4` (`-t 6`).
- [ ] **Paso 2:** ejecutar; fallan porque `CopyDetector` no existe.
- [ ] **Paso 3:** implementar `IsCopy`, vectorizado con `Vector128`/`Vector256` donde se pueda. Si alguna comparación con ffmpeg no coincide, la referencia es ffmpeg.
- [ ] **Paso 4:** pruebas en verde. Anotar el tiempo de `IsCopy` a 1920×1080 y a 3840×2160 (media de 200 llamadas) para el informe.

### Tarea 4: `CopyGaps`, el planificador de huecos

**Archivos:**
- Crear: `src\RtxEnhancer.Engine\Interpolation\CopyGaps.cs`
- Pruebas: `tests\RtxEnhancer.Engine.Tests\CopyGapsTests.cs`

**Interfaces:**
- Consume: `IFrameSchedule`, `FrameSchedule`, `SpeedSchedule` (`Ranges`), `CopyDetector.IsCopy`.
- Produce:
  - `public sealed class CopyGaps(IFrameSchedule schedule, int maxCopies = CopyGaps.MaxCopies)`
    - `public const int MaxCopies = 2;` (o 1, según la tarea 1)
    - `int Lanes`: `(maxCopies + 1) × (schedule.Lanes + 1) − 1`.
    - `bool CanBeCopy(long k)`: `FrameSchedule` → `k >= 1`. `SpeedSchedule` → existe un tramo con `StartFrame < k < EndFrame`.
    - `IReadOnlyList<OutputFrame> Outputs(long a, long b)`: las salidas con `SourceIndex` en `[a, b)`, en orden, con `Phase = ((k − a) + fase) / (b − a)` y `SourceIndex = a`. Con `b == a + 1` es `schedule.ForSource(a)` tal cual.
  - `internal sealed class CopyMarker(CopyGaps gaps, int width, int height)`
    - `bool Next(ReadOnlySpan<byte> frame)`: decide para el siguiente fotograma decodificado (`k` interno, desde 0). Es copia si `CanBeCopy(k)`, quedan menos de `maxCopies` seguidas, y `IsCopy(frame, referencia)`. Si no es copia, copia el fotograma en su referencia privada y pone a cero la racha.

- [ ] **Paso 1: pruebas que fallan.**
  - `Lanes`: 30→60 da 5; 30→120 da 11; 24→60 da 8; `SpeedSchedule` 2x da 5 y 4x da 11 (con `maxCopies = 2`).
  - `Outputs(10, 11)` es igual que `ForSource(10)` (30→120).
  - `Outputs(10, 13)` en 30→60: 6 salidas, fases `0, 1/6, 2/6, 3/6, 4/6, 5/6`, índices consecutivos desde el de `ForSource(10)[0]`.
  - `Outputs` en un tramo 4x de un `SpeedSchedule` con `g = 2`: 8 salidas, fases `p/8`.
  - `CanBeCopy` en el tramo `[20, 30)`: 20 no, 21 a 29 sí, 30 no. En `FrameSchedule`: 0 no, 1 sí.
  - `CopyMarker`: con tres fotogramas iguales y luego uno distinto, y `maxCopies = 2`, da `false, true, true, false`. Con cuatro iguales seguidos: `false, true, true, false`; la tercera copia se conserva y pasa a ser la referencia.
  - `CopyMarker` fuera de un tramo: fotogramas iguales dan `false` y actualizan la referencia.
- [ ] **Paso 2:** ejecutar; fallan.
- [ ] **Paso 3:** implementar. `Outputs` itera `ForSource(k)` para `k` en `[a, b)`; aritmética en `double` solo al dar la fase.
- [ ] **Paso 4:** pruebas en verde; suite del motor completa.

### Tarea 5: Huecos en la tubería FRUC

**Archivos:**
- Modificar: `src\RtxEnhancer.Engine\Video\FfmpegPipePipeline.cs` (`ReadFrames`, bucle principal 285-325, `EmitSource`, `perPool`, elección del interpolador 156-180, `VideoResult`)
- Modificar: `src\RtxEnhancer.Engine\Video\VideoJob.cs:44-47`
- Modificar: `src\RtxEnhancer.Cli\Program.cs:214-221`
- Pruebas: `tests\RtxEnhancer.Engine.Tests\InterpolationPipelineTests.cs`, `FrucRangeFrameTests.cs`, `tests\RtxEnhancer.Cli.Tests`

**Interfaces:**
- Consume: `CopyGaps`, `CopyMarker` (tarea 4); `Push` con fases desde el último enviado (tarea 2).
- Produce: `VideoResult(..., long CopiesReplaced = 0)`, como último parámetro opcional. Cuenta las salidas de fase 0 que pasaron a ser fotogramas generados.

Comportamiento:
- Con `driver` no nulo, se crea `CopyGaps gaps = new(driver)`. Los carriles pasan a ser `gaps.Lanes`, también para `perPool` y para `InterpolatorFactory`. El interpolador interno ya no se usa en video, porque los carriles son siempre 3 o más. Las pruebas `Single_lane_in_process` y `Single_lane_ignores_worker` se reescriben: ahora piden trabajador. Explicar el cambio en el comentario de la prueba.
- `ReadFrames` recibe un `CopyMarker?` y una `ConcurrentQueue<bool>`. Por cada fotograma leído, encola `marker.Next(buffer)` **antes** de `full.Add`, sobre el fotograma decodificado: con "escalar primero" también, antes del escalado. Sin `driver`, no hay marcador ni cola.
- En el bucle principal, por cada fotograma `d` se desencola su marca:
  - **Copia:** `interpolator.Skip()`, `pools.Give(current)` y nada más.
  - **Real:** se aplica la regla de envío de hoy con las fases nuevas. `wanted` son las fases distintas de 0 de `gaps.Outputs(a, d)`, con `a` el último real; `next` es `PhasesOf(driver, d)`. Después se emite `gaps.Outputs(a, d)`: la fase 0 es el fotograma `a`, el resto son los producidos en orden. Por último, `a = d`.
- **Fin con hueco abierto:** las salidas de `[a, último]` se emiten como hoy se emite el último fotograma: la fase 0 es `a` y las demás son copias de `a`.
- Consola: la línea pasa a ser `Fotogramas interpolados: {I} ({R} repetidos por baja confianza, {C} copias del original sustituidas)`. Se muestra también cuando hay tramos lentos, no solo con `--fps`. El aviso del 10 % sigue usando solo `R`.

- [ ] **Paso 1: pruebas que fallan**, con el interpolador falso de `Frame_sequence` registrando cada `Push` (fases) y cada `Skip`:
  - `Copies_are_skipped_and_the_gap_is_interpolated`: `CopiesClip` a 60 fps. Cada copia marcada da un `Skip`. El `Push` que cierra un hueco de `g` intervalos pide `2g − 1` fases. La cuenta de fotogramas de salida es la de hoy (`OutputCount`). `CopiesReplaced` es igual al número de copias.
  - `Clean_clip_pushes_as_before`: un clip sin copias (`testsrc2` a 30 fps) da la misma secuencia de `Push`/`Skip` y fases que la tubería sin detector. Para comparar, se fija el orden de llamadas esperado desde `FrameSchedule`.
  - `Copy_on_first_frame_of_a_range_stays` y `Gap_does_not_pass_the_range_end`: en `FrucRangeFrameTests`, tramo 2x sobre `CopiesClip` con una copia en `StartFrame` y otra en `EndFrame`. Ninguna de las dos se salta, y la cuenta coincide con `SpeedSchedule.OutputCount`.
  - `Open_gap_at_the_end_repeats_the_last_real_frame`: un clip que acaba en 2 copias. La cuenta de salida es la de hoy, y las últimas salidas son el buffer del último real.
  - `Still_then_cut_has_no_long_gap`: `StillThenCutClip` a 60 fps. Ningún `Push` pide más de `gaps.Lanes` fases. Tras el corte, el primer `Push` tiene como mucho `2 × (MaxCopies + 1) − 1` fases.
  - `Upscale_first_marks_decoded_frames`: mismo resultado de marcas con `Order = UpscaleFirst` y escalado 2x que sin escalado.
  - Consola: la línea de salida contiene `copias del original sustituidas`.
- [ ] **Paso 2:** ejecutar; fallan.
- [ ] **Paso 3:** implementar como se describe arriba. `EmitSource` pasa a tomar la lista de `gaps.Outputs(a, d)` en vez de `ForSource(k)`.
- [ ] **Paso 4:** suites del motor, consola y app en Release; todo pasa.

### Tarea 6: `mpdecimate` en los tramos por CPU

**Archivos:**
- Modificar: `src\RtxEnhancer.Engine\Video\FfmpegArguments.cs:89-113` (`CpuPiece`)
- Pruebas: `tests\RtxEnhancer.Engine.Tests\EditArgumentsTests.cs`, `EditFrameCountTests.cs`

**Interfaces:**
- Consume: `CopyGaps.MaxCopies`.
- Produce: en tramos de `length >= (CopyGaps.MaxCopies + 1) * MinInterpolatedFrames` fotogramas, la pieza es `{trim},mpdecimate=max={MaxCopies},minterpolate=...`, y el resto queda igual. Los tramos más cortos no cambian.

- [ ] **Paso 1: pruebas que fallan.**
  - Argumentos: un tramo CPU de 30 fotogramas contiene `mpdecimate=max=2,minterpolate=`. Uno de 4 fotogramas no contiene `mpdecimate`. Un trabajo sin tramos CPU da exactamente los argumentos de hoy (texto igual).
  - Real, con ffmpeg: `CopiesClip`, tramo CPU 2x de 1 a 2 s.
    - El video sale con `Factor × longitud` fotogramas en el tramo, y en total la cuenta de hoy.
    - Video y audio duran lo mismo, al milisegundo, como en las pruebas de M21.
    - Al pasar la salida por `mpdecimate` se quitan 0 fotogramas dentro del tramo.
  - Real: `StillThenCutClip`, tramo CPU 2x de 2,5 a 3,5 s (cruza el corte). El fotograma justo antes del corte y el justo después difieren tanto como en el original (SAD medio del plano Y a menos de un 10 % del original). No hay transición.
- [ ] **Paso 2:** ejecutar; fallan.
- [ ] **Paso 3:** implementar.
- [ ] **Paso 4:** suite del motor completa en Release.

### Tarea 7: Comprobación real y cierre (modelo principal)

- [ ] **Paso 1:** GPU real, por consola:
  - `CopiesClip` y `ivaaaaaa.mp4` a 60 y 120 fps, y con tramos 2x y 4x por FRUC y por CPU.
  - Cuentas de fotogramas y duraciones iguales que antes del cambio.
  - `mpdecimate` sobre las salidas, dentro de las partes generadas: 0 copias.
- [ ] **Paso 2:** velocidad de Mejorar a 60 fps (1080p) con `asign.mp4`, antes y después. Arranque de una vista previa a 60 fps, antes y después.
- [ ] **Paso 3:** clips para que el usuario los mire, en `tests\media\out\m22\`:
  - `ivaaaaaa.mp4` con un tramo 2x y otro 4x, por CPU y por FRUC, antes y después.
  - `ivaaaaaa.mp4` en Mejorar a 60, antes y después.
- [ ] **Paso 4:** `docs\m22-cierre.md` con lo medido (tareas 1, 3 y 7), lo comprobado y lo que no. Suites completas al cierre.
