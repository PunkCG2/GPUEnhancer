# M6 — FRUC: arranque rápido y carril interno: plan de implementación

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Quitar los 6 a 12 segundos de arranque que hoy paga todo trabajo con `--fps`, y evitar el viaje por tubería de cada fotograma cuando basta un fotograma interpolado por par.

**Architecture:** (1) El núcleo permite crear una sesión sin inicializar VSR; los procesos auxiliares de FRUC la usan. (2) Cuando el plan de fotogramas necesita un solo carril, la interpolación se hace dentro del proceso principal con `ICore.CreateFruc`, sin proceso auxiliar. (3) Cuando hacen falta varios carriles, arrancan a la vez. (4) La tubería deja de lanzar un proceso de comprobación antes de cada trabajo.

**Tech Stack:** C++17 (núcleo), C# / .NET 10 (motor), xUnit.

**Spec:** `docs/superpowers/specs/2026-11-20-rtx-enhancer-design.md` secciones 10 y 11; mediciones de abajo.

## Mediciones que motivan el plan (2026-11-20, RTX 5070 Ti)

| Medida | Valor |
|---|---|
| `rtxenh_session_create` (Direct3D 11 + NGX/VSR) | 2686 ms |
| `rtxenh_fruc_create` | 119 ms |
| `rtxenh fruc-worker --probe`, total | 2,9 a 3,5 s |
| Arranque de .NET + ffprobe, sin GPU | 0,14 s |

Hoy un trabajo a 60 fps lanza un proceso de comprobación (≈3 s) y un carril (≈3 s); a 120 fps, comprobación más tres carriles en serie (≈12 s). Casi todo ese tiempo es NGX/VSR, que el auxiliar no usa.

Régimen, clips de 30 s, sin escalar (el tiempo informado incluye el arranque):

| Tamaño | a 60 fps | a 120 fps |
|---|---|---|
| 1920×1080 | 1800 fotogramas en 15,1 s | 3600 en 34,0 s |
| 2560×1440 | 1800 en 21,8 s | 3600 en 45,0 s |
| 3840×2160 | 1800 en 40,3 s | 3600 en 87,2 s |

En 4K a 60 fps, descontado el arranque, cada fotograma de origen cuesta unos 38 ms, frente a 23 ms de FRUC medido en M0. La diferencia es sobre todo el viaje de ida y vuelta de 12 MB por tubería al auxiliar.

## Global Constraints

- Las de hitos anteriores siguen vigentes (x64, `/MT`, `/W4`, 0 advertencias en producto, español al usuario, inglés en código, `InvariantCulture`, pruebas con `--blame-hang-timeout 5m`, sin ejecuciones colgadas, no escribir en `tests/media`).
- `include/rtxenh.h` solo crece; `RTXENH_ABI_VERSION` sigue en 1.
- Las firmas públicas existentes del motor no cambian; solo se añade.
- Una sola instancia de FRUC por proceso (hecho medido en M3). El carril interno usa esa única instancia.
- El resultado de video no cambia: mismos fotogramas, misma tasa, misma duración que antes de este hito.

**Reglas de ejecución (fijadas por el usuario):** subagentes Haiku; tareas 1 y 2 en paralelo; sin git; no debilitar pruebas; máximo dos rondas de corrección.

## Review Focus

1. **Fallo al crear FRUC dentro del proceso principal** (GPU sin Optical Flow, DLL ausente): mensaje claro, sin proceso ni archivo sueltos.
2. **Trabajo con escalado y FPS a la vez en un solo proceso**: VSR y FRUC conviven en la misma sesión; el resultado es idéntico en tamaño, tasa y número de fotogramas al de antes.
3. **Un carril que falla al arrancar mientras los otros arrancan a la vez**: todos terminan, se informa el primer error.
4. **Sesión sin VSR usada por error para escalar**: error claro, no un fallo de acceso.
5. **Cancelar durante el arranque de los carriles**: sin procesos huérfanos.

---

### Task 1: Núcleo — sesión sin VSR

**Files:**
- Modify: `include/rtxenh.h` (solo añadir), `src/core/session.h`, `src/core/session.cpp`, `src/core/vsr.cpp` (solo si hace falta), `tests/core/core_tests.cpp` (añadir)

**Interfaces — Produces**, añadido a `include/rtxenh.h` antes del cierre de `extern "C"`:

```c
#define RTXENH_SESSION_NO_VSR 0x1u   /* do not initialise NGX / VSR; the session can only do FRUC */

/* Like rtxenh_session_create, with flags. flags == 0 behaves exactly like rtxenh_session_create. */
RTXENH_API rtxenh_status rtxenh_session_create_ex(const wchar_t* nvidia_dll_dir, uint32_t flags,
                                                  rtxenh_session** out_session);
```

Semántica:
- Con `RTXENH_SESSION_NO_VSR`: no se llama a ninguna función de NGX ni se exige que exista `nvngx_vsr.dll`. `rtxenh_query_capabilities` informa `vsr_available = 0` y `vsr_min_driver_* = 0`; el resto igual. `rtxenh_vsr_create` devuelve `RTXENH_ERR_VSR_UNAVAILABLE` con un mensaje que dice que la sesión se creó sin VSR. FRUC funciona igual que en una sesión normal.
- Bits de `flags` desconocidos → `RTXENH_ERR_INVALID_ARG`.
- `rtxenh_session_create(dir, out)` pasa a ser `rtxenh_session_create_ex(dir, 0, out)`; su comportamiento no cambia.

- [ ] **Step 1: Añadir las declaraciones al encabezado.**
- [ ] **Step 2: Pruebas que fallan** (añadir a `core_tests.cpp`; las 41 existentes no se tocan):

```cpp
// session_ex_zero_flags: create_ex(nullptr, 0, &s) == RTXENH_OK and caps.vsr_available == 1
// session_ex_bad_flags: create_ex(nullptr, 0x80, &s) == RTXENH_ERR_INVALID_ARG; create_ex(nullptr, 1, nullptr) == RTXENH_ERR_INVALID_ARG
// session_no_vsr_caps: create_ex(nullptr, RTXENH_SESSION_NO_VSR, &s) == RTXENH_OK; caps.vsr_available == 0;
//     caps.fruc_available == 1; gpu_name not empty; driver_major >= 550
// session_no_vsr_rejects_vsr: vsr_create on that session == RTXENH_ERR_VSR_UNAVAILABLE, message not empty
// session_no_vsr_fruc_works: the fruc_midpoint check (interpolated frame closer to its own truth than to
//     either neighbour, repeated == 0) passes on a NO_VSR session
// session_no_vsr_without_vsr_dll: a folder holding NvOFFRUC.dll and cudart64_110.dll but NOT nvngx_vsr.dll:
//     create_ex(folder, RTXENH_SESSION_NO_VSR, &s) == RTXENH_OK and fruc works; create_ex(folder, 0, &s) == RTXENH_ERR_MISSING_DLL
// session_no_vsr_is_fast: print "info: create_ex NO_VSR <ms> ms, create <ms> ms" (three samples each, median);
//     CHECK that the NO_VSR median is under 1000 ms and under half of the normal median
```

- [ ] **Step 3: Comprobar que fallan.** `MSBuild tests\core\core_tests.vcxproj /p:Configuration=Release /p:Platform=x64 /v:minimal; build\Release\core_tests.exe`
- [ ] **Step 4: Implementar.**
- [ ] **Step 5: Comprobar que pasan**, tres ejecuciones seguidas, 0 advertencias. Debug debe compilar.
- [ ] **Step 6: Informe:** salida de las ejecuciones, los milisegundos medidos, desviaciones.

---

### Task 2: Motor — carril interno, carriles en paralelo, sin comprobación por trabajo

**Files:**
- Modify: `src/RtxEnhancer.Engine/Core/NativeMethods.cs`, `NativeCore.cs` (añadir)
- Create: `src/RtxEnhancer.Engine/Interpolation/InProcessFrameInterpolator.cs`
- Modify: `src/RtxEnhancer.Engine/Interpolation/FrucLaneInterpolator.cs`, `src/RtxEnhancer.Engine/Video/FfmpegPipePipeline.cs`
- Create: `tests/RtxEnhancer.Engine.Tests/InProcessFrameInterpolatorTests.cs`
- Modify: `tests/RtxEnhancer.Engine.Tests/InterpolationPipelineTests.cs`, `FrucLaneInterpolatorTests.cs` (añadir; adaptar solo lo que se indica)

**Interfaces — Produces:**

```csharp
// NativeCore: new overload. The existing constructor keeps its behaviour (VSR enabled).
public NativeCore(string? nvidiaDllDir, bool enableVsr);      // false -> rtxenh_session_create_ex(dir, NO_VSR)

// Single-instance FRUC inside the calling process. At most one phase per Push.
public sealed class InProcessFrameInterpolator : IFrameInterpolator
{
    public InProcessFrameInterpolator(ICore core, int width, int height, PixelFormat format, ColorSpace colorSpace);
    public IReadOnlyList<InterpolatedFrame> Push(ReadOnlySpan<byte> frame, IReadOnlyList<double> phases);
    public void Dispose();
}
```

Reglas:
- **`InProcessFrameInterpolator`.** Crea un `IFruc` con `core.CreateFruc`. Mismas marcas de tiempo relativas que los carriles (un intervalo por fotograma). `Push` con cero fases: avanza el estado (`skip`). Con una fase: devuelve el fotograma interpolado; el búfer es del interpolador y vale hasta el siguiente `Push`. Más de una fase → `ArgumentException`. Fases en el primer fotograma → `ArgumentException`. Error del núcleo → `EngineException` con su mensaje. No libera `core` (no es suyo).
- **Elección en la tubería.** `schedule.Lanes == 1` → `InProcessFrameInterpolator` con el `ICore` de la tubería; `job.Worker` puede ser nulo en ese caso. `schedule.Lanes > 1` → `FrucLaneInterpolator` como hoy; `job.Worker` nulo → `EngineException`.
- **Sin comprobación por trabajo.** La tubería deja de llamar a `FrucLaneInterpolator.IsAvailable` antes de cada trabajo. Si FRUC no se puede crear (interno o en un carril), el error del núcleo o del auxiliar llega tal cual como `EngineException`, sin dejar procesos ni archivos. `IsAvailable` sigue existiendo para quien quiera consultarlo (la app al arrancar).
- **Carriles en paralelo.** `FrucLaneInterpolator` lanza todos los procesos y hace todos los saludos a la vez (una tarea por carril). Si alguno falla, se matan todos y se lanza el primer error. El orden de `ProcessIds` y de los carriles sigue siendo estable (carril 0, 1, 2…).
- **Cancelación durante el arranque.** La tubería registra el interpolador antes de esperar sus saludos, de modo que una cancelación en ese momento mata los carriles. El constructor de `FrucLaneInterpolator` no puede bloquear ese registro: ofrecer un método de fábrica o un parámetro que permita registrar los procesos nada más lanzarlos.
- **Resultados.** `VideoResult` no cambia: `InterpolatedFrames`, `RepeatedFrames`, tasa y número de fotogramas son los mismos por un camino u otro.
- **`LastRunProcessIds`** de la tubería: con carril interno contiene solo los dos `ffmpeg`.

- [ ] **Step 1: Pruebas que fallan**

```csharp
// InProcessFrameInterpolatorTests (FakeCore.CreateFruc)
// Midpoint:            frames all-0 and all-200: Push(A, []) then Push(B, [0.5]) -> one frame, every byte 100 ± 1
// Skip_advances:       Push(A, []), Push(B, []), Push(C, [0.5]) -> blend of B and C, not of A and C
// Two_phases_rejected: Push(B, [0.25, 0.75]) -> ArgumentException
// First_with_phase:    Push(A, [0.5]) as first call -> ArgumentException
// Core_error:          fake fruc throws on the 3rd call -> EngineException with its message
// Repeated_flag:       fake told to repeat -> InterpolatedFrame.Repeated true
// Dispose_keeps_core:  after Dispose the core is still usable (CreateVsr works)
// Uses_one_instance:   FakeCore saw exactly one CreateFruc call for a whole sequence

// InterpolationPipelineTests (added / adapted)
// Single_lane_in_process: 30 fps clip, TargetFps 60, Worker null -> succeeds; output 60/1 with the same frame
//                         count as before; LastRunProcessIds.Count == 2; FakeCore saw one CreateFruc
// Single_lane_ignores_worker: same with Worker = FakeWorker -> still in process (no worker process started)
// Multi_lane_needs_worker: TargetFps 120 on a 30 fps clip with Worker null -> EngineException before any process
// Multi_lane_uses_workers: TargetFps 120 with FakeWorker -> LastRunProcessIds.Count == 5 (3 lanes + 2 ffmpeg)
// No_probe_per_job:        FakeWorker started with an argument that makes "--probe" fail but lanes work
//                          (extend the FakeWorker options only if needed; otherwise count processes) -> the 120 fps
//                          job still succeeds, and no process beyond 3 lanes + 2 ffmpeg is started
// In_process_fruc_failure: FakeCore.CreateFruc throws EngineException("FRUC no disponible") -> the pipeline throws it;
//                          no output, no temp file, no process left
// With_scale_in_process:   TargetFps 60 + Factor(2), both orders -> same size, rate and frame count as before
// Results_match_lanes:     the 60 fps output through the in-process path and through a 1-lane FrucLaneInterpolator
//                          used directly have the same InterpolatedFrames count and frame count
// (existing tests that asserted a worker for 60 fps, e.g. Missing_worker and Worker_unavailable for a single-lane
//  job, are adapted to the 120 fps case; list each adapted test in the report)

// FrucLaneInterpolatorTests (added)
// Lanes_start_in_parallel: FakeWorker with a 400 ms startup delay (add an option "--startup-delay-ms N" to the
//                          FakeWorker) and 3 lanes -> construction takes less than 900 ms
// One_lane_fails_to_start: 3 lanes, one told to fail its handshake -> EngineException; all three processes exited
// Cancel_during_startup:   lanes with a 2 s startup delay, cancellation after 200 ms -> returns within 1.5 s;
//                          all processes exited
```

- [ ] **Step 2: Comprobar que fallan.** `dotnet test tests\RtxEnhancer.Engine.Tests -c Release -v minimal --blame-hang-timeout 5m`
- [ ] **Step 3: Implementar.** `tests\RtxEnhancer.FakeWorker` se puede ampliar con las opciones nuevas.
- [ ] **Step 4: Comprobar que pasan**, tres veces seguidas, 0 advertencias. Las 207 anteriores intactas salvo las adaptadas, listadas en el informe.
- [ ] **Step 5: Informe.**

---

### Task 3: Integración, medición y cierre (modelo principal)

- [ ] **Step 1: Revisar y hacer commit de las tareas 1 y 2.**
- [ ] **Step 2: Consola.** En `fruc-worker`, crear `NativeCore` con `enableVsr: false`. Recompilar núcleo, consola y app.
- [ ] **Step 3: Todas las pruebas** (núcleo, motor, consola, lógica, app).
- [ ] **Step 4: Medir de nuevo** lo mismo que en la tabla de arriba: `fruc-worker --probe`; clips de 30 s a 1080p, 1440p y 4K, a 60 y 120 fps sin escalar; un clip de 2 s a 60 y a 120 fps; `asco.mp4` a 60 fps y a 2x + 60 fps. Comprobar con `ffprobe` que tamaño, tasa, número de fotogramas y duración son los de antes.
- [ ] **Step 5: `docs/m6-cierre.md` con el antes y el después, y commit.**
