# Distribución portable — diseño

Fecha: 2026-11-20. Revisado: 2026-11-21, tras M11 (escalado generativo). Estado: pendiente de aprobación.

## Qué se quiere y por qué

Entregar RTX Enhancer como un archivo que se descomprime y se ejecuta, sin instalador y sin instalar nada antes. Un instalador no aporta nada que se necesite ahora (solo "Abrir con" y accesos directos).

## Decisiones del usuario

- Formato: ZIP con carpeta.
- .NET incluido dentro de la app.
- ffmpeg incluido dentro de la app.

## Alternativas consideradas

| Alternativa | Por qué no |
|---|---|
| Instalador | Sin ventaja necesaria; el usuario prefiere portable. |
| Un solo `.exe` autoextraíble | Descartado por el usuario. Tenía riesgo: NGX, FRUC y el auxiliar cargan bibliotecas desde disco. |
| ZIP con carpeta (elegida) | Es la carpeta que ya funciona, completada y comprimida. |

## Diseño

**Resultado:** `dist\RtxEnhancer-<versión>-win-x64.zip`. Dentro, una carpeta `RtxEnhancer\` con `RtxEnhancer.exe`.

**Cómo se genera:** un script `tools\publicar.ps1` que compila el núcleo nativo, publica la app con .NET incluido, copia ffmpeg y el modelo generativo, comprueba el resultado y comprime. Un solo comando. Publica en una carpeta de salida propia, nunca sobre las carpetas `bin` de los proyectos (una publicación anterior sobre ellas rompió el auxiliar de desarrollo).

**Contenido de la carpeta:**

| Parte | Origen |
|---|---|
| `RtxEnhancer.exe` y .NET | `dotnet publish` autocontenido, win-x64 |
| `rtxenh.dll`, `nvngx_vsr.dll`, `NvOFFRUC.dll`, `cudart64_110.dll` | Compilación nativa |
| `onnxruntime.dll`, `onnxruntime_providers_shared.dll`, `DirectML.dll`, `Microsoft.ML.OnnxRuntime.dll` | Paquete NuGet `Microsoft.ML.OnnxRuntime.DirectML` 1.24.4 |
| `models\real_esrgan_general_x4v3.onnx` y `.data` | `third_party\realesrgan_model\prepared\` (fuera de git) |
| `ffmpeg\ffmpeg.exe`, `ffmpeg\ffprobe.exe` y sus bibliotecas | `third_party\ffmpeg\` (lo aporta el usuario; fuera de git) |
| `LICENCIAS.txt` | Avisos de terceros: ffmpeg, NVIDIA, .NET, ONNX Runtime, DirectML, modelo Real-ESRGAN |

**Detección de componentes del método generativo** (pedido por el usuario el 2026-11-21). Hoy el motor solo comprueba los dos archivos del modelo. Pasa a comprobar todo lo que el método necesita, y si falta algo la opción "Generativo" aparece deshabilitada con el motivo; el resto de la app funciona igual.

- Al arrancar se comprueba que existen: `models\real_esrgan_general_x4v3.onnx`, `models\real_esrgan_general_x4v3.data`, `onnxruntime.dll`, `onnxruntime_providers_shared.dll`, `DirectML.dll` y `Microsoft.ML.OnnxRuntime.dll`. Solo existencia de archivos: no cuesta tiempo de arranque.
- El motivo nombra el archivo que falta (tooltip de la opción, y `rtxenh info`).
- La comprobación vive en código que no toca ningún tipo de ONNX Runtime. Si no, la falta de `Microsoft.ML.OnnxRuntime.dll` daría una excepción al comprobar en vez de un "no disponible".
- No se abre el modelo al arrancar (cuesta unos 0,4 s). Si los archivos están pero DirectML no puede abrirlo (archivo dañado, tarjeta o controlador sin soporte), el primer trabajo falla con su mensaje y la opción queda deshabilitada con ese motivo hasta cerrar la app. Las filas que la tenían elegida vuelven a VSR, como ya hace "Aplicar a todos" con un archivo que no puede usarla. Propuesta mía.
- El script de publicación no falla si falta el modelo: avisa y deja escrito en su resumen "Generativo: no incluido". Sustituye a mi propuesta anterior de tratarlo como error.

**El auxiliar de FRUC pasa a ser el propio `RtxEnhancer.exe`.** Hoy es `worker\rtxenh.exe`, otro programa .NET. Con .NET incluido habría que duplicar .NET para él (unos 70 MB más) o mezclar dos programas en una carpeta. En su lugar, `RtxEnhancer.exe fruc-worker` hace de auxiliar: se decide al principio del programa, antes de crear ninguna ventana. Desaparece la carpeta `worker\`, y con ella las reglas que hoy excluyen de esa carpeta el modelo y las bibliotecas de ONNX Runtime. El modo auxiliar no crea ningún escalador generativo, así que nunca carga esas bibliotecas. La consola `rtxenh.exe` sigue existiendo para desarrollo y pruebas, pero no va en el ZIP.

**Instancia única:** el modo auxiliar no participa (igual que `--selftest`).

**Ajustes:** siguen en `%APPDATA%\RtxEnhancer\settings.json`. No se guardan junto al ejecutable: la carpeta puede estar en un sitio sin permiso de escritura.

**Versión:** se añade un número de versión a la app, empezando en 1.0.0. Aparece en el nombre del ZIP.

## Medido

- App publicada con .NET incluido, sin ffmpeg: 160 MB, 412 archivos; comprimida, 77 MB. Medido el 2026-11-20, antes de M11.
- M11 añade 39 MB sin comprimir: `DirectML.dll` 17,7 MB, `onnxruntime.dll` 16,5 MB, modelo 4,7 MB, `Microsoft.ML.OnnxRuntime.dll` 0,2 MB. Medido en la carpeta de compilación el 2026-11-21.
- Estimación con M11, sin ffmpeg: unos 200 MB sin comprimir. El tamaño comprimido no se ha vuelto a medir.
- El `dotnet publish` de hoy no copia el auxiliar a la carpeta publicada: la app publicada no podría interpolar a 120 fps. El cambio del auxiliar lo resuelve.

## ffmpeg: qué compilación

El ffmpeg instalado en este equipo es la compilación completa de gyan.dev: estática, GPL versión 3, 217 MB cada ejecutable (434 MB los dos). Es demasiado grande para incluirla.

Propuesta: una compilación LGPL compartida (`ffmpeg.exe` y `ffprobe.exe` pequeños más bibliotecas comunes). La app solo usa decodificadores, `h264_nvenc`, `hevc_nvenc`, AAC, PNG, JPG, WebP y el filtro de escala; no necesita las partes GPL (x264, x265). Tamaño estimado, sin medir: 100 a 150 MB sin comprimir.

El script comprobará que la compilación aportada tiene lo que la app usa y fallará con un mensaje claro si falta algo.

Tamaño total estimado del paquete: 300 a 350 MB sin comprimir (200 de la app más ffmpeg).

## Licencias de lo añadido en M11

Ninguna se ha leído; `LICENCIAS.txt` las lista y enlaza, igual que el resto.

| Componente | Licencia según las fuentes consultadas |
|---|---|
| ONNX Runtime | MIT |
| DirectML (biblioteca redistribuible del paquete NuGet) | Términos propios de Microsoft; sin revisar |
| Modelo `realesr-general-x4v3` (Real-ESRGAN) | BSD de 3 cláusulas |
| Conversión a ONNX de Qualcomm AI Hub | Remite a la licencia del modelo original |

El script copia al paquete los archivos de licencia que traen los paquetes NuGet de ONNX Runtime y DirectML.

## Fuera de alcance

- Firma de binarios.
- "Abrir con" y accesos directos.
- Actualizaciones automáticas.
- Revisión legal de las licencias: `LICENCIAS.txt` lista los componentes y enlaza sus licencias, pero cumplirlas al publicar la app es responsabilidad del autor.

## Comprobación

- Pruebas existentes en verde, con el auxiliar nuevo.
- La carpeta del ZIP, copiada a otra ruta, arranca, escala una imagen, procesa un video a 2x y otro a 120 fps (usa el auxiliar), con el `PATH` sin ffmpeg.
- En esa misma carpeta: una imagen y un video corto con el método generativo, y un video generativo a 60 fps (generativo y auxiliar a la vez).
- Detección: pruebas del motor con una carpeta a la que falta cada uno de los seis archivos, una por archivo; el motivo nombra el que falta. En la carpeta del ZIP, quitando `DirectML.dll`: la app arranca, "Generativo" sale deshabilitado con su motivo y VSR funciona.
- Fallo al abrir el modelo: prueba con un `.onnx` dañado; el trabajo da error claro y la opción queda deshabilitada.
- La carpeta de compilación de desarrollo sigue funcionando después de publicar (auxiliar incluido).
- No comprobable aquí: un Windows sin .NET instalado. Este equipo lo tiene.
