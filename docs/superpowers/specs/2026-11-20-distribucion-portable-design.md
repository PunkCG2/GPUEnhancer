# Distribución portable — diseño

Fecha: 2026-11-20. Estado: pendiente de aprobación.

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

**Cómo se genera:** un script `tools\publicar.ps1` que compila el núcleo nativo, publica la app con .NET incluido, copia ffmpeg, comprueba el resultado y comprime. Un solo comando.

**Contenido de la carpeta:**

| Parte | Origen |
|---|---|
| `RtxEnhancer.exe` y .NET | `dotnet publish` autocontenido, win-x64 |
| `rtxenh.dll`, `nvngx_vsr.dll`, `NvOFFRUC.dll`, `cudart64_110.dll` | Compilación nativa |
| `ffmpeg\ffmpeg.exe`, `ffmpeg\ffprobe.exe` y sus bibliotecas | `third_party\ffmpeg\` (lo aporta el usuario; fuera de git) |
| `LICENCIAS.txt` | Avisos de terceros: ffmpeg, NVIDIA, .NET |

**El auxiliar de FRUC pasa a ser el propio `RtxEnhancer.exe`.** Hoy es `worker\rtxenh.exe`, otro programa .NET. Con .NET incluido habría que duplicar .NET para él (unos 70 MB más) o mezclar dos programas en una carpeta. En su lugar, `RtxEnhancer.exe fruc-worker` hace de auxiliar: se decide al principio del programa, antes de crear ninguna ventana. Desaparece la carpeta `worker\`. La consola `rtxenh.exe` sigue existiendo para desarrollo y pruebas, pero no va en el ZIP.

**Instancia única:** el modo auxiliar no participa (igual que `--selftest`).

**Ajustes:** siguen en `%APPDATA%\RtxEnhancer\settings.json`. No se guardan junto al ejecutable: la carpeta puede estar en un sitio sin permiso de escritura.

**Versión:** se añade un número de versión a la app, empezando en 1.0.0. Aparece en el nombre del ZIP.

## Medido

- App publicada con .NET incluido, sin ffmpeg: 160 MB, 412 archivos; comprimida, 77 MB.
- El `dotnet publish` de hoy no copia el auxiliar a la carpeta publicada: la app publicada no podría interpolar a 120 fps. El cambio del auxiliar lo resuelve.

## ffmpeg: qué compilación

El ffmpeg instalado en este equipo es la compilación completa de gyan.dev: estática, GPL versión 3, 217 MB cada ejecutable (434 MB los dos). Es demasiado grande para incluirla.

Propuesta: una compilación LGPL compartida (`ffmpeg.exe` y `ffprobe.exe` pequeños más bibliotecas comunes). La app solo usa decodificadores, `h264_nvenc`, `hevc_nvenc`, AAC, PNG, JPG, WebP y el filtro de escala; no necesita las partes GPL (x264, x265). Tamaño estimado, sin medir: 100 a 150 MB sin comprimir.

El script comprobará que la compilación aportada tiene lo que la app usa y fallará con un mensaje claro si falta algo.

## Fuera de alcance

- Firma de binarios.
- "Abrir con" y accesos directos.
- Actualizaciones automáticas.
- Revisión legal de las licencias: `LICENCIAS.txt` lista los componentes y enlaza sus licencias, pero cumplirlas al publicar la app es responsabilidad del autor.

## Comprobación

- Pruebas existentes en verde, con el auxiliar nuevo.
- La carpeta del ZIP, copiada a otra ruta, arranca, escala una imagen, procesa un video a 2x y otro a 120 fps (usa el auxiliar), con el `PATH` sin ffmpeg.
- No comprobable aquí: un Windows sin .NET instalado. Este equipo lo tiene.
