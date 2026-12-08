# GPUEnhancer

[![CI](https://github.com/PunkCG2/GPUEnhancer/actions/workflows/dotnet-desktop.yml/badge.svg?branch=main)](https://github.com/PunkCG2/GPUEnhancer/actions/workflows/dotnet-desktop.yml)
[![Latest release](https://img.shields.io/github/v/release/PunkCG2/GPUEnhancer)](https://github.com/PunkCG2/GPUEnhancer/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

[English](README.md) · [Documento completo del proyecto (inglés)](docs/PROJECT.md) · [Cambios (inglés)](CHANGELOG.md) · [Cómo contribuir (inglés)](CONTRIBUTING.md)

GPU Enhancer es una aplicación de escritorio para Windows que usa una tarjeta gráfica NVIDIA RTX para agrandar y mejorar imágenes y videos, añadir fotogramas a los videos (60 y 120 fps) y convertir video SDR a HDR10. Incluye también una herramienta de consola, `gpuenh.exe`, con las mismas funciones.

Hasta la versión 1.0.1 el proyecto se llamaba RTX Enhancer. Se renombró para que su nombre no use la marca RTX de NVIDIA. Los ajustes, FFmpeg y .NET descargados por la 1.0.x se reutilizan al actualizar.

![icono](assets/GpuEnhancer.png)

## Funciones

- **Agrandar imágenes**: PNG, JPG y WebP, a 1x, 1,5x, 2x, 3x o 4x, o a un tamaño exacto. Se conserva la transparencia.
- **Agrandar videos**: entrada MP4, MKV, MOV, AVI, WebM, M4V, WMV y FLV; salida MP4 con HEVC, H.264 o AV1 (NVENC). Se conserva el audio.
- **Tres métodos de escalado**:
  - *RTX VSR*: RTX Video Super Resolution de NVIDIA. Rápido, niveles de calidad 1 a 4.
  - *Generativo*: Real-ESRGAN general x4v3 (FP16) sobre ONNX Runtime con DirectML. Más detalle en texto y gráficos, más lento.
  - *Mixto*: los dos anteriores, mezclados según una intensidad de 10 a 90.
- **Preajustes de calidad**: Rápido (VSR), Equilibrado (Mixto) y Calidad (Generativo).
- **Más fotogramas**: FRUC de NVIDIA Optical Flow sube un video a 60 o 120 fps. Detecta y salta los fotogramas repetidos del original. Necesita dos archivos de NVIDIA que añades tú; ver [Activar 60 y 120 fps](#activar-60-y-120-fps).
- **SDR a HDR10**: RTX Video TrueHDR, con ajustes de contraste, saturación, gris medio y brillo máximo.
- **Limpieza automática**: desentrelaza el video entrelazado y corrige los píxeles no cuadrados.
- **Pestaña Editar**: recorte de tramo, hasta tres secciones en cámara lenta (2x o 4x), recorte de imagen con proporciones predefinidas y volumen.
- **Cola**: cola mixta de imágenes y videos con ajustes por fila, hasta 8 imágenes a la vez y vista previa antes/después.
- **Idiomas**: español, inglés y portugués de Brasil.
- **Primer arranque**: el lanzador descarga .NET 10 si falta y la app descarga FFmpeg si falta. Cada descarga tiene tamaño y hash fijados.

## Requisitos

- Windows 10 versión 1703 o posterior, x64.
- Tarjeta NVIDIA RTX serie 20 (Turing) o posterior.
- Driver NVIDIA 550.58 o posterior.
- La salida AV1 requiere una tarjeta RTX serie 40 o posterior. La interpolación de fotogramas no está disponible en GPU posteriores a la serie RTX 50, porque NVIDIA retira el hardware de Optical Flow.
- La app solo se ha desarrollado y probado en una RTX 5070 Ti de 16 GB.

## Activar 60 y 120 fps

Añadir fotogramas usa la biblioteca FRUC de NVIDIA Optical Flow. Su licencia no permite que GPU Enhancer la incluya, así que el paquete no trae `NvOFFRUC.dll` ni `cudart64_110.dll`. Sin ellos funciona todo lo demás (escalado, HDR, edición, cámara lenta con fotogramas por CPU), y las opciones de 60/120 fps aparecen desactivadas con un mensaje que dice qué falta.

Para añadirlos:

1. Únete al [NVIDIA Developer Program](https://developer.nvidia.com/developer-program) (gratuito).
2. Descarga **Optical Flow 5.0** (`optical_flow_sdk_5.0.7.zip`) desde la [página de descarga del Optical Flow SDK](https://developer.nvidia.com/opticalflow/download) con *Accept & Download*. Al hacerlo aceptas la licencia del SDK de NVIDIA.
3. Dentro del zip, en `Optical_Flow_SDK_5.0.7\NvOFFRUC\NvOFFRUCSample\bin\win64\`, copia `NvOFFRUC.dll` y `cudart64_110.dll`.
4. Pega los dos en la carpeta `app` de GPU Enhancer, junto a `app\GpuEnhancer.exe`.
5. Reinicia GPU Enhancer. La cabecera muestra *FRUC* y las opciones de 60/120 fps se activan.

Requiere una tarjeta RTX serie 20 o posterior, hasta la serie RTX 50, y driver 522.25 o posterior. Copia los archivos solo de la descarga oficial de NVIDIA. Al actualizar GPU Enhancer, vuelve a copiarlos en la nueva carpeta `app`. Los mismos pasos van en el paquete como `FRUC-SETUP.txt` (inglés, español y portugués).

## Uso de la consola

```powershell
gpuenh info
gpuenh image foto.jpg --scale 4 --format png --preset quality
gpuenh video clip.mp4 --scale 2 --fps 60 --codec av1 --encode-quality 90
gpuenh video clip.mp4 --no-upscale --hdr --start 10 --duration 20 -o clip_hdr.mp4
```

`gpuenh --help` muestra todas las opciones. La lista completa está en [docs/PROJECT.md](docs/PROJECT.md#7-command-line-tool).

## Compilar desde el código

Los SDK de NVIDIA no están en este repositorio y nunca deben subirse. Descárgalos de NVIDIA y extráelos en `third_party/`:

- RTX Video SDK 1.1.0 → `third_party/rtx_video_sdk/`
- Optical Flow SDK 5.0.7 → `third_party/optical_flow_sdk/`
- Modelos ONNX de Real-ESRGAN (opcional) → `third_party/realesrgan_model/prepared/`

Herramientas: Visual Studio 2026 con la carga de trabajo de C++ (conjunto de herramientas v145), Windows SDK 10.0.26100, .NET SDK 10 y FFmpeg con NVENC en `PATH` para las pruebas.

```powershell
msbuild src\core\gpuenh.vcxproj -p:Configuration=Release -p:Platform=x64
dotnet build GpuEnhancer.sln -c Release
pwsh -File tools\publicar.ps1
```

El último comando compila todo y genera un paquete portable en `dist\GpuEnhancer-<versión>-win-x64.zip`. La estructura de carpetas, las pruebas y el empaquetado se detallan en [docs/PROJECT.md](docs/PROJECT.md).

## Estructura del repositorio

| Carpeta | Contenido |
|---|---|
| `include/` | `gpuenh.h`, la API en C del núcleo nativo |
| `src/core/` | `gpuenh.dll`, el núcleo C++ (D3D11, NGX VSR/TrueHDR, FRUC) |
| `src/GpuEnhancer.Engine/` | Motor C#: tuberías, FFmpeg, escaladores, interpolación |
| `src/GpuEnhancer.App/` | Aplicación WPF |
| `src/GpuEnhancer.App.Logic/` | Lógica de la app sin WPF |
| `src/GpuEnhancer.Cli/` | Consola `gpuenh.exe` |
| `src/launcher/` | Lanzador nativo que instala .NET en el primer arranque |
| `tests/` | Pruebas nativas y xUnit |
| `tools/` | Script de empaquetado, herramientas de modelos, generador del icono |
| `spikes/` | Prototipos desechables de medición |
| [`docs/`](docs/README.md) | Diseño, planes e informes de cada hito (en español), y el documento del proyecto en inglés |

## Licencia

El código propio de GPU Enhancer se publica bajo la [licencia MIT](LICENSE). Los componentes de terceros conservan sus propios términos (ver abajo).

## Software de terceros

Esta aplicación usa el NVIDIA RTX Video SDK (RTX Video Super Resolution y RTX Video TrueHDR) y el NVIDIA Optical Flow SDK (aumento de fotogramas). El paquete incluye las bibliotecas de ejecución de RTX Video, que son propiedad de NVIDIA y se usan bajo los términos para el usuario final de [tools/NVIDIA-EULA.txt](tools/NVIDIA-EULA.txt) (en el paquete, `NVIDIA-EULA.txt`). La licencia MIT no las cubre. Las bibliotecas FRUC de Optical Flow no van incluidas: las consigues tú de NVIDIA (ver [Activar 60 y 120 fps](#activar-60-y-120-fps)).

También incluye ONNX Runtime (MIT), DirectML (términos de Microsoft) y el modelo Real-ESRGAN (BSD-3). FFmpeg (compilación GPL v3 de gyan.dev) y .NET (MIT) se descargan en el primer arranque y no van incluidos.

NVIDIA y NVIDIA RTX son marcas comerciales o marcas registradas de NVIDIA Corporation en EE. UU. y otros países. GPU Enhancer no está patrocinado ni respaldado por NVIDIA.
