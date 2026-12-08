# M3 — Video a 60 y 120 fps: plan de implementación

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** La consola crea versiones de un video a 60 o 120 fps interpolando fotogramas con NVIDIA FRUC, sola o combinada con el escalado VSR.

**Architecture:** El núcleo expone una instancia de FRUC por proceso. El motor calcula, para cada fotograma de salida, si es un fotograma real o uno interpolado y en qué instante; reparte los interpolados entre procesos auxiliares ("carriles"), uno por cada fotograma interpolado que puede caer dentro de un mismo par de fotogramas reales. Todo queda detrás de la interfaz `IFrameInterpolator`, sustituible.

**Tech Stack:** C++17 (MSVC v145, `/MT`), Direct3D 11, `NvOFFRUC.dll` (Optical Flow SDK 5.0.7), C# / .NET 10, xUnit, ffmpeg.

**Spec:** `docs/superpowers/specs/2026-11-20-gpu-enhancer-design.md` (sección 10). Apoyo: `docs/m0-conclusiones.md`, `docs/m2-cierre.md`.

## Hechos medidos que fijan este diseño (2026-11-20, RTX 5070 Ti)

1. **Una llamada a FRUC da un solo fotograma interpolado por par**, y la documentación prohíbe llamar dos veces con el mismo fotograma. Comprobado: repetir el fotograma devuelve el fotograma anterior, no una interpolación.
2. **Varias instancias de FRUC en un mismo proceso no funcionan**: solo la última creada procesa; las demás devuelven `NvOFFRUC_ERR_GENERIC` y la que queda no señaliza su sincronización. Visto en tres experimentos independientes (`spikes/fruc_multi`).
3. **Varias instancias en procesos distintos sí funcionan**: tres procesos a la vez, 300 iteraciones cada uno, todos correctos y con el mismo resultado que en solitario.
4. **El instante de interpolación es libre y se respeta.** Con dos fotogramas reales de movimiento rápido (PSNR entre ellos 28,1 dB), el resultado se acerca a A o a B según la fracción pedida: fracción 0,1 → 33,6 dB frente a A y 27,7 frente a B; 0,5 → 30,7 y 30,3; 0,9 → 28,5 y 35,4. Monótono en las cinco fracciones probadas.
5. **Las fracciones distintas de 0,5 añaden un error pequeño**: entre dos fotogramas idénticos, 0,5 devuelve el fotograma exacto y 0,25 / 0,75 devuelven uno a 43–52 dB del original. No se aprecia a la vista, pero no es exacto.
6. **Contenido sintético de bordes duros (un cuadrado sobre un degradado) dispara siempre la repetición de fotograma**; contenido natural o de textura suave, nunca.
7. **Coste**: 2,6 a 4,7 ms por fotograma entre 640×360 y 1280×536; unos 200 MB de memoria de GPU por instancia.
8. **NV12 directo en FRUC sobre Direct3D 11**: creación y proceso devuelven éxito, pero la interpolación no quedó verificada. Este plan usa RGBA (verificado en M0) y la conversión de color en GPU de M2.

Consecuencia: para más de un fotograma interpolado por par (30 → 120, 24 → 60) hacen falta varios procesos. Cada carril recibe los mismos fotogramas reales y pide un instante distinto, de modo que **todo fotograma interpolado sale de dos fotogramas reales**, nunca de otro interpolado.

## Global Constraints

- Las de M1 y M2 siguen vigentes (x64, v145, `/MT`, `/W4`, `/utf-8`, 0 advertencias, español al usuario, inglés en código, `InvariantCulture`, nunca sobrescribir la entrada, no escribir en `tests/media`).
- `include/gpuenh.h` solo crece. `GPUENH_ABI_VERSION` sigue en 1. Única excepción permitida a "no tocar lo existente": el comentario `/* always 0 until M3 */` de `fruc_available` pasa a `/* 0 or 1 */`.
- Las firmas públicas del motor de M1 y M2 no cambian, salvo `VideoJob`, que crece como se indica.
- DLL de FRUC: `third_party/optical_flow_sdk/NvOFFRUC/NvOFFRUCSample/bin/win64/NvOFFRUC.dll` y `cudart64_110.dll`. Fuera de git. Deben quedar junto a `nvngx_vsr.dll`.
- Una sola instancia de FRUC por proceso.
- Objetivos de fps admitidos: 60 y 120.
- Las pruebas del motor no usan GPU ni `gpuenh.dll`.

**Reglas de ejecución (fijadas por el usuario)**
- Subagentes Haiku. Tareas 1 y 2 en paralelo; tarea 3 después de ambas.
- Copia de trabajo principal, sin worktrees. Cada tarea toca solo sus archivos. Sin git.
- No se debilita, borra ni omite una prueba para que pase.
- Máximo dos rondas de corrección por tarea.

## Review Focus

1. **Video a 23,976 / 24 / 25 fps llevado a 60**: razón no entera. La duración debe conservarse y el audio seguir sincronizado; ningún fotograma repetido ni saltado por redondeo. Tareas 2 y 3.
2. **Contenido donde FRUC repite fotogramas** (animación de bordes duros, cortes de escena): el proceso termina bien y el usuario recibe el recuento. Tareas 1, 2 y 3.
3. **Fallo o cancelación con varios procesos auxiliares vivos**: ninguno queda huérfano, ningún archivo parcial. Tarea 2.
4. **Fuente que ya alcanza o supera el objetivo** (un video a 60 fps pidiendo 60): error claro antes de empezar, no un video idéntico tras minutos de proceso. Tareas 2 y 3.
5. **Último fotograma**: no tiene sucesor con el que interpolar. La salida debe cubrir la duración completa sin quedarse corta ni colgarse esperando. Tarea 2.

---

### Task 1: Núcleo — FRUC

**Files:**
- Modify: `include/gpuenh.h` (solo añadir)
- Create: `src/core/fruc.cpp`
- Modify: `src/core/session.h`, `src/core/session.cpp`, `src/core/convert.h`, `src/core/convert.cpp`, `src/core/gpuenh.vcxproj`
- Modify: `tests/core/core_tests.cpp` (añadir; las 25 existentes no se tocan), `tests/core/core_tests.vcxproj`

**Referencias (solo lectura):** `spikes/fruc/fruc_spike.cpp` (secuencia de FRUC que funciona en este equipo: `ID3D11Device5`, `ID3D11Fence` compartido, tres texturas `R8G8B8A8_UNORM` con `SHARED | SHARED_NTHANDLE`, carga dinámica, marcas de tiempo en ms), `spikes/fruc_multi/fruc_multi.cpp` (esperas de fence y `Flush` tras cada `Signal`), `third_party/optical_flow_sdk/NvOFFRUC/Interface/NvOFFRUC.h`.

**Interfaces:**
- Produces: estas adiciones a `include/gpuenh.h`, exactamente así.

En `gpuenh_status`, antes de `GPUENH_ERR_INTERNAL`:

```c
    GPUENH_ERR_FRUC_UNAVAILABLE = 9,
```

Antes del cierre de `extern "C"`:

```c
typedef struct gpuenh_fruc gpuenh_fruc;

/* One FRUC instance per process. Frames are RGBA8 or NV12 in CPU memory. */
GPUENH_API gpuenh_status gpuenh_fruc_create(gpuenh_session* session, uint32_t width, uint32_t height,
                                            gpuenh_fruc** out_fruc);
GPUENH_API gpuenh_status gpuenh_fruc_set_colorspace(gpuenh_fruc* fruc, int32_t matrix, int32_t full_range);

/* Feeds the next source frame; its time is frame->timestamp_ms and must increase strictly.
   out_frame != NULL: receives the frame interpolated at out_timestamp_ms, which must lie strictly
   between the previous frame's timestamp and this one. *out_repeated is set to 1 when the library
   returned the previous frame instead of an interpolation, else 0.
   out_frame == NULL: only advances the state. The first frame must be fed this way. */
GPUENH_API gpuenh_status gpuenh_fruc_process(gpuenh_fruc* fruc, const gpuenh_frame* frame,
                                             double out_timestamp_ms, gpuenh_frame* out_frame,
                                             int32_t* out_repeated);
GPUENH_API void          gpuenh_fruc_destroy(gpuenh_fruc* fruc);
```

Semántica:
- `gpuenh_query_capabilities`: `fruc_available = 1` si `NvOFFRUC.dll` y `cudart64_110.dll` están en la carpeta de DLL de la sesión; no crea ninguna instancia.
- `gpuenh_fruc_create`: `GPUENH_ERR_MISSING_DLL` si falta alguna de las dos DLL (el mensaje nombra cuál). `GPUENH_ERR_FRUC_UNAVAILABLE` si ya hay una instancia viva en el proceso, si la GPU no tiene Optical Flow (`NvOFFRUC_ERR_NvOFFRUC_NOT_SUPPORTED`), o si la creación o el registro fallan; el mensaje incluye el valor numérico de `NvOFFRUC_STATUS`. `GPUENH_ERR_INVALID_ARG` con dimensiones 0, mayores de 16384, o punteros nulos. `GPUENH_ERR_DEVICE` si el dispositivo no ofrece `ID3D11Device5` o no se puede crear el fence.
- `gpuenh_fruc_process`: `GPUENH_ERR_INVALID_ARG` si el fotograma no coincide en tamaño, si la marca de tiempo no crece, si `out_frame != NULL` en la primera llamada, si `out_timestamp_ms` no está estrictamente entre las dos marcas, o si `out_frame != NULL` y `out_repeated == NULL`. NV12 con lado impar → `GPUENH_ERR_INVALID_ARG`. Con `out_frame == NULL` se llama a la biblioteca con `bSkipWarp = 1`.
- Tras destruir la instancia se puede crear otra en el mismo proceso.
- La conversión NV12 ↔ RGBA reutiliza `ColorConverter` de M2, que hoy está ligado a un objeto VSR; se generaliza lo justo para que FRUC lo use con texturas del mismo tamaño en ambos sentidos. El comportamiento de VSR no cambia.

**Contenido de prueba.** FRUC repite fotogramas con bordes duros (hecho 6). Las pruebas generan en código una textura suave que se desplaza: suma de tres o cuatro sinusoides bidimensionales de periodos entre 60 y 400 píxeles, con fases distintas por canal, desplazada `dx` píxeles por fotograma. `pattern(t)` da el fotograma exacto en cualquier instante, real o intermedio, y sirve de verdad de referencia. Si con ese patrón la biblioteca marca repetición, se ajusta el patrón (más o menos frecuencias, menos desplazamiento), nunca los umbrales ni las comprobaciones.

- [ ] **Step 1: Añadir a `include/gpuenh.h`** las adiciones de arriba. Añadir al `.vcxproj` del núcleo y al de pruebas la copia de `NvOFFRUC.dll` y `cudart64_110.dll` a `build/<Configuración>/`.

- [ ] **Step 2: Escribir las pruebas que fallan**

`mse(a, b)`: error cuadrático medio sobre los canales R, G, B. Fotogramas de 640×360, `dx = 6` píxeles por fotograma, intervalo de 40 ms, salvo que se diga otra cosa.

```cpp
// fruc_caps: capabilities.fruc_available == 1
// fruc_null_args: create(nullptr,...), create(s,0,360,&f), create(s,640,360,nullptr),
//     process(nullptr,...), set_colorspace(nullptr,0,0) == GPUENH_ERR_INVALID_ARG; destroy(nullptr) does not crash
// fruc_missing_dll: a session created on a folder that has nvngx_vsr.dll but not NvOFFRUC.dll
//     (copy nvngx_vsr.dll to a temp folder): capabilities.fruc_available == 0;
//     create == GPUENH_ERR_MISSING_DLL and the message contains "NvOFFRUC.dll"
// fruc_midpoint: feed pattern(0) with out NULL, feed pattern(40) asking 20 -> GPUENH_OK, repeated == 0,
//     mse(out, pattern(20)) < mse(out, pattern(0)) and < mse(out, pattern(40))
// fruc_fractions: for fractions 0.25 and 0.75 between pattern(0) and pattern(40), repeated == 0 and the
//     output is closer (mse) to pattern at that instant than to pattern at the other fraction
//     (out(0.25) closer to pattern(10) than to pattern(30); out(0.75) the reverse)
// fruc_sequence: feed 10 frames in a row asking the midpoint each time (from the second on): all GPUENH_OK;
//     at least 8 of 9 have repeated == 0 and are closer to their own midpoint truth than to either neighbour
// fruc_skip_advances: feed pattern(0) NULL, pattern(40) NULL (skip), pattern(80) asking 60 ->
//     mse(out, pattern(60)) < mse(out, pattern(20)): the skipped frame became the previous frame
// fruc_first_must_skip: first process with out_frame != NULL == GPUENH_ERR_INVALID_ARG
// fruc_bad_timestamps: second frame with the same or a smaller timestamp == GPUENH_ERR_INVALID_ARG;
//     out_timestamp equal to either end or outside the pair == GPUENH_ERR_INVALID_ARG;
//     out_frame != NULL with out_repeated == NULL == GPUENH_ERR_INVALID_ARG
// fruc_size_mismatch: frame 320x240 on a 640x360 instance == GPUENH_ERR_INVALID_ARG
// fruc_single_instance: second create while one is alive == GPUENH_ERR_FRUC_UNAVAILABLE;
//     after destroying the first, create succeeds and fruc_midpoint behaviour holds on the new one
// fruc_nv12: the same as fruc_midpoint with NV12 frames (BT.709 limited) in and out: GPUENH_OK,
//     repeated == 0, luma mse against truth smaller than against either neighbour;
//     mean Cb and Cr of the output within 4 of those of the truth frame
// fruc_repeat_reported: feed two frames of unrelated random noise asking the midpoint -> GPUENH_OK and
//     repeated == 1 (the status is success; the flag carries the information)
// fruc_with_vsr: on one session, a vsr and a fruc alive together: vsr_process and fruc_process
//     alternate 5 times, all GPUENH_OK
// fruc_reuse: create/process 3 frames/destroy, 3 times in a row on one session: all GPUENH_OK
```

- [ ] **Step 3: Comprobar que fallan**

Run: `& "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe" tests\core\core_tests.vcxproj /p:Configuration=Release /p:Platform=x64 /v:minimal; build\Release\core_tests.exe`
Expected: las 25 anteriores `PASS`; las nuevas `FAIL`; salida 1. (Definiciones provisionales que devuelvan `GPUENH_ERR_NOT_IMPLEMENTED` para que enlace.)

- [ ] **Step 4: Implementar `fruc.cpp`** y los cambios de sesión y conversión.

Toda espera sobre el fence tiene un tiempo máximo de 10 s; al vencer, `GPUENH_ERR_INTERNAL` con mensaje, nunca un bloqueo indefinido.

- [ ] **Step 5: Comprobar que pasan**

Run: el mismo comando, en `Release`.
Expected: `0 Error(s)`, 0 advertencias, todas `PASS`. Ejecutar `core_tests.exe` tres veces seguidas: las tres con todo `PASS`.

- [ ] **Step 6: Informe**

Archivos tocados; salida de los pasos 3 y 5; los valores de `mse` medidos en `fruc_midpoint`, `fruc_fractions` y `fruc_skip_advances`; cuántos de los 9 de `fruc_sequence` no repitieron; ms por llamada de proceso a 640×360 y a 1920×1080; cada desviación con su motivo. Sin commit.

---

### Task 2: Motor — planificación de fotogramas, carriles y tubería

**Files:**
- Create: `src/GpuEnhancer.Engine/Interpolation/FrameSchedule.cs`, `IFrameInterpolator.cs`, `FrucWorkerProtocol.cs`, `FrucWorkerHost.cs`, `FrucLaneInterpolator.cs`
- Modify: `src/GpuEnhancer.Engine/Core/ICore.cs`, `NativeMethods.cs`, `NativeCore.cs` (añadir), `Video/VideoJob.cs`, `Video/FfmpegPipePipeline.cs`, `Video/FfmpegArguments.cs`
- Create: `tests/GpuEnhancer.FakeWorker/GpuEnhancer.FakeWorker.csproj`, `Program.cs` (ejecutable auxiliar falso para pruebas)
- Modify: `tests/GpuEnhancer.Engine.Tests/GpuEnhancer.Engine.Tests.csproj`, `FakeCore.cs`
- Create: `tests/GpuEnhancer.Engine.Tests/FrameScheduleTests.cs`, `FrucWorkerProtocolTests.cs`, `FrucLaneInterpolatorTests.cs`, `InterpolationPipelineTests.cs`

**Interfaces:**
- Consumes: el motor de M2; las adiciones a `gpuenh.h` de la tarea 1 (leer ese bloque).
- Produces (espacio de nombres `GpuEnhancer.Engine`):

```csharp
// --- Core access (added to ICore) ---
IFruc CreateFruc(int width, int height, PixelFormat format, ColorSpace colorSpace);
public interface IFruc : IDisposable
{
    // Feeds the next source frame. output == null: only advances. Returns true when the library repeated.
    bool Process(ReadOnlySpan<byte> frame, double timestampMs, double outTimestampMs, Span<byte> output, bool skip);
}

// --- Schedule (pure logic) ---
public readonly record struct OutputFrame(long Index, long SourceIndex, double Phase);  // Phase 0 = the source frame itself
public sealed class FrameSchedule
{
    public static FrameSchedule Create(int srcNum, int srcDen, int targetFps);   // targetFps: 60 or 120
    public int OutNum { get; }
    public int OutDen { get; }
    public int Lanes { get; }                       // max interpolated frames inside one source interval
    public long OutputCount(long sourceFrames);
    // Output frames whose SourceIndex == k, in order. Phase is in [0, 1).
    public IReadOnlyList<OutputFrame> ForSource(long k);
}

// --- Interpolator (replaceable) ---
public readonly record struct InterpolatedFrame(double Phase, byte[] Pixels, bool Repeated);
public interface IFrameInterpolator : IDisposable
{
    // Feeds source frame k. phases: the interpolated instants wanted between frame k-1 and frame k
    // (empty for k == 0). Returns one frame per phase, same order, buffers owned by the interpolator and
    // valid until the next Push.
    IReadOnlyList<InterpolatedFrame> Push(ReadOnlySpan<byte> frame, IReadOnlyList<double> phases);
}
public sealed record WorkerCommand(string ExePath, IReadOnlyList<string> Arguments);
public sealed class FrucLaneInterpolator : IFrameInterpolator
{
    public FrucLaneInterpolator(WorkerCommand worker, int lanes, int width, int height,
        PixelFormat format, ColorSpace colorSpace);
    public static bool IsAvailable(WorkerCommand worker, out string reason);   // runs the worker with "--probe"
    internal IReadOnlyList<int> ProcessIds { get; }
}
public static class FrucWorkerHost
{
    // Runs one lane until the input stream ends. Used by the real worker and by the fake one.
    public static int Run(Stream input, Stream output, Func<int, int, PixelFormat, ColorSpace, IFruc> createFruc);
}

// --- Job (VideoJob grows; every new member has a default) ---
public enum FrameOrder { InterpolateFirst = 0, UpscaleFirst = 1 }
public sealed record VideoJob(string InputPath, string OutputPath, ScaleRequest? Scale, int Quality,
    VideoCodec Codec = VideoCodec.Hevc, TimeSpan? Start = null, TimeSpan? Duration = null,
    bool Overwrite = false,
    int? TargetFps = null,                              // null = keep; 60 or 120
    FrameOrder Order = FrameOrder.InterpolateFirst,
    WorkerCommand? Worker = null);                      // required when TargetFps != null
// VideoResult gains: long InterpolatedFrames, long RepeatedFrames, int OutFpsNum, int OutFpsDen.
```

Reglas:

- **`FrameSchedule.Create`.** Tasa de salida: si existe un entero `n ≥ 2` tal que `src · n` difiere del objetivo en menos del 0,2 %, la salida es `src · n` exacto (30000/1001 → 60000/1001; 24000/1001 · 5 → 120000/1001); si no, el objetivo exacto (`60/1` o `120/1`). `src ≥ objetivo · 0,998` → `EngineException` ("el video ya tiene N fps"). El fotograma de salida `j` ocurre en `j · OutDen / OutNum` segundos; su fotograma real anterior es `k = floor(τ · src)` y su fase `φ = τ · src − k`. Toda la aritmética con enteros o racionales exactos (`long` / `BigInteger`), nunca `double`, para que no haya deriva ni fotogramas duplicados o saltados; `Phase` se convierte a `double` solo al final. `Phase < 1e-9` cuenta como 0. `OutputCount(n) = round(n · out / src)`. `Lanes`: máximo, sobre un periodo completo del patrón, de fotogramas con fase distinta de 0 dentro de un mismo `k`.
- **Último fotograma real** (`k = n − 1`): no tiene sucesor. Sus fotogramas de salida con fase distinta de 0 se emiten como copias de ese último fotograma real.
- **Protocolo de carril** (`FrucWorkerProtocol`, binario, little-endian). Arranque, del motor al auxiliar: `int32 magic = 0x43555246`, `int32 version = 1`, `int32 width`, `int32 height`, `int32 pixelFormat`, `int32 matrix`, `int32 fullRange`. Respuesta: `int32 status` (0 correcto) seguido, si no es 0, de `int32 length` y un mensaje UTF-8. Por cada fotograma real, del motor al auxiliar: `double timestampMs`, `double outTimestampMs` (`NaN` = solo avanzar), y los bytes del fotograma. Respuesta: `int32 status`; si es 0 y se pidió salida, `int32 repeated` y los bytes del fotograma; si no es 0, `int32 length` y mensaje. Fin de la entrada = terminar con código 0.
- **`FrucLaneInterpolator`.** Lanza `lanes` procesos. En `Push`, envía el mismo fotograma a todos los carriles: a los primeros `phases.Count` con su instante (`(k − 1 + φ) · intervalo`), al resto con `NaN`. Escribe a todos los carriles y después lee de todos, cada carril en su propia tarea, para que trabajen a la vez. Más fases que carriles → `ArgumentException`. Error de un carril, o cierre inesperado → `EngineException` con el mensaje del auxiliar o las últimas líneas de su stderr. `Dispose`: cierra entradas, espera 5 s, mata lo que quede.
- **`FrucWorkerHost.Run`.** Lee el arranque, crea el `IFruc`, responde, y atiende fotogramas hasta el fin de la entrada. Cualquier excepción al crear o procesar se devuelve como estado distinto de 0 con el mensaje, y el proceso termina con código 1.
- **Tubería** (`FfmpegPipePipeline`), cuando `TargetFps != null`: valida que `Worker` no sea nulo y que `FrucLaneInterpolator.IsAvailable` sea verdadero (si no, `EngineException` con el motivo); crea el `FrameSchedule` con los fps constantes de la fuente; el codificador recibe `-r OutNum/OutDen`. Orden `InterpolateFirst`: decodificar → interpolar al tamaño de entrada → VSR sobre cada fotograma de salida (si `Scale != null`) → codificar. Orden `UpscaleFirst`: decodificar → VSR → interpolar al tamaño de salida → codificar. `Scale == null`: sin VSR en ningún orden; el tamaño de salida es el de entrada redondeado a par. `Scale == null` y `TargetFps == null` → `EngineException` ("nada que hacer"). Los fotogramas se emiten en orden de índice de salida. `FramesTotal` del progreso son fotogramas de salida. `VideoResult.Frames` son fotogramas de salida.
- **Límite de segmento**: con `Duration`, la cuenta de fotogramas reales se toma de los realmente decodificados, no de la estimación.
- **`FakeCore.CreateFruc`**: devuelve un `IFruc` falso que mezcla linealmente los dos fotogramas según la fracción y nunca marca repetición, salvo que se le programe repetir.
- **`GpuEnhancer.FakeWorker`**: ejecutable de consola que llama a `FrucWorkerHost.Run` con el FRUC falso; con `--probe` sale con 0; con `--fail-at N` devuelve error en el fotograma N; con `--hang-at N` deja de responder en el fotograma N; con `--probe-fail` sale con 1 escribiendo un motivo. El proyecto de pruebas lo referencia y lo copia a su carpeta de salida.
- **`NativeCore.CreateFruc`**: refleja la API nativa. Sin pruebas en esta tarea.

- [ ] **Step 1: Escribir las pruebas que fallan**

```csharp
// FrameScheduleTests
// Rate_30_to_60:       Create(30,1,60) -> Out 60/1, Lanes 1; ForSource(0) phases [0, 0.5]
// Rate_30_to_120:      Out 120/1, Lanes 3; ForSource(5) phases [0, 0.25, 0.5, 0.75]
// Rate_ntsc_to_60:     Create(30000,1001,60) -> Out 60000/1001, Lanes 1; phases [0, 0.5]
// Rate_ntsc_to_120:    Out 120000/1001, Lanes 3
// Rate_film_to_120:    Create(24000,1001,120) -> Out 120000/1001, Lanes 4
// Rate_24_to_60:       Out 60/1, Lanes 2; phases of k=0 [0, 0.4, 0.8], k=1 [0.2, 0.6], then the pattern repeats every 2
// Rate_25_to_60:       Out 60/1; phases repeat with period 5 source frames; Lanes 3
// Rate_50_to_60:       Out 60/1; Lanes 2 or less
// Rate_60_to_120:      Out 120/1, Lanes 1
// Rejects_at_or_above: Create(60,1,60), Create(60000,1001,60), Create(120,1,60), Create(144,1,120) throw EngineException
// Rejects_bad_target:  Create(30,1,90) throws
// No_gaps_no_dups:     for each of the rates above, concatenating ForSource(k) for k = 0..999 gives Index
//                      0,1,2,... with no gap and no repeat, Phase always in [0,1), SourceIndex non-decreasing
// Count:               OutputCount(300) == 600 for 30->60; == 750 for 24->60; == 1200 for 30->120
// Count_matches_list:  for 30->60, 30->120, 24->60 and 25->60 with n = 300 source frames, the sum of
//                      ForSource(k).Count over k = 0..299 equals OutputCount(300)
// Exact_arithmetic:    Create(30000,1001,60): ForSource(10_000_000) phases are exactly [0, 0.5]
// Lanes_is_max:        Lanes == max over k = 0..999 of the number of non-zero phases in ForSource(k)

// FrucWorkerProtocolTests (in-process, MemoryStream / pipes, fake IFruc)
// Handshake_ok / Handshake_bad_magic / Handshake_create_fails (message round-trips with accents)
// Frame_roundtrip:     a frame with outTimestamp returns status 0, the repeated flag and the same number of bytes
// Skip_frame:          NaN outTimestamp returns status 0 and no payload
// Process_error:       fake IFruc throws on frame 3 -> status != 0 with its message; Run returns 1
// Clean_end:           closing the input makes Run return 0

// FrucLaneInterpolatorTests (FakeWorker processes)
// One_lane_midpoint:   frames A (all 0) and B (all 200): Push(A, []) then Push(B, [0.5]) -> one frame, every byte 100 ± 1
// Three_lanes:         Push(B, [0.25, 0.5, 0.75]) -> means 50, 100, 150 ± 1, in that order
// Fewer_phases:        3 lanes, Push(B, [0.5]) then Push(C, [0.25, 0.75]) works: idle lanes still advanced
//                      (the result for C is a blend of B and C, not of A and C)
// Too_many_phases:     more phases than lanes -> ArgumentException
// Worker_error:        FakeWorker --fail-at 3 -> EngineException containing its message; all processes exited
// Worker_hang:         FakeWorker --hang-at 3 with a cancellation after 1 s -> ends within 5 s; all processes exited
// Dispose_kills:       after Dispose, every recorded process id has exited
// IsAvailable:         true for FakeWorker; false with the reason text for --probe-fail; false for a missing exe

// InterpolationPipelineTests (FakeCore + FakeWorker + real ffmpeg; clips of 2 s at 320x240)
// To_60:               30 fps clip, TargetFps 60, Scale null -> output 320x240, r_frame_rate 60/1,
//                      frame count within 1 of 120, duration within 0.05 s, audio present;
//                      result.InterpolatedFrames within 1 of 60; RepeatedFrames 0; OutFps 60/1
// To_120:              -> 120/1, frame count within 2 of 240
// Ntsc_to_60:          30000/1001 clip -> output 60000/1001
// Film_to_60:          24 fps clip -> 60/1, frame count within 2 of 120, duration within 0.05 s
// With_scale:          TargetFps 60 and Factor(2) -> 640x480 at 60/1
// Order_upscale_first: Order UpscaleFirst with Factor(2): same size, rate and count as With_scale;
//                      the interpolator was created at 640x480 (FakeWorker logs its size to stderr; or expose
//                      the size through an internal hook on the pipeline)
// Order_interp_first:  the interpolator was created at 320x240
// Frame_sequence:      a clip whose brightness rises linearly frame by frame (generate with ffmpeg geq):
//                      decoded output mean luma is non-decreasing along the 60 fps output, and the mean of each
//                      interpolated frame lies between the means of its two neighbours (± 2)
// Last_frame_covered:  output duration is not shorter than the input by more than one output frame
// Already_fast:        60 fps clip with TargetFps 60 -> EngineException before any process starts; no output
// Nothing_to_do:       Scale null and TargetFps null -> EngineException
// Missing_worker:      TargetFps 60 with Worker null -> EngineException
// Worker_unavailable:  Worker = FakeWorker --probe-fail -> EngineException containing the reason; no output
// Repeats_counted:     FakeWorker told to mark every 5th frame as repeated -> result.RepeatedFrames > 0
// Segment:             Start 0.5 s, Duration 1 s, TargetFps 60 -> frame count within 2 of 60
// Cancel_midway / Worker_failure: as Cancel_midway and Core_failure of M2, and additionally every worker
//                      process id has exited and no temp file is left
// M2_unchanged:        the 62 video tests of M2 still pass unmodified (VideoJob keeps compiling with Scale non-null)
```

- [ ] **Step 2: Comprobar que fallan**

Run: `dotnet test tests\GpuEnhancer.Engine.Tests -c Release -v minimal`
Expected: no compila o las nuevas en rojo; las 102 anteriores intactas.

- [ ] **Step 3: Implementar.**

- [ ] **Step 4: Comprobar que pasan**

Run: `dotnet test tests\GpuEnhancer.Engine.Tests -c Release -v minimal`, tres veces seguidas.
Expected: todo en verde las tres veces, 0 advertencias.

- [ ] **Step 5: Informe**

Archivos tocados, recuento de las tres ejecuciones, y cada desviación con su motivo. Sin commit.

---

### Task 3: Consola — `--fps`, proceso auxiliar y extremo a extremo

Empieza cuando las tareas 1 y 2 están aceptadas.

**Files:**
- Modify: `src/GpuEnhancer.Cli/Program.cs`, `CliOptions.cs`, `GpuEnhancer.Cli.csproj`
- Modify: `tests/GpuEnhancer.Cli.Tests/CliOptionsTests.cs`
- Create: `tests/GpuEnhancer.Cli.Tests/FpsEndToEndTests.cs`

**Interfaces:**

```
gpuenh video <entrada> [...opciones de M2...] [--fps 60|120] [--order interp-first|upscale-first] [--no-upscale]
gpuenh info        (la línea FRUC pasa a reflejar la disponibilidad real)
gpuenh fruc-worker [--probe]      (uso interno; no aparece en la ayuda)
```

- `--fps`: objetivo. `--no-upscale`: sin VSR (`Scale = null`); incompatible con `--scale`, `--size` y `--quality`. `--no-upscale` sin `--fps` → error de uso. `--order` sin `--fps` → error de uso. Sin `--no-upscale`, el comportamiento de escala de M2 no cambia (2x por defecto).
- Nombre por defecto: se añade `_<fps>fps` a la etiqueta (`clip_2x_60fps.mp4`; con `--no-upscale`, `clip_60fps.mp4`; con salida 59,94, `clip_2x_59.94fps.mp4`).
- `fruc-worker`: crea `NativeCore` con la carpeta del ejecutable y ejecuta `FrucWorkerHost.Run` sobre la entrada y salida estándar en binario. No escribe nada más en stdout. `--probe`: intenta crear y destruir una instancia de FRUC de 640×360; sale con 0, o con 1 y el motivo en stderr.
- El motor recibe como `WorkerCommand` el propio `gpuenh.exe` con el argumento `fruc-worker`.
- `info`: `FRUC: disponible` / `FRUC: no disponible (<motivo>)`, usando `FrucLaneInterpolator.IsAvailable`.
- Salida al terminar: la línea `Listo:` de M2 informa los fps de salida. Línea previa `Fotogramas interpolados: <n> (<r> repetidos por baja confianza)`. Si los repetidos superan el 10 % de los interpolados: `Aviso: FRUC repitió muchos fotogramas; el movimiento puede verse menos fluido en este material.`
- El `.csproj` copia también `NvOFFRUC.dll` y `cudart64_110.dll` junto a `gpuenh.exe`.

- [ ] **Step 1: Escribir las pruebas que fallan**

```csharp
// CliOptionsTests (added)
// Fps_values:          "--fps 60" -> 60; "--fps 120" -> 120; "--fps 90", "--fps abc" -> UsageException
// Order_values:        "--fps 60 --order upscale-first" -> UpscaleFirst; default InterpolateFirst; bad value -> UsageException
// Order_needs_fps:     "--order interp-first" without --fps -> UsageException
// No_upscale:          "--fps 60 --no-upscale" -> Scale null
// No_upscale_conflicts:"--no-upscale --scale 2", "--no-upscale --size 100x100", "--no-upscale --quality 3",
//                      "--no-upscale" without --fps -> UsageException
// Image_no_fps:        "image a.png --fps 60" -> UsageException
// Default_names:       2x + 60 -> "clip_2x_60fps.mp4"; no-upscale + 120 -> "clip_120fps.mp4";
//                      2x + 60000/1001 -> "clip_2x_59.94fps.mp4"

// FpsEndToEndTests: gpuenh.exe against the real DLLs and GPU. Clips of 2 s at 640x360 made from a smooth
// moving pattern (ffmpeg: a scrolling blurred gradient or "mandelbrot"), not testsrc, so FRUC does not repeat.
// Info_fruc:           "info" has the line "FRUC: disponible"
// Worker_probe:        "fruc-worker --probe" exits 0
// To_60_only:          "--fps 60 --no-upscale" -> exit 0; output 640x360 at 60/1; frame count within 1 of 120;
//                      duration within 0.05 s; audio present; stdout has "Fotogramas interpolados: 60"
//                      (± 1) and the output name ends "_60fps.mp4"
// To_120_only:         -> 120/1, frame count within 2 of 240 (three worker processes)
// To_60_with_2x:       "--fps 60" -> 1280x720 at 60/1
// Upscale_first:       "--fps 60 --order upscale-first" -> same size, rate and count
// Ntsc:                30000/1001 clip "--fps 60" -> 60000/1001
// Film:                24 fps clip "--fps 60 --no-upscale" -> 60/1, frame count within 2 of 120
// Really_interpolated: for the 30 -> 60 output, decoded frame 2k+1 differs from frames 2k and 2k+2 (PSNR < 60 dB
//                      against each) and is closer to their average than either neighbour is, for k = 10, 20, 30
// Low_repeats:         on the smooth clip, the reported repeated count is below 10 % of the interpolated count
// Many_repeats_warned: on a clip of random noise frames, stdout contains "Aviso: FRUC repitió muchos fotogramas"
//                      and the exit code is still 0
// Already_60:          a 60 fps clip with "--fps 60" -> exit 1, stderr says it already has 60 fps, no output
// Segment:             "--fps 60 --no-upscale --start 0.5 --duration 1" -> frame count within 2 of 60
// No_orphans:          after each run above, no gpuenh.exe child of the test is left (track by parent process id)
// M2_still_works:      one M2 video test (mp4 2x without --fps) and one M1 image test repeated here
```

- [ ] **Step 2: Comprobar que fallan.** Run: `dotnet test tests\GpuEnhancer.Cli.Tests -c Release -v minimal`.

- [ ] **Step 3: Implementar.**

- [ ] **Step 4: Comprobar que pasan**

Run: `dotnet test GpuEnhancer.sln -c Release -v minimal`
Expected: todo en verde, 0 advertencias. Si `Really_interpolated` o `Low_repeats` fallan, el defecto está en el núcleo o en el motor: no ajustar la prueba; informar los valores medidos.

- [ ] **Step 5: Informe.** Archivos tocados, recuento, salida literal de una ejecución `--fps 120`, valores medidos de `Really_interpolated`, desviaciones. Sin commit.

---

### Task 4: Verificación y cierre (modelo principal)

**Files:**
- Create: `docs/m3-cierre.md`

- [ ] **Step 1: Revisar y hacer commit de cada tarea aceptada.**

```bash
git add include src/core tests/core && git commit -m "feat(core): FRUC frame interpolation"
git add src/GpuEnhancer.Engine tests/GpuEnhancer.Engine.Tests tests/GpuEnhancer.FakeWorker GpuEnhancer.sln && git commit -m "feat(engine): frame schedule, FRUC lanes and interpolation pipeline"
git add src/GpuEnhancer.Cli tests/GpuEnhancer.Cli.Tests && git commit -m "feat(cli): --fps with FRUC worker processes"
git add spikes/fruc_multi spikes/fruc_frac && git commit -m "spike: FRUC multi-instance and fractional timestamps"
```

- [ ] **Step 2: Compilación limpia y pruebas completas.**

- [ ] **Step 3: Videos del usuario.** `asco.mp4`: a 60 fps y a 120 fps sin escalar; a 2x + 60 fps en los dos órdenes. `Fortnite.mp4`: a 60 fps sin escalar. Anotar fps de proceso, fotogramas repetidos, duración y audio. Salidas en `tests/media/out/`.

- [ ] **Step 4: Comparación de órdenes.** Para `asco.mp4` 2x + 60 fps: tiempo de cada orden y un mosaico del mismo fotograma interpolado en ambos, para que el usuario decida el orden por defecto.

- [ ] **Step 5: Calidad objetiva de la interpolación.** Reducir un tramo de `asco.mp4` a la mitad de fotogramas, llevarlo de vuelta al doble con FRUC, y medir PSNR de los fotogramas reconstruidos contra los originales que se quitaron. Comparar con la mezcla simple de vecinos (`ffmpeg tblend`) como referencia.

- [ ] **Step 6: Escribir `docs/m3-cierre.md`, enmendar el diseño (procesos auxiliares, una instancia por proceso) y commit.**

- [ ] **Step 7: Parada de hito.**
