# M5 — Cola de archivos y disposición adaptable: plan de implementación

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** La ventana admite una cola de imágenes y videos con ajustes por archivo, los procesa uno tras otro hacia una carpeta de lote con subcarpetas `Video` e `Img`, conserva la vista previa por archivo, y se reorganiza en tres disposiciones según la relación de aspecto de la ventana.

**Architecture:** La lógica de un archivo, hoy en `MainViewModel`, pasa a `QueueItemViewModel` (una por fila). `QueueViewModel` añade la lista, la selección, la carpeta del lote, "Aplicar a todos" y el recorrido lineal. La lógica pura sin interfaz (selector de disposición, planificador de salida, ajustes recordados) vive en un proyecto aparte, `RtxEnhancer.App.Logic`, sin WPF. Núcleo, motor y consola no cambian.

**Tech Stack:** C# / .NET 10, WPF con tema Fluent, xUnit.

**Spec:** `docs/superpowers/specs/2026-11-20-cola-y-disposicion-design.md` (manda sobre el diseño general en lo que lo contradiga).

## Global Constraints

- Las de M4 siguen vigentes: español al usuario, inglés en código, `es-ES` explícito para lo que se muestra, `InvariantCulture` para datos, modelos de vista sin tipos de `System.Windows.*` (salvo `ICommand`) ni de `RtxEnhancer.Engine`, 0 advertencias en producto, pruebas siempre con `--blame-hang-timeout 5m`, ninguna ejecución colgada en segundo plano, no escribir en `tests/media`.
- No se tocan: `src/core`, `include`, `src/RtxEnhancer.Engine`, `src/RtxEnhancer.Cli`, ni sus pruebas.
- Subcarpetas de salida: exactamente `Video` e `Img`. Son constantes de código, no textos de `UiText`.
- Nada que acabe en disco (carpetas, etiquetas de nombre) depende del idioma.
- Nunca se pregunta ni se confirma por archivo. Nunca se escribe sobre un archivo de entrada ni sobre uno existente: se usa `nombre (2)`, `nombre (3)`…
- Regla de tamaños: solo la vista previa crece con la ventana.
- Umbrales de disposición: vertical si ancho ÷ alto < 1,25; ultrapanorámico si ≥ 2,1; histéresis del 5 %.
- Medidas: horizontal, cola 280 px y ajustes 340 px; ultrapanorámico, cola 340 px y ajustes 620 px en dos columnas; vertical, tira de cola de 84 px, ajustes al alto de su contenido, vista previa mínimo 220 px de alto. Ventana mínima 520 × 600.

**Reglas de ejecución (fijadas por el usuario)**
- Subagentes Haiku. Tareas 1 y 2 en paralelo (proyectos distintos, sin referencia entre ellos hasta la tarea 3); tarea 3 después.
- Copia de trabajo principal. Cada tarea toca solo sus archivos. Sin git.
- No se debilita, borra ni omite una prueba para que pase. Máximo dos rondas de corrección por tarea.

## Review Focus

1. **Lote con un archivo que falla a la mitad**: la cola sigue; el fallo queda en su fila; el resumen final lo cuenta.
2. **Dos archivos con el mismo nombre desde carpetas distintas, o el mismo archivo añadido dos veces**: dos salidas distintas, ninguna pisa a la otra ni a un archivo existente.
3. **"Aplicar a todos" sobre filas donde el ajuste no vale**: se adapta, se marca, y no deja ninguna fila en un estado imposible de procesar.
4. **Cambiar de fila mientras se genera una vista previa**: la vista previa de la fila anterior no aparece en la nueva.
5. **Arrastrar el borde de la ventana justo en un umbral de disposición**: sin parpadeo entre modos.

---

### Task 1: Modelos de vista de la cola

**Files:**
- Create: `src/RtxEnhancer.App/ViewModels/QueueItemViewModel.cs`, `QueueViewModel.cs`
- Create: `src/RtxEnhancer.App/Services/IOutputPlanner.cs`, `ISettingsStore.cs`, `IShell.cs`
- Modify: `src/RtxEnhancer.App/Services/IEnhancerService.cs`, `ServiceTypes.cs`, `ViewModels/UiText.cs`
- Delete: `src/RtxEnhancer.App/ViewModels/MainViewModel.cs` (su lógica pasa a `QueueItemViewModel`)
- Modify: `src/RtxEnhancer.App/MainWindow.xaml`, `MainWindow.xaml.cs`, `App.xaml.cs`, `UiCommands.cs`, `SelfTest.cs`, `Services/EnhancerService.cs`: **solo lo mínimo para que el proyecto compile** (la tarea 3 los rehace). Se permite dejar la ventana como un marcador de posición y que `SelfTest` devuelva "no disponible" temporalmente.
- Create: `tests/RtxEnhancer.App.Tests/QueueItemViewModelTests.cs`, `QueueViewModelTests.cs`, `Fakes.cs` (planificador, ajustes y shell falsos)
- Delete / migrate: `tests/RtxEnhancer.App.Tests/MainViewModelTests.cs` y `CommandThreadTests.cs` → sus pruebas pasan a `QueueItemViewModelTests.cs`, adaptadas. `EnhancerServiceTests.cs` y `SelfTestEndToEndTests.cs` se excluyen temporalmente de la compilación con un `<Compile Remove>` comentado en el `.csproj` (la tarea 3 los restaura); no se borran.

**Interfaces — Produces (`RtxEnhancer.App`):**

```csharp
// Services — changes
// IEnhancerService: SuggestOutputPath(JobRequest) is replaced by
string SuggestOutputName(JobRequest request);        // file name only: "clip_2x_60fps.mp4"
// JobRequest.OutputPath stays (full path); JobRequest.Overwrite stays in the record and is always false.

public interface IOutputPlanner
{
    string SubfolderFor(MediaKind kind);             // "Img" or "Video"
    // null when the folder can be used; otherwise the reason (Spanish).
    string? ValidateBatchFolder(string? folder);
    // Full path under <batchFolder>\<subfolder>\ that does not exist on disk, is not in reserved, and is not
    // any of the input paths. Appends " (2)", " (3)"... before the extension when needed.
    string Resolve(string batchFolder, MediaKind kind, string fileName,
        IReadOnlyCollection<string> reserved, IReadOnlyCollection<string> inputPaths);
}
public sealed record AppSettings(string? BatchFolder, bool OpenFolderWhenDone);
public interface ISettingsStore { AppSettings Load(); void Save(AppSettings settings); }
public interface IShell
{
    void OpenFolder(string folder);
    // Files as given, plus the files directly inside any folder given (not recursive), in a stable order.
    IReadOnlyList<string> ExpandPaths(IEnumerable<string> paths);
    string DefaultBatchFolder { get; }               // "<user Videos>\RTX Enhancer"
}

// ViewModels
public enum QueueItemState { Probing, Queued, Processing, Done, Failed, Cancelled, Unsupported }

public sealed class QueueItemViewModel : ObservableObject
{
    // Same option surface and rules as the former MainViewModel for one file:
    //   Media, IsImage, IsVideo, FileInfoText,
    //   ScaleOptions/SelectedScale, IsExactScale, ExactWidthText/ExactHeightText, PresetCommand,
    //   OutputSizeText/OutputSizeIsError, QualityOptions/SelectedQuality/IsQualityEnabled,
    //   FpsOptions/SelectedFps, CodecOptions/SelectedCodec, FormatOptions/SelectedFormat,
    //   IsCompressionVisible/Compression, AlphaWarning,
    //   DurationSeconds, CursorSeconds, CursorText, PreviewLimitText, GeneratePreviewCommand,
    //   IsPreviewBusy, Preview, DividerPosition.
    public string InputPath { get; }
    public string DisplayName { get; }               // file name
    public QueueItemState State { get; }
    public string StateText { get; }                 // "En cola", "Procesando 43 %", "Listo", "Error", "Cancelado", "No admitido"
    public string? ErrorText { get; }                // reason for Failed / Unsupported
    public string SummaryText { get; }               // "2x · 60 fps", "4x", "60 fps", "3840×2160"
    public double ProgressFraction { get; }
    public bool IsEditable { get; }                  // true only in Queued
    public bool AdjustedNotice { get; }              // settings were adapted by "apply to all"; cleared on selection
    public string OutputName { get; set; }           // file name only; editing marks it user-edited
    public bool OutputNameEdited { get; }
    public ICommand ResetOutputNameCommand { get; }
    public string? ResultPath { get; }               // set when Done
    public bool IsValid { get; }  public string? InvalidReason { get; }   // can this row be processed as configured
    public ICommand RequeueCommand { get; }          // Done / Failed / Cancelled -> Queued
}

public sealed class QueueViewModel : ObservableObject, IAsyncDisposable
{
    public QueueViewModel(IEnhancerService service, IOutputPlanner planner, ISettingsStore settings,
        IShell shell, TimeSpan previewDebounce);

    public Task InitializeAsync();
    public string GpuStatusText { get; }  public string? StartupError { get; }  public bool IsReady { get; }

    public IReadOnlyList<QueueItemViewModel> Items { get; }      // observable collection semantics
    public QueueItemViewModel? Selected { get; set; }
    public bool HasItems { get; }
    public Task AddAsync(IEnumerable<string> paths);             // expands folders through IShell
    public ICommand RemoveSelectedCommand { get; }
    public ICommand RemoveFinishedCommand { get; }
    public ICommand ApplyToAllCommand { get; }                   // same kind as Selected
    public string ApplyToAllText { get; }                        // "Aplicar a todos los videos" / "…a todas las imágenes"

    public string BatchFolder { get; set; }
    public string? BatchFolderError { get; }
    public bool OpenFolderWhenDone { get; set; }
    public ICommand OpenFolderCommand { get; }

    public ICommand ProcessCommand { get; }  public ICommand CancelCommand { get; }
    public bool CanProcess { get; }  public string? CannotProcessReason { get; }
    public bool IsBusy { get; }
    public double BatchProgressFraction { get; }                 // (finished items + current fraction) / items in this run
    public string BatchProgressText { get; }                     // "Archivo 2 de 4 · quedan 03:10"
    public string? MessageText { get; }  public bool MessageIsError { get; }
}
```

Reglas (además de las del diseño, sección 4 y 5):

- **Fila.** Se crea en `Probing`; al terminar el sondeo pasa a `Queued`, o a `Unsupported` con el motivo. Una fila `Unsupported` no tiene opciones, no se procesa, y se puede quitar. Las reglas de opciones, tamaño, FPS, códec, formato, compresión y vista previa son las de M4, sin cambios. La confirmación de reemplazo y la ruta completa editable desaparecen: queda `OutputName`.
- **`OutputName`.** Mientras no esté editado, sigue a las opciones (`SuggestOutputName`). Vacío, con caracteres no válidos para nombre de archivo, o con separadores de carpeta → `IsValid` falso con motivo.
- **`SummaryText`.** Factor con coma (`1,5x`), tamaño exacto como `3840×2160`, FPS como `60 fps` solo si no es Original, unidos con ` · `. "Sin escalar" con 60 → `60 fps`.
- **Selección.** Al añadir, si no hay selección se selecciona la primera fila nueva. Al quitar la seleccionada, pasa a la siguiente (o a la anterior si era la última). Seleccionar una fila borra su `AdjustedNotice`.
- **Vista previa por fila.** Cada fila conserva su `Preview` mientras sus ajustes no cambien. Imagen: se genera sola (con el retardo) **solo para la fila seleccionada**; las no seleccionadas no generan. Video: con su botón. Al cambiar de fila, se cancela la generación en curso de la fila anterior; un resultado tardío nunca se publica en otra fila ni en una fila cuyos ajustes cambiaron. Con la cola procesando: sin vistas previas, con motivo.
- **"Aplicar a todos".** Copia escala, tamaño exacto, calidad, FPS, códec (video), formato y compresión (imagen) de `Selected` a las demás filas `Queued` de su tipo. Adaptación por fila, en este orden: FPS no permitido → Original; "Sin escalar" con FPS Original → 2x; factor o tamaño exacto no permitido → el mayor factor permitido para esa fila (4x, 3x, 2x, 1,5x, 1x); H.264 no permitido → HEVC. Si algo se adaptó, `AdjustedNotice` verdadero. No toca `OutputName` editado a mano. Tras aplicar, toda fila afectada tiene `IsValid` verdadero.
- **Carpeta del lote.** Valor inicial: `settings.Load().BatchFolder`, o `shell.DefaultBatchFolder` si es nulo. `BatchFolderError` según `planner.ValidateBatchFolder`. Cambiarla o cambiar `OpenFolderWhenDone` guarda los ajustes. `OpenFolderWhenDone` por defecto verdadero si no hay ajustes guardados.
- **`CanProcess`** falso con motivo cuando: no lista; ya procesando; carpeta no válida; ninguna fila `Queued`; alguna fila `Queued` con `IsValid` falso (el motivo nombra la primera).
- **Recorrido.** Toma las filas `Queued` en orden, incluidas las añadidas durante el recorrido. Para cada una: fija el nombre definitivo con `planner.Resolve` (reservando los ya asignados en este recorrido y excluyendo todas las rutas de entrada de la cola), `Processing`, llama al servicio, y pasa a `Done` (con `ResultPath`) o `Failed` (con el mensaje). Un fallo no detiene el recorrido.
- **Cancelar.** Cancela la fila en curso (`Cancelled`) y termina el recorrido; las pendientes siguen `Queued`.
- **Fin del recorrido.** `MessageText`: `Lote terminado: N listos, M con error` (y `, K cancelados` si hubo). Si no se canceló, hubo al menos un `Done` en este recorrido y `OpenFolderWhenDone` es verdadero → `shell.OpenFolder(BatchFolder)`.
- **Progreso del lote.** "Archivo i de n" cuenta las filas de este recorrido (crece si se añaden durante él). El tiempo restante es el de la fila en curso.
- **Quitar.** No se puede quitar la fila `Processing`. `RemoveFinishedCommand` quita `Done`, `Failed`, `Cancelled` y `Unsupported`.
- **`RequeueCommand`.** Devuelve la fila a `Queued`, borra error y resultado, y la hace editable.
- **Hilos.** Todo cambio observable (propiedades, colección, `CanExecuteChanged`) se publica por el contexto de sincronización capturado al construir `QueueViewModel`.
- **`DisposeAsync`.** Cancela recorrido y vistas previas, espera, libera el servicio.

- [ ] **Step 1: Escribir fakes y pruebas que fallan**

`Fakes.cs`: `FakeOutputPlanner` (implementa las reglas reales de `Resolve` sobre un conjunto de "archivos existentes" en memoria; registra llamadas), `FakeSettingsStore` (en memoria, cuenta guardados), `FakeShell` (carpetas simuladas con sus archivos; registra `OpenFolder`). `FakeEnhancerService` existente: añadir `SuggestOutputName` y poder programar fallo o espera por ruta de entrada.

```csharp
// QueueItemViewModelTests
// (migrated) every former MainViewModelTests case about options, size, fps, codec, format, compression,
//   alpha warning and preview, now on a single queue item; the overwrite-confirmation and full-path cases
//   are dropped; Same_as_input is replaced by the planner rule tested in QueueViewModelTests.
// Probing_then_queued / Unsupported_has_reason
// Summary_texts:          2x -> "2x"; 1.5x -> "1,5x"; 2x + 60 -> "2x · 60 fps"; Sin escalar + 120 -> "120 fps";
//                         Exacto 3840x2160 -> "3840×2160"
// Output_name_follows / Output_name_edited_sticks / Reset_output_name
// Output_name_invalid:    "", "a/b.mp4", "a\\b.mp4", "a:b.mp4", "a?.mp4" -> IsValid false with reason
// Not_editable_when_done: after Done, setting options has no effect and IsEditable is false
// Requeue:                Done/Failed/Cancelled -> Queued, ErrorText and ResultPath null, editable again
// (migrated) Command_changes_are_raised_on_the_captured_context

// QueueViewModelTests
// Startup:                Ready / Startup_failure / No_fruc / No_vsr as before, at queue level
// Add_files:              three paths -> three items in order; first selected; HasItems
// Add_folder_expands:     a folder with 2 files (and a subfolder with 1) -> 2 items
// Add_unsupported:        a text file -> item in Unsupported with reason; still listed; not processed
// Add_same_twice:         same path twice -> two items
// Add_while_processing:   an item added during a run is processed in the same run, last
// Select_clears_notice:   selecting an adjusted item clears AdjustedNotice
// Remove_selected_moves:  removing the selected item selects the next; removing the last selects the previous
// Remove_processing_refused / Remove_finished
// Apply_to_all_copies:    scale 3x + quality + fps 60 copied to other queued videos; images untouched
// Apply_adapts_fps:       target video already at 60 fps -> its FPS becomes Original, AdjustedNotice true
// Apply_adapts_scale:     4x not allowed on a huge video -> largest allowed factor, AdjustedNotice true
// Apply_adapts_no_upscale:"Sin escalar" + 60 copied to a 60 fps video -> Original + 2x, valid
// Apply_adapts_codec:     H.264 copied where output exceeds 4096 -> HEVC
// Apply_keeps_edited_name / Apply_skips_done_items / Apply_all_valid_after
// Apply_text:             selected video -> "Aplicar a todos los videos"; image -> "Aplicar a todas las imágenes"
// Batch_folder_default:   no saved settings -> shell.DefaultBatchFolder; OpenFolderWhenDone true
// Batch_folder_saved:     changing folder or checkbox saves settings once each
// Batch_folder_invalid:   planner reason -> BatchFolderError; CanProcess false
// Cannot_process_reasons: empty queue; invalid row (reason names it); busy
// Run_order_and_paths:    image + video -> requests arrive in order; output paths are
//                         <batch>\Img\<name> and <batch>\Video\<name>
// Run_unique_names:       two inputs named foto.jpg from different folders -> "foto_2x.jpg" and "foto_2x (2).jpg"
// Run_existing_on_disk:   planner knows "clip_2x.mp4" exists -> "clip_2x (2).mp4"
// Run_never_input:        resolved output is never equal to any input path of the queue
// Run_failure_continues:  second of three fails -> states Done, Failed, Done; message "Lote terminado: 2 listos, 1 con error"
// Run_item_progress:      progress report updates the item's ProgressFraction and StateText "Procesando 43 %"
// Run_batch_progress:     second of four at 50 % -> BatchProgressFraction ≈ 0.375; text starts "Archivo 2 de 4"
// Run_cancel:             cancel during item 2 of 3 -> Done, Cancelled, Queued; token cancelled; message counts it;
//                         a second ProcessCommand resumes with the remaining Queued item only
// Run_opens_folder:       OpenFolderWhenDone true and one Done -> shell.OpenFolder(batch) once
// Run_no_open_when_off / Run_no_open_when_all_failed / Run_no_open_when_cancelled
// Run_blocks_edits:       the item being processed is not editable; queued ones still are
// Preview_selected_only:  two images added -> exactly one PreviewAsync (for the selected one)
// Preview_kept_per_item:  select A (preview ready), select B, select A again -> no new PreviewAsync for A
// Preview_switch_discards:preview pending for A, select B, complete A's -> B.Preview null; A's token cancelled
// Preview_blocked_busy:   during a run GeneratePreview cannot execute, with reason
// Dispose_cancels
```

- [ ] **Step 2: Comprobar que fallan.** `dotnet test tests\RtxEnhancer.App.Tests -c Release -v minimal --blame-hang-timeout 5m`
- [ ] **Step 3: Implementar.**
- [ ] **Step 4: Comprobar que pasan**, tres veces seguidas, 0 advertencias. El proyecto de la app compila.
- [ ] **Step 5: Informe.** Archivos, recuentos, lista de pruebas de M4 migradas / eliminadas con motivo, desviaciones, y qué quedó como marcador de posición para la tarea 3.

---

### Task 2: Lógica pura — disposición, salida y ajustes recordados

**Files:**
- Create: `src/RtxEnhancer.App.Logic/RtxEnhancer.App.Logic.csproj` (`net10.0`, sin WPF, sin referencias a otros proyectos)
- Create: `src/RtxEnhancer.App.Logic/LayoutSelector.cs`, `BatchOutputPlanner.cs`, `JsonSettingsStore.cs`, `PathExpander.cs`
- Create: `tests/RtxEnhancer.App.Logic.Tests/RtxEnhancer.App.Logic.Tests.csproj`, `LayoutSelectorTests.cs`, `BatchOutputPlannerTests.cs`, `JsonSettingsStoreTests.cs`, `PathExpanderTests.cs`
- No tocar `RtxEnhancer.sln` (lo hace la tarea 1 con sus proyectos; la tarea 3 añade estos dos).

**Interfaces — Produces (`RtxEnhancer.App.Logic`):**

```csharp
public enum LayoutMode { Portrait, Landscape, Ultrawide }
public sealed class LayoutSelector
{
    public const double PortraitBelow = 1.25;
    public const double UltrawideFrom = 2.1;
    public const double Hysteresis = 0.05;
    public LayoutMode Current { get; private set; }      // starts as Landscape
    // Returns the mode for this client size, with hysteresis relative to Current. Non-positive sizes keep Current.
    public LayoutMode Update(double width, double height);
    public static LayoutMode ForAspect(double aspect);   // no hysteresis
}

public enum OutputKind { Image, Video }
public sealed class BatchOutputPlanner
{
    public const string ImageFolder = "Img";
    public const string VideoFolder = "Video";
    public BatchOutputPlanner(Func<string, bool> fileExists, Func<string, bool> directoryExists,
        Func<string, bool> canWrite);
    public static string SubfolderFor(OutputKind kind);
    public string? ValidateBatchFolder(string? folder);  // null = usable; else reason in Spanish
    public string Resolve(string batchFolder, OutputKind kind, string fileName,
        IReadOnlyCollection<string> reserved, IReadOnlyCollection<string> inputPaths);
}

public sealed record StoredSettings(string? BatchFolder, bool OpenFolderWhenDone);
public sealed class JsonSettingsStore
{
    public JsonSettingsStore(string filePath);           // e.g. %APPDATA%\RtxEnhancer\settings.json
    public StoredSettings Load();                        // defaults (null, true) when missing or unreadable
    public void Save(StoredSettings settings);           // creates the folder; atomic (temp file + replace)
}

public static class PathExpander
{
    // Files as given; for each folder, its direct files (not recursive). Order: as given, folder contents
    // sorted by name with StringComparer.OrdinalIgnoreCase. Missing paths are dropped. No duplicates removed.
    public static IReadOnlyList<string> Expand(IEnumerable<string> paths);
}
```

Reglas:
- **`LayoutSelector.Update`.** Desde Landscape: pasa a Portrait si `aspect < 1.25 · (1 − 0.05)`; a Ultrawide si `aspect ≥ 2.1 · (1 + 0.05)`. Desde Portrait: sale si `aspect ≥ 1.25 · 1.05`. Desde Ultrawide: sale si `aspect < 2.1 · 0.95`. Al salir de un modo extremo se evalúa `ForAspect` (puede saltar de Portrait a Ultrawide directamente). El primer `Update` tras construir usa `ForAspect` sin histéresis.
- **`ValidateBatchFolder`.** Nulo o vacío → motivo. Ruta no absoluta o con caracteres no válidos → motivo. Si la carpeta existe: `canWrite` falso → motivo. Si no existe: es válida si alguna carpeta ascendiente existe y se puede escribir en ella (se creará al procesar).
- **`Resolve`.** Base `<batch>\<Img|Video>\<fileName>`. Mientras la ruta exista en disco, esté en `reserved` o en `inputPaths` (comparaciones sin distinguir mayúsculas, sobre rutas completas normalizadas): `nombre (2).ext`, `nombre (3).ext`… `fileName` con separadores de carpeta o vacío → `ArgumentException`.
- **`JsonSettingsStore`.** JSON con `System.Text.Json`. Archivo ausente, vacío, dañado o con tipos inesperados → valores por defecto, sin excepción. `Save` nunca deja un archivo a medio escribir.

- [ ] **Step 1: Escribir las pruebas que fallan**

```csharp
// LayoutSelectorTests
// ForAspect:             0.56 -> Portrait; 1.0 -> Portrait; 1.24 -> Portrait; 1.25 -> Landscape; 1.78 -> Landscape;
//                        2.09 -> Landscape; 2.1 -> Ultrawide; 2.39 -> Ultrawide
// Real_screens:          Update(1080,1920) Portrait; Update(1920,1080) Landscape; Update(3440,1440) Ultrawide;
//                        Update(2560,1440) Landscape; Update(1920,1200) Landscape
// First_update_no_hyst:  new selector, Update(1260,1000) (1.26) -> Landscape; new selector, Update(1240,1000) -> Portrait
// Hysteresis_down:       at Landscape, Update(1200,1000) (1.20) stays Landscape; Update(1180,1000) (1.18) -> Portrait
// Hysteresis_up:         at Portrait, Update(1300,1000) (1.30) stays Portrait; Update(1320,1000) (1.32) -> Landscape
// Hysteresis_ultra:      at Landscape, Update(2180,1000) stays; Update(2210,1000) -> Ultrawide;
//                        at Ultrawide, Update(2000,1000) stays; Update(1990,1000) -> Landscape
// No_flicker:            sweeping the width 1150..1350 and back in steps of 1 px (height 1000) changes mode
//                        exactly once in each direction
// Jump:                  at Portrait, Update(3440,1440) -> Ultrawide in one step
// Bad_sizes:             Update(0,100), Update(100,0), Update(-1,-1), NaN -> Current unchanged

// BatchOutputPlannerTests
// Subfolders:            Image -> "Img"; Video -> "Video" (exact strings)
// Resolve_basic:         ("D:\out", Video, "clip_2x.mp4") -> "D:\out\Video\clip_2x.mp4"
// Resolve_image:         -> "D:\out\Img\foto_2x.jpg"
// Resolve_exists:        file exists -> "clip_2x (2).mp4"; that one too -> "clip_2x (3).mp4"
// Resolve_reserved:      path in reserved (different case) -> " (2)"
// Resolve_not_input:     base path equals an input path -> " (2)"
// Resolve_no_extension / Resolve_multi_dot ("a.b.c.png" -> "a.b.c (2).png")
// Resolve_bad_name:      "", "a\\b.mp4", "a/b.mp4" -> ArgumentException
// Validate:              null/"" -> reason; "relativa\x" -> reason; existing writable -> null;
//                        existing read-only -> reason; missing with existing writable parent -> null;
//                        missing with no existing ancestor -> reason
// JsonSettingsStoreTests: Missing_file_defaults (null, true); Roundtrip; Creates_folder;
//                        Corrupt_file_defaults ("{", "", "[]", wrong types); Overwrites; No_temp_left;
//                        Unicode_path ("carpeta ñ")
// PathExpanderTests:     Files_kept_in_order; Folder_direct_files_sorted; Not_recursive; Missing_dropped;
//                        Mixed_files_and_folders; Duplicates_kept
```

- [ ] **Step 2: Comprobar que fallan.** `dotnet test tests\RtxEnhancer.App.Logic.Tests -c Release -v minimal --blame-hang-timeout 5m`
- [ ] **Step 3: Implementar.**
- [ ] **Step 4: Comprobar que pasan**, tres veces seguidas, 0 advertencias.
- [ ] **Step 5: Informe.** Archivos, recuentos, desviaciones.

---

### Task 3: Ventana de tres disposiciones, servicio y autoprueba

Empieza cuando las tareas 1 y 2 están aceptadas.

**Files:**
- Modify: `RtxEnhancer.sln` (añadir `RtxEnhancer.App.Logic` y sus pruebas), `src/RtxEnhancer.App/RtxEnhancer.App.csproj` (referencia a `App.Logic`)
- Create: `src/RtxEnhancer.App/Services/OutputPlannerAdapter.cs`, `SettingsStoreAdapter.cs`, `WindowsShell.cs` (implementan `IOutputPlanner`, `ISettingsStore`, `IShell` sobre `App.Logic` y Windows)
- Modify: `src/RtxEnhancer.App/Services/EnhancerService.cs` (`SuggestOutputName`; crea la subcarpeta de salida antes de procesar)
- Replace: `src/RtxEnhancer.App/MainWindow.xaml`, `MainWindow.xaml.cs`, `App.xaml.cs`, `SelfTest.cs`; retirar `UiCommands.cs` si ya no hace falta
- Create: `src/RtxEnhancer.App/Controls/QueueList.xaml(.cs)`, `SettingsPanel.xaml(.cs)`, `PreviewPanel.xaml(.cs)`, `FooterBar.xaml(.cs)`
- Modify: `tests/RtxEnhancer.App.Tests/RtxEnhancer.App.Tests.csproj` (restaurar los archivos excluidos), `EnhancerServiceTests.cs`, `SelfTestEndToEndTests.cs`

**Ventana.** Los cuatro bloques (cola, vista previa, ajustes, pie) son controles de usuario enlazados a `QueueViewModel` / `Selected`. `MainWindow` los coloca según `LayoutSelector`, que se actualiza en `SizeChanged` con el tamaño del área cliente. Al cambiar de modo se recolocan **los mismos** controles (no se crean otros), de modo que el estado visible (posición del divisor, video en reproducción, desplazamiento) se conserva.

- **Horizontal:** columnas `280 | * | 340`. Cola como lista vertical; cada fila en dos líneas (nombre; resumen y estado).
- **Ultrapanorámico:** columnas `340 | * | 620`. Fila de cola en una línea (nombre · resumen, estado a la derecha). Ajustes en dos columnas.
- **Vertical:** filas `Auto (título) | 84 (cola) | * (vista previa, mín. 220) | Auto (ajustes) | Auto (pie)`. Cola como tira horizontal desplazable. Ajustes en dos columnas. Si el alto no alcanza, los ajustes se desplazan por dentro y la vista previa conserva sus 220 px.
- En los tres modos solo la celda de la vista previa usa tamaño proporcional (`*`).
- Ventana mínima 520 × 600; tamaño inicial 1280 × 760.
- **Cola:** botones Añadir (diálogo de selección múltiple), Quitar, "Quitar los terminados"; zona para soltar archivos y carpetas (toda la ventana acepta soltar). Fila: nombre, resumen, estado; barra fina de progreso si está procesando; icono o color de error del tema si falló, con el motivo como información emergente; marca "Ajustes adaptados".
- **Ajustes:** los de M4 para `Selected`, más nombre de salida con botón de volver al sugerido, y el botón "Aplicar a todos…". Sin selección, o fila no editable: controles desactivados; fila terminada: botón "Volver a poner en cola".
- **Pie:** "Procesar cola" (acento), Cancelar (visible con `IsBusy`), carpeta del lote (texto, botón de elegir con `OpenFolderDialog`, botón "Abrir carpeta"), casilla "Abrir la carpeta al terminar", barra y texto de progreso del lote, línea de mensaje.
- Estado vacío: la zona de vista previa invita a arrastrar o añadir.
- Código subyacente solo para: soltar, diálogos, cierre (esperar `DisposeAsync`), y `SizeChanged` → `LayoutSelector` → recolocar.
- Estilos del tema Fluent; pinceles de énfasis (`AccentFillColorDefaultBrush`, `TextOnAccentFillColorPrimaryBrush`, `ControlFillColorDefaultBrush`, `ControlStrokeColorDefaultBrush`, `TextFillColorPrimaryBrush`) para los botones de opción, como ya hace la ventana actual. Colores fijos solo en la vista previa.
- `AutomationProperties.Name` en filas y botones de opción.
- Argumentos de línea de órdenes: cada ruta existente se añade a la cola al arrancar.

**Autoprueba.** `RtxEnhancer.exe --selftest --out <carpeta> <entrada> [<entrada>…] [--fps 60] [--scale 2|none]` construye servicio y `QueueViewModel` sin ventana, añade los archivos, aplica las opciones a todos, procesa la cola con esa carpeta de lote y sin abrir el Explorador, e imprime una línea por archivo (`Listo: <ruta>` o `Error: <archivo>: <motivo>`). Código de salida 0 si todos quedaron listos; 1 si alguno falló; 2 por uso incorrecto.

- [ ] **Step 1: Escribir las pruebas que fallan**

```csharp
// EnhancerServiceTests (restored and adapted): SuggestOutputName returns a bare file name; the rest as in M4.
// SelfTestEndToEndTests (3 min timeout per process, kill on timeout):
// Batch_mixed:          one image + one video -> exit 0; <out>\Img\<image>_2x.png and <out>\Video\<video>_2x.mp4 exist
// Batch_same_names:     two images named "foto.png" from two folders -> "foto_2x.png" and "foto_2x (2).png" in Img
// Batch_one_bad:        image + text file + video -> exit 1; both good outputs exist; stderr or stdout has the
//                       "Error:" line for the text file
// Batch_fps:            video with "--fps 60 --scale none" -> output at 60 fps under Video
// Batch_existing:       run the same batch twice into the same folder -> second run writes " (2)" files; first untouched
// No_window / Bad_usage (exit 2)
// LayoutPlacementTests (STA thread, no GPU; create MainWindow with fakes, do not show it, or show it off-screen):
// Columns_landscape:    after applying Landscape, the queue column is 280, settings 340, preview is star-sized
// Columns_ultrawide:    340 / star / 620
// Rows_portrait:        queue row 84, preview row star-sized with MinHeight 220
// Same_instances:       the four panel instances are the same objects before and after changing mode
// Only_preview_star:    in each mode exactly one row/column definition is star-sized
```

- [ ] **Step 2: Comprobar que fallan.**
- [ ] **Step 3: Implementar.**
- [ ] **Step 4: Comprobar que pasan.** `dotnet test RtxEnhancer.sln -c Release -v minimal --blame-hang-timeout 5m`: todo en verde, incluidas las pruebas de motor y consola (sin cambios), 0 advertencias en la app.
- [ ] **Step 5: Arranque manual.** Lanzar la app con dos archivos como argumentos; comprobar que sigue viva a los 10 s con ventana; cerrarla; código de salida 0.
- [ ] **Step 6: Informe.** Archivos, recuentos, salida literal de una autoprueba de lote, desviaciones, y la lista concreta de lo que no se pudo comprobar sin mirar la ventana.

---

### Task 4: Verificación visual y cierre (modelo principal)

- [ ] **Step 1: Revisar y hacer commit de cada tarea aceptada.**
- [ ] **Step 2: Todas las pruebas** (núcleo, motor, consola, app, lógica).
- [ ] **Step 3: Las tres disposiciones.** Capturas de la ventana con varios archivos del usuario cargados, en proporción 9:16, 16:9 y 21:9; y durante un lote en marcha.
- [ ] **Step 4: Recorrido de Review Focus:** lote con un archivo no válido; nombres repetidos; "Aplicar a todos" con un video a 60 fps de por medio; cambio de fila durante una vista previa; redimensionar alrededor de un umbral.
- [ ] **Step 5: Lote real** con las imágenes y los dos videos de `tests/media` hacia una carpeta de salida; comprobar estructura `Img` / `Video`, y que la carpeta se abre al terminar.
- [ ] **Step 6: `docs/m5-cierre.md`, commit, parada de hito.**
