# M0 — Pruebas de riesgo: plan de implementación

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Responder por escrito los tres riesgos de la sección 3 del diseño (FRUC en serie RTX 50, límites de VSR, resolución máxima de FRUC) y medir el coste de la tubería con ffmpeg, antes de congelar `rtxenh.h`.

**Architecture:** Tres programas desechables e independientes en `spikes/`, uno por riesgo. No comparten código ni archivos. Su código no se reutiliza en M1; solo sus conclusiones.

**Tech Stack:** C++ (MSVC v145, x64, Direct3D 11), NGX VSR del RTX Video SDK 1.1.0, `NvOFFRUC.dll` del Optical Flow SDK 5.0.7, C# / .NET 10, `ffmpeg` y `ffprobe` de PATH, PowerShell 7.

**Spec:** `docs/superpowers/specs/2026-11-20-rtx-enhancer-design.md`

**Alcance:** este plan cubre solo el hito M0. Cada hito posterior (M1–M4) tiene su propio plan, escrito después de la revisión del usuario al cierre del hito anterior. El plan de M1 depende de las conclusiones de M0.

## Global Constraints

- Solo x64. NGX no admite x86.
- SDK ya extraídos en `third_party/rtx_video_sdk`, `third_party/optical_flow_sdk`, `third_party/video_codec_sdk`. `third_party/` y los `.zip` están fuera de git: no añadirlos nunca.
- MSBuild: `C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe`. Toolset `v145`. Windows SDK `10.0.26100.0`. No hay CMake: los proyectos C++ son `.vcxproj` escritos a mano.
- Proyectos C#: `net10.0`, compilados con `dotnet build -c Release`.
- Fotogramas crudos: 8 bits por canal, 4 canales, `stride = ancho * 4`, sin cabecera.
- Todas las salidas de ejecución van a `spikes/out/` (fuera de git).
- Las pruebas son desechables: sin pruebas unitarias, sin pulido. Sí deben fallar con un mensaje claro y código de salida distinto de 0.

**Reglas de ejecución (fijadas por el usuario)**
- Tareas 1, 2 y 3: un subagente Haiku cada una, las tres en paralelo.
- Los subagentes trabajan en la copia de trabajo principal, no en worktrees (un worktree no tendría `third_party/`). Cada uno toca solo su carpeta `spikes/<nombre>/`.
- Los subagentes no ejecutan ningún comando de git. Los commits los hace el modelo principal tras revisar.
- Los subagentes pueden compilar y hacer ejecuciones cortas para comprobar que funciona. Las mediciones de tiempo las hace el modelo principal en la tarea 4, en serie.
- Revisión de cada tarea: modelo principal. Máximo dos rondas de corrección; a la tercera se consulta al usuario.

## Review Focus

1. Equipo con gráfica integrada además de la RTX: el dispositivo D3D11 debe crearse sobre el adaptador NVIDIA (VendorId `0x10DE`), no sobre el adaptador por defecto. Tareas 1 y 2.
2. Al leer una textura con `Map`, `RowPitch` puede ser mayor que `ancho * 4`: hay que copiar fila a fila. Tareas 1 y 2.
3. Tubería con ffmpeg: si no se lee stderr de ambos procesos de forma asíncrona, el proceso se bloquea al llenarse el búfer. Tarea 3.
4. Una lectura de stdout puede devolver menos bytes que un fotograma completo: hay que acumular hasta tener `ancho * alto * 4` bytes. Tarea 3.
5. DLL de NVIDIA ausente junto al `.exe` (`nvngx_vsr.dll`, `NvOFFRUC.dll`, `cudart64_110.dll`): el fallo debe nombrar la DLL que falta. Tareas 1 y 2.

Cada tarea incluye un paso que comprueba los puntos que le corresponden.

---

### Task 1: Prueba de VSR sobre una imagen

**Files:**
- Create: `spikes/vsr_png/vsr_spike.cpp`
- Create: `spikes/vsr_png/vsr_spike.vcxproj`
- Create: `spikes/vsr_png/run.ps1`
- Create: `spikes/vsr_png/matrix.ps1`

**Referencias (solo lectura):**
- `third_party/rtx_video_sdk/samples/RTX_Video_API/rtx_video_api.h`
- `third_party/rtx_video_sdk/samples/RTX_Video_API/rtx_video_api_dx11_impl.cpp`
- `third_party/rtx_video_sdk/samples/RTX_Video_API/RTX_Video_API.vcxproj` (rutas de inclusión y bibliotecas)
- `third_party/rtx_video_sdk/doc/NVIDIA_RTX_Video_SDK_Programming_Guide.pdf`

**Interfaces:**
- Consumes: `rtx_video_api_dx11_create(ID3D11Device*, API_BOOL THDREnable, API_BOOL VSREnable)`, `rtx_video_api_dx11_evaluate(ID3D11Texture2D* in, ID3D11Texture2D* out, API_RECT inRect, API_RECT outRect, API_VSR_Setting*, API_THDR_Setting*)`, `rtx_video_api_dx11_shutdown()`.
- Produces: `vsr_spike.exe <in.rgba> <inW> <inH> <outW> <outH> <quality> <out.rgba> [iteraciones]`. Imprime en stdout una línea `OK ms_per_frame=<n>` o en stderr `FAIL <motivo>` con código de salida 1.

- [ ] **Step 1: Crear `vsr_spike.vcxproj`**

Aplicación de consola, `x64`, configuración `Release`, toolset `v145`, C++17, `/MD`. Compila `vsr_spike.cpp` y, directamente desde el SDK, `rtx_video_api_dx11_impl.cpp`. Directorios de inclusión: `third_party/rtx_video_sdk/include`, `third_party/rtx_video_sdk/samples/RTX_Video_API` y los demás que use `RTX_Video_API.vcxproj`. Enlaza `third_party/rtx_video_sdk/lib/Windows/x64/nvsdk_ngx_d.lib`, `d3d11.lib`, `dxgi.lib`. Salida en `spikes/vsr_png/bin/`. Paso posterior a la compilación: copiar `third_party/rtx_video_sdk/bin/Windows/x64/rel/nvngx_vsr.dll` junto al `.exe`.

- [ ] **Step 2: Escribir `vsr_spike.cpp`**

Flujo: enumerar adaptadores con DXGI y elegir el primero con `VendorId == 0x10DE` → `D3D11CreateDevice` sobre ese adaptador → `rtx_video_api_dx11_create(dev, 0, 1)` → textura de entrada `DXGI_FORMAT_R8G8B8A8_UNORM` cargada desde el archivo → textura de salida del mismo formato con `D3D11_BIND_UNORDERED_ACCESS | D3D11_BIND_SHADER_RESOURCE` → `rtx_video_api_dx11_evaluate` con rectángulos completos y `QualityLevel = quality` → copiar a una textura `D3D11_USAGE_STAGING`, `Map`, escribir fila a fila respetando `RowPitch` → `shutdown`.

Medición: repetir `evaluate` `iteraciones` veces (por defecto 20), descartar la primera, promediar con `QueryPerformanceCounter`. Forzar el fin del trabajo de GPU antes de parar el reloj (el `Map` de la textura staging lo hace).

Errores con mensaje propio: sin adaptador NVIDIA; tamaño de archivo distinto de `inW * inH * 4`; `create` falla; `evaluate` falla; `nvngx_vsr.dll` ausente junto al `.exe` (comprobarlo antes de `create`).

- [ ] **Step 3: Compilar**

Run: `& "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe" spikes\vsr_png\vsr_spike.vcxproj /p:Configuration=Release /p:Platform=x64 /v:minimal`
Expected: `0 Error(s)` y `spikes\vsr_png\bin\vsr_spike.exe` junto a `nvngx_vsr.dll`.

- [ ] **Step 4: Escribir `run.ps1`**

Genera la imagen de prueba, la escala 2x y deja un PNG para inspección visual:

```powershell
$out = "$PSScriptRoot\..\out"; New-Item -ItemType Directory -Force $out | Out-Null
ffmpeg -y -v error -f lavfi -i testsrc2=size=1280x720 -frames:v 1 "$out\vsr_in.png"
ffmpeg -y -v error -i "$out\vsr_in.png" -f rawvideo -pix_fmt rgba "$out\vsr_in.rgba"
& "$PSScriptRoot\bin\vsr_spike.exe" "$out\vsr_in.rgba" 1280 720 2560 1440 4 "$out\vsr_out.rgba"
if ($LASTEXITCODE -ne 0) { exit 1 }
ffmpeg -y -v error -f rawvideo -pix_fmt rgba -s 2560x1440 -i "$out\vsr_out.rgba" "$out\vsr_out.png"
```

- [ ] **Step 5: Ejecutar `run.ps1`**

Run: `pwsh spikes\vsr_png\run.ps1`
Expected: línea `OK ms_per_frame=...`, y `spikes\out\vsr_out.png` de 2560×1440 con la carta de prueba reconocible y colores correctos (rojo y azul no intercambiados).

- [ ] **Step 6: Escribir `matrix.ps1`**

Para cada combinación de entrada {1280×720, 1920×1080, 3840×2160} × factor {1, 1.5, 2, 3, 4} × calidad {1, 2, 3, 4}: genera la entrada con `testsrc2`, ejecuta `vsr_spike.exe` y añade una fila a `spikes/out/vsr_matrix.csv` con columnas `inW,inH,outW,outH,quality,result,ms_per_frame`. `result` es `OK` o el texto tras `FAIL`. No se detiene ante un fallo: un `FAIL` es un dato. No ejecutar la matriz completa en esta tarea; solo comprobar que arranca con una combinación.

- [ ] **Step 7: Comprobar los fallos**

Run: renombrar temporalmente `spikes\vsr_png\bin\nvngx_vsr.dll` y ejecutar `run.ps1`; restaurar el nombre después.
Expected: `FAIL` con un mensaje que nombra `nvngx_vsr.dll`, código de salida 1.

- [ ] **Step 8: Informe**

Entregar al modelo principal: archivos creados, salida de los pasos 3, 5 y 7, y cualquier desviación respecto a este plan. Sin commit.

---

### Task 2: Prueba de FRUC en la RTX 5070 Ti

**Files:**
- Create: `spikes/fruc/fruc_spike.cpp`
- Create: `spikes/fruc/fruc_spike.vcxproj`
- Create: `spikes/fruc/run.ps1`
- Create: `spikes/fruc/sizes.ps1`

**Referencias (solo lectura):**
- `third_party/optical_flow_sdk/NvOFFRUC/Interface/NvOFFRUC.h`
- `third_party/optical_flow_sdk/NvOFFRUC/NvOFFRUCSample/src/FrameGenerator.cpp` y `NvOFFRUCSample.cpp` (uso real de la API)
- `third_party/optical_flow_sdk/NvOFFRUC/NvOFFRUCSample/inc/SecureLibraryLoader.h`
- `third_party/optical_flow_sdk/Doc/NVOFA_FRUC.pdf`

**Interfaces:**
- Consumes: de `NvOFFRUC.dll`, por `LoadLibrary` + `GetProcAddress` con los nombres `CreateProcName`, `RegisterResourceProcName`, `ProcessProcName`, `DestroyProcName` definidos en `NvOFFRUC.h`; estructuras `NvOFFRUC_CREATE_PARAM`, `NvOFFRUC_REGISTER_RESOURCE_PARAM`, `NvOFFRUC_PROCESS_IN_PARAMS`, `NvOFFRUC_PROCESS_OUT_PARAMS`.
- Produces: `fruc_spike.exe <a.raw> <b.raw> <W> <H> <out.raw> [iteraciones]`. `a` y `b` son dos fotogramas consecutivos; `out` es el fotograma interpolado en el punto medio. Imprime `OK ms_per_frame=<n>` o `FAIL <estado NvOFFRUC_STATUS y su texto>` con código de salida 1.

- [ ] **Step 1: Crear `fruc_spike.vcxproj`**

Aplicación de consola, `x64`, `Release`, toolset `v145`, C++17. Directorio de inclusión: `third_party/optical_flow_sdk/NvOFFRUC/Interface`. Enlaza `d3d11.lib`, `dxgi.lib`. Salida en `spikes/fruc/bin/`. Paso posterior: copiar `NvOFFRUC.dll` y `cudart64_110.dll` desde `third_party/optical_flow_sdk/NvOFFRUC/NvOFFRUCSample/bin/win64/` junto al `.exe`.

- [ ] **Step 2: Escribir `fruc_spike.cpp`**

Usar recursos Direct3D 11 (el tipo de recurso DirectX de `NvOFFRUCResourceType`) y el formato de superficie ARGB de 8 bits del enumerado de `NvOFFRUC.h`. Seguir `FrameGenerator.cpp` para: creación del dispositivo, banderas de las texturas, número mínimo de recursos a registrar, orden de llamadas y uso de marcas de tiempo.

Flujo: adaptador NVIDIA (`VendorId == 0x10DE`) → dispositivo D3D11 → cargar DLL y resolver las cuatro funciones → `Create` con `W`, `H` → crear y registrar las texturas → procesar `a` con marca de tiempo 0 y `b` con marca de tiempo `1/30` s, pidiendo el fotograma interpolado en `1/60` s → leer la textura de salida con una textura staging, respetando `RowPitch` → `Destroy`.

El formato del archivo crudo en disco (orden de canales) es el que corresponda al formato de superficie elegido; anotarlo en un comentario al inicio del archivo y usar el mismo `-pix_fmt` en `run.ps1`.

Errores con mensaje propio: sin adaptador NVIDIA; `NvOFFRUC.dll` o `cudart64_110.dll` ausentes (nombrar cuál); cada llamada de la API que no devuelva éxito, imprimiendo el valor numérico de `NvOFFRUC_STATUS` y su texto.

- [ ] **Step 3: Compilar**

Run: `& "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe" spikes\fruc\fruc_spike.vcxproj /p:Configuration=Release /p:Platform=x64 /v:minimal`
Expected: `0 Error(s)` y `spikes\fruc\bin\fruc_spike.exe` junto a las dos DLL.

- [ ] **Step 4: Escribir `run.ps1`**

Genera dos fotogramas consecutivos de `testsrc2` (patrón en movimiento) a 1920×1080 y 30 fps como archivos crudos, ejecuta `fruc_spike.exe` y convierte entrada A, salida y entrada B a `spikes/out/fruc_a.png`, `fruc_mid.png`, `fruc_b.png`. Sale con código 1 si `fruc_spike.exe` falla.

- [ ] **Step 5: Ejecutar `run.ps1`**

Run: `pwsh spikes\fruc\run.ps1`
Expected: `OK ms_per_frame=...`. En `fruc_mid.png` los elementos móviles de la carta quedan en una posición intermedia entre `fruc_a.png` y `fruc_b.png`, sin colores intercambiados.

Si falla con un estado de "no soportado" o similar: **no intentar rodearlo**. Ese resultado es la respuesta al riesgo. Entregar el informe con el estado exacto.

- [ ] **Step 6: Escribir `sizes.ps1`**

Para cada tamaño {1280×720, 1920×1080, 2560×1440, 3840×2160, 7680×4320}: genera los dos fotogramas, ejecuta `fruc_spike.exe` y añade una fila a `spikes/out/fruc_sizes.csv` con columnas `W,H,result,ms_per_frame`. No se detiene ante un fallo. En esta tarea solo comprobar que arranca con el primer tamaño.

- [ ] **Step 7: Comprobar los fallos**

Run: renombrar temporalmente `spikes\fruc\bin\NvOFFRUC.dll` y ejecutar `run.ps1`; restaurar después.
Expected: `FAIL` con un mensaje que nombra `NvOFFRUC.dll`, código de salida 1.

- [ ] **Step 8: Informe**

Entregar al modelo principal: archivos creados, salida de los pasos 3, 5 y 7, formato de superficie y `-pix_fmt` usados, número de recursos registrados, y cualquier desviación. Sin commit.

---

### Task 3: Prueba de tubería con ffmpeg

**Files:**
- Create: `spikes/ffpipe/ffpipe.csproj`
- Create: `spikes/ffpipe/Program.cs`
- Create: `spikes/ffpipe/run.ps1`

**Interfaces:**
- Consumes: `ffmpeg` y `ffprobe` de PATH.
- Produces: `ffpipe <entrada> <salida.mp4> [--hwdec]`. Copia cada fotograma sin modificarlo. Imprime `OK frames=<n> seconds=<s> fps=<n/s>` o `FAIL <motivo>` con código de salida 1.

- [ ] **Step 1: Crear `ffpipe.csproj`**

Aplicación de consola `net10.0`, `Nullable` activado, sin paquetes externos.

- [ ] **Step 2: Escribir `Program.cs`**

1. `ffprobe -v error -select_streams v:0 -show_entries stream=width,height,r_frame_rate -of json <entrada>` → ancho, alto, fps como fracción `num/den`.
2. Proceso decodificador: `ffmpeg -v error [-hwaccel cuda] -i <entrada> -map 0:v:0 -f rawvideo -pix_fmt bgra -`. `--hwdec` añade `-hwaccel cuda`.
3. Proceso codificador: `ffmpeg -v error -y -f rawvideo -pix_fmt bgra -s <W>x<H> -r <num/den> -i - -i <entrada> -map 0:v -map 1:a? -c:v hevc_nvenc -pix_fmt yuv420p -c:a copy <salida>`.
4. Bucle: leer de la salida estándar del decodificador hasta completar exactamente `W * H * 4` bytes por fotograma (acumulando lecturas parciales), escribirlo en la entrada estándar del codificador, contar. Fin de flujo con un fotograma incompleto → `FAIL`.
5. Leer stderr de ambos procesos de forma asíncrona durante toda la ejecución, guardando las últimas líneas.
6. Cerrar la entrada del codificador, esperar a ambos procesos. Código de salida distinto de 0 en cualquiera → `FAIL` con las últimas líneas de su stderr, y borrar `<salida>`.
7. Medir el tiempo total con `Stopwatch`.

- [ ] **Step 3: Compilar**

Run: `dotnet build spikes\ffpipe\ffpipe.csproj -c Release -v minimal`
Expected: `0 Error(s)`.

- [ ] **Step 4: Escribir `run.ps1`**

Genera dos entradas con audio y comprueba la salida de cada una con `ffprobe`:

```powershell
$out = "$PSScriptRoot\..\out"; New-Item -ItemType Directory -Force $out | Out-Null
foreach ($s in '1920x1080','3840x2160') {
  $in = "$out\pipe_in_$s.mp4"; $res = "$out\pipe_out_$s.mp4"
  ffmpeg -y -v error -f lavfi -i "testsrc2=size=${s}:rate=30" -f lavfi -i "sine=frequency=440" -t 10 -c:v hevc_nvenc -c:a aac $in
  dotnet "$PSScriptRoot\bin\Release\net10.0\ffpipe.dll" $in $res
  if ($LASTEXITCODE -ne 0) { exit 1 }
}
```

Tras cada salida, comparar entrada y salida con `ffprobe -count_frames`: mismo número de fotogramas de video, misma resolución, mismos fps, diferencia de duración menor de 0,05 s, y una pista de audio presente con el mismo códec. Imprimir `CHECK OK <tamaño>` o `CHECK FAIL <qué difiere>` y salir con código 1 si algo difiere.

- [ ] **Step 5: Ejecutar `run.ps1`**

Run: `pwsh spikes\ffpipe\run.ps1`
Expected: dos líneas `OK frames=300 ...` y dos líneas `CHECK OK`.

- [ ] **Step 6: Comprobar los fallos**

Run: `dotnet spikes\ffpipe\bin\Release\net10.0\ffpipe.dll no_existe.mp4 spikes\out\x.mp4`
Expected: `FAIL` con el mensaje de ffprobe o ffmpeg, código de salida 1, y `spikes\out\x.mp4` no existe.

- [ ] **Step 7: Informe**

Entregar al modelo principal: archivos creados, salida de los pasos 3, 5 y 6, y cualquier desviación. Sin commit.

---

### Task 4: Mediciones y conclusiones (modelo principal)

**Files:**
- Create: `docs/m0-conclusiones.md`

**Interfaces:**
- Consumes: los tres ejecutables y sus scripts.
- Produces: `docs/m0-conclusiones.md`, base del plan de M1.

- [ ] **Step 1: Revisar el código de las tareas 1, 2 y 3**

Comprobar cada una contra su tarea y contra los cinco puntos de Review Focus. Correcciones según las reglas de ejecución. Commit por tarea una vez aceptada:

```bash
git add spikes/vsr_png && git commit -m "spike: VSR on a single image"
git add spikes/fruc && git commit -m "spike: FRUC frame interpolation"
git add spikes/ffpipe && git commit -m "spike: ffmpeg raw frame pipe"
```

- [ ] **Step 2: Ejecutar las mediciones, en serie, sin nada más usando la GPU**

Run: `pwsh spikes\vsr_png\matrix.ps1`, luego `pwsh spikes\fruc\sizes.ps1`, luego `pwsh spikes\ffpipe\run.ps1` y de nuevo con `--hwdec`.
Expected: `spikes\out\vsr_matrix.csv` con 60 filas, `spikes\out\fruc_sizes.csv` con 5 filas, cuatro líneas `OK frames=300`.

- [ ] **Step 3: Leer en la guía de programación lo que las mediciones no responden**

En `third_party/rtx_video_sdk/doc/NVIDIA_RTX_Video_SDK_Programming_Guide.pdf` y `third_party/optical_flow_sdk/Doc/NVOFA_FRUC.pdf`: límites documentados de resolución y factor, formatos de píxel admitidos, GPU y drivers mínimos. Anotar dónde lo medido difiere de lo documentado.

- [ ] **Step 4: Escribir `docs/m0-conclusiones.md`**

Una sección por pregunta, cada una con la respuesta en la primera línea y debajo los datos que la sostienen:

1. ¿Funciona FRUC en la RTX 5070 Ti con el driver 621.14? Si no: estado exacto devuelto y alternativas.
2. Límites de VSR: resolución máxima de entrada y de salida, factores admitidos (¿solo enteros o también 1.5?), niveles de calidad, ms por fotograma en cada combinación.
3. Resolución máxima de FRUC y ms por fotograma. Consecuencia: orden VSR→FRUC o FRUC→VSR.
4. Rendimiento de la tubería ffmpeg a 1080p y 4K, con y sin `-hwaccel cuda`. Fotogramas por segundo que deja como techo para el enfoque A.
5. Formato de píxel y orden de canales que debe fijar `rtxenh.h`.
6. Requisitos mínimos de GPU y driver para el mensaje de error de arranque.
7. Cambios que estas conclusiones obligan a hacer en el documento de diseño, si los hay.

- [ ] **Step 5: Commit**

```bash
git add docs/m0-conclusiones.md
git commit -m "docs: M0 risk spike findings"
```

- [ ] **Step 6: Parada de hito**

Presentar las conclusiones al usuario, con `spikes\out\vsr_out.png` y `spikes\out\fruc_mid.png` para que juzgue la calidad visual. Esperar su aprobación antes de escribir el plan de M1.
