# RTX Enhancer — Diseño

Fecha: 2026-11-20. Estado: pendiente de aprobación.

Las decisiones marcadas **[usuario]** las tomó el usuario. Las marcadas **[propuesta]** son decisiones de Claude y se pueden corregir.

## 1. Intención

App de escritorio para Windows que aprovecha una GPU NVIDIA RTX para:

1. Agrandar y/o mejorar la nitidez de imágenes PNG, JPG y WebP sin perder detalle. **[usuario]**
2. Agrandar y/o mejorar video. Principal: MP4. También AVI, MKV y FLV. **[usuario]**
3. Crear versiones de un video a 60 y 120 fps añadiendo fotogramas. **[usuario]**

Destinatario: cualquier persona con una tarjeta RTX compatible, no solo el autor. **[usuario]**

Primero un MVP funcional; los detalles de interfaz se afinan después. **[usuario]**

## 2. Objetivos, no-objetivos, anti-objetivos

**Objetivos del MVP**
- Las tres funciones anteriores, de principio a fin, desde una interfaz gráfica mínima.
- El video de salida conserva el audio y la duración del original.
- Una herramienta de línea de comandos con las mismas funciones, para pruebas automáticas.
- Estructura que permita pasar al camino "todo en GPU" (sección 4, opción C) sin tocar la interfaz. El usuario declaró este paso **crucial**. **[usuario]**

**No-objetivos del MVP** **[propuesta]**
- Camino todo-en-GPU (va inmediatamente después del MVP).
- HDR, 10 bits, TrueHDR. El MVP trabaja en SDR de 8 bits.
- Procesamiento por lotes y colas: se trabaja un archivo a la vez.
- Reproducción mejorada en tiempo real.
- Recorte de tramo del video, perfiles guardados, ajustes avanzados de codificación (bitrate, preajuste NVENC).
- Instalador y distribución pública.
- Imágenes mayores que el límite de entrada de VSR (requeriría procesar por mosaicos).
- Modelos de escalado distintos de RTX VSR.

**Anti-objetivos**
- Subir binarios de los SDK de NVIDIA a un repositorio. Los zip y su contenido extraído quedan fuera de git.
- Perder o desincronizar el audio.
- Que la interfaz dependa de cómo el motor mueve los fotogramas por dentro.

## 3. Restricciones y hechos comprobados

- Equipo de desarrollo: RTX 5070 Ti 16 GB, driver 621.14, Windows 11.
- SDK disponibles en la raíz del proyecto (zip):
  - `RTX_Video_SDK_v1.1.0.zip`: VSR y TrueHDR sobre NGX. Cabeceras, `.lib`, `nvngx_vsr.dll`, ejemplos D3D11/D3D12/Vulkan/CUDA, incluido `RGBImageViewer` para imagen fija.
  - `Optical_Flow_SDK_5.0.7.zip`: incluye `NvOFFRUC/Interface/NvOFFRUC.h` y `NvOFFRUC.dll` win64 con `cudart64_110.dll`. Trae `Deprecation_Notices.pdf`.
  - `Video_Codec_SDK_13.1.24.zip`: NVDEC/NVENC. No se usa en el MVP; es la base del camino C.
- Todos los SDK son C/C++. Hace falta un núcleo nativo.
- FFmpeg 9.0.2 (build gyan.dev "full", GPL) instalado en PATH, con `h264_nvenc`, `hevc_nvenc`, `av1_nvenc`, decodificadores `cuvid` y `libwebp`.
- Herramientas: Visual Studio Community 2026 (18.11) con herramientas C++, Windows SDK 10.0.26100, .NET SDK 10.0.404, git 2.55. CMake no está instalado.
- La carpeta todavía no es un repositorio git.

**Riesgos a despejar en el hito M0**
- Que `NvOFFRUC` funcione en la serie RTX 50 con el driver actual.
- Límites reales de VSR: resolución máxima de entrada/salida, factores de escala y niveles de calidad admitidos (según `doc/NVIDIA_RTX_Video_SDK_Programming_Guide.pdf`).
- Resolución máxima que acepta FRUC, que condiciona el orden VSR/FRUC.

**Pendiente antes de distribuir (fuera del MVP)**
- Revisar los términos de redistribución en los PDF de licencia de cada SDK.
- El FFmpeg instalado es GPL. Para distribuir hará falta un build LGPL o aceptar las condiciones GPL.

## 4. Enfoques considerados

**A. Núcleo C++ + WPF + `ffmpeg.exe` como proceso externo — elegido [usuario]**
Una DLL C++ expone VSR y FRUC con una API C. `ffmpeg.exe` decodifica a fotogramas crudos por tubería y otro proceso `ffmpeg.exe` codifica con NVENC y copia el audio. WPF llama al núcleo por P/Invoke. Los fotogramas viajan GPU→CPU→GPU: más lento que lo óptimo, pero simple, depurable y cubre todos los contenedores sin trabajo extra.

**B. Mismo núcleo, interfaz en Rust (Slint/egui) — descartado**
Evita el runtime .NET, pero los toolkits están menos maduros en Windows y añade un tercer lenguaje sin ganancia, porque la app es solo Windows (NGX VSR usa Direct3D).

**C. Todo en GPU sin copias (libav enlazado, NVDEC→VSR→FRUC→NVENC) — siguiente etapa tras el MVP [usuario]**
Máxima velocidad, bastante más trabajo y riesgo. Se construye sobre A manteniendo la misma API del núcleo y la misma interfaz.

## 5. Arquitectura

```
RtxEnhancer.App (WPF)        RtxEnhancer.Cli (consola)
            \                    /
          RtxEnhancer.Engine (C#)
          - trabajos, progreso, cancelación
          - IVideoPipeline
              - FfmpegPipePipeline   (MVP, enfoque A)
              - NativeGpuPipeline    (después, enfoque C)
          - E/S de imagen vía ffmpeg.exe
          - P/Invoke
                    |
              rtxenh.dll (C++)
              - sesión D3D11 + NGX
              - VSR
              - FRUC
              - (después) NVDEC / NVENC / demux
```

### 5.1 Estructura de carpetas **[propuesta]**

```
include/rtxenh.h                 contrato público del núcleo
src/core/                        rtxenh.dll (C++, .vcxproj)
src/RtxEnhancer.Engine/          biblioteca C#
src/RtxEnhancer.Cli/             consola
src/RtxEnhancer.App/             WPF
tests/core/                      pruebas nativas
tests/RtxEnhancer.Engine.Tests/  xUnit
tests/media/                     medios de prueba generados
spikes/                          pruebas desechables de M0
third_party/                     SDK extraídos (fuera de git)
docs/
RtxEnhancer.sln
```

Compilación con MSBuild (`.vcxproj` para C++, `dotnet` para C#). Sin CMake. **[propuesta]**

### 5.2 Contrato del núcleo: `rtxenh.h`

Es la pieza que se congela antes de repartir trabajo en paralelo, y la que hace posible el paso A→C. Requisitos:

- API C pura (`extern "C"`), sin tipos C++ ni COM en la firma, salvo punteros opacos.
- Todas las funciones devuelven un código de error; `rtxenh_last_error_message()` da texto legible.
- `rtxenh_query_capabilities()`: informa si hay GPU compatible, si VSR y FRUC están disponibles, y los límites (resolución máxima, factores, niveles de calidad).
- Sesión: `rtxenh_session_create/destroy`. La sesión posee el dispositivo D3D11 y el estado NGX.
- Descriptor de fotograma con un campo **tipo de memoria**: `RTXENH_MEM_CPU` (puntero + stride) y `RTXENH_MEM_D3D11` (textura). El MVP solo implementa `CPU`; `D3D11` queda declarado y devuelve "no implementado". Esto reserva el camino C desde el primer día.
- VSR: crear con (ancho/alto de entrada, ancho/alto de salida, calidad); procesar un fotograma de entrada en uno de salida.
- FRUC: crear con (ancho, alto); recibir fotogramas con marca de tiempo; pedir un fotograma interpolado en una marca de tiempo arbitraria entre dos reales. La interpolación por marca de tiempo permite razones no enteras (24→60, 30→120).
- Formato de píxel del MVP: BGRA de 8 bits. **[propuesta]**
- Un hilo por sesión; no se exige seguridad entre hilos dentro de una sesión.

El diseño detallado de firmas queda al constructor, respetando estos requisitos.

### 5.3 Flujo de imagen

1. `ffmpeg.exe` decodifica el archivo a un fotograma BGRA crudo (una sola vía para PNG, JPG y WebP).
2. Núcleo: VSR al tamaño pedido.
3. `ffmpeg.exe` codifica al formato de salida (por defecto, el mismo del original).

Canal alfa: VSR no lo trata. Se separa, se escala con bicúbico y se vuelve a unir. **[propuesta]**
Imagen mayor que el límite de VSR: error claro en el MVP.

### 5.4 Flujo de video (enfoque A)

1. `ffprobe` lee resolución, fps, duración, pistas.
2. Proceso decodificador: `ffmpeg` → `-f rawvideo -pix_fmt bgra` por stdout. Fuentes de fps variable se normalizan a fps constante. **[propuesta]**
3. Motor: por cada fotograma, VSR (si se pidió escalado) y luego FRUC (si se pidió 60/120 fps). Orden por defecto VSR→FRUC **[propuesta]**; se confirma o invierte con las mediciones de M0.
4. Proceso codificador: `ffmpeg` lee rawvideo por stdin y toma del archivo original el audio y los subtítulos (`-map 1:a? -c:a copy`). Si la copia de audio no es compatible con el contenedor, se recodifica a AAC.
5. Salida: MP4 con HEVC NVENC por defecto; H.264 NVENC como opción. **[propuesta]**

Reglas:
- Objetivo de fps: 60 o 120. Si el original ya tiene ese valor o más, la opción se desactiva.
- Cancelación: cierra ambos procesos y borra el archivo parcial.
- Progreso: fotogramas procesados / fotogramas totales estimados.
- El motor busca `ffmpeg.exe` primero en `<carpeta de la app>/ffmpeg/` y luego en PATH. Así empaquetarlo más adelante no requiere cambios de código. **[propuesta]**

### 5.5 Interfaz del MVP

Disposición aprobada por el usuario sobre bocetos el 2026-11-20. **[usuario]**

Una sola ventana, tres zonas. Sin pestañas "imagen / video": la app detecta el tipo de archivo y oculta lo que no aplica.

```
+--------------------------------------------------------------+
| RTX Enhancer                        RTX 5070 Ti · VSR · FRUC |
+------------------------------------+-------------------------+
|                                    | Escala                  |
|   Original   |   Mejorado          | [1x][2x][3x][4x][Exacto]|
|      (divisor arrastrable)         | Salida: 2560x1440       |
|                                    | Calidad      [Alta v]   |
|  > ----o-----------  00:40 / 02:14 | FPS  [Original][60][120]|
|  entrada.mp4 · 1280x720 · 30 fps   | Códec        [HEVC v]   |
|                                    | Guardar en   [...]  [#] |
+------------------------------------+-------------------------+
| [Procesar] [Cancelar] [=====>     ] 43 % · quedan 01:52      |
+--------------------------------------------------------------+
```

**Común a imagen y video**
- Entrada por arrastrar y soltar o botón Abrir. Un archivo a la vez.
- Vista previa con divisor antes/después. El original se muestra estirado al tamaño final para comparar igual con igual.
- Escala: factores fijos (los que informe `rtxenh_query_capabilities()`; 1x–4x en el boceto es provisional) y **tamaño exacto**. **[usuario]**
- Debajo de Escala se muestra siempre la resolución final calculada.
- Nombre de salida sugerido (`entrada_2x_60fps.mp4`, `foto_2x.jpg`), editable. Nunca se sobrescribe el original.
- Opciones no disponibles aparecen desactivadas con su motivo.
- Barra superior con la GPU detectada y las funciones disponibles.
- Tema Fluent de Windows, integrado con el tema de color nativo del sistema: sigue el modo claro/oscuro y el color de énfasis de Windows. **[usuario]**
  - Se usa el tema Fluent incluido en WPF (.NET 9 o posterior; el proyecto usa .NET 10): `ThemeMode="System"` en `App.xaml`. Sin bibliotecas de terceros. **[propuesta]**
  - Si `ThemeMode` sigue marcado como API experimental en .NET 10, se suprime el aviso `WPF0001` en el `.csproj`. A comprobar al crear el proyecto.
  - Los controles usan los estilos y pinceles del tema; no se fijan colores a mano, salvo en la zona de vista previa.

**Tamaño exacto** **[detalles: propuesta]**
- Campos ancho × alto con la proporción bloqueada, más atajos 1080p, 1440p y 4K.
- La proporción del original se conserva siempre; la imagen nunca se deforma. Si ancho y alto pedidos no coinciden con la proporción, el resultado cabe dentro del recuadro pedido.
- Cálculo: VSR escala al menor factor admitido que iguale o supere el tamaño pedido; después se reduce al tamaño exacto con Lanczos (filtro `scale` de ffmpeg).
- Si el tamaño pedido supera el factor máximo de VSR, la opción se rechaza con mensaje.
- En video, ancho y alto se redondean a números pares.

**Solo video**
- Línea de tiempo para elegir el punto de la vista previa.
- La vista previa procesa un tramo corto a partir del cursor, **nunca más del 15 % de la duración total del video**, para ahorrar recursos. **[usuario]** El tramo por defecto es de pocos segundos; el 15 % es el tope. **[propuesta]**
- FPS: Original, 60, 120.
- Códec: HEVC, H.264.
- Progreso con porcentaje, fotogramas y tiempo restante estimado; botón Cancelar.

**Solo imagen**
- Sin línea de tiempo, FPS ni códec. Sin barra de progreso: una línea de estado.
- Zoom: Ajustar, 100 %, 200 %; arrastrar para mover.
- La vista previa se regenera sola al cambiar escala o calidad.
- Formato de salida: Igual que el original, PNG, JPG, WebP.
- Control de compresión visible solo con JPG o WebP.
- La transparencia se conserva en PNG y WebP. Al elegir JPG con una imagen transparente, aviso de que el fondo pasa a blanco.

### 5.6 Errores

- Sin GPU RTX compatible, o driver antiguo: mensaje claro al arrancar; las funciones no disponibles se desactivan.
- `ffmpeg.exe` no encontrado: mensaje con indicación de dónde colocarlo.
- Fallo a mitad de proceso: se muestra el texto de `rtxenh_last_error_message()` o el final de stderr de ffmpeg, y se borra la salida parcial.

### 5.7 Camino hacia C

- La interfaz y la consola solo conocen `IVideoPipeline`. `NativeGpuPipeline` sustituye a `FfmpegPipePipeline` sin cambios arriba.
- En el núcleo: se implementa `RTXENH_MEM_D3D11` y se añaden módulos de decodificación (NVDEC), codificación (NVENC) y demultiplexado/multiplexado (libav), usando `Video_Codec_SDK_13.1.24`.
- Las pruebas de extremo a extremo del MVP sirven de red de seguridad: mismo archivo de entrada, misma resolución, fps, número de fotogramas y audio de salida en ambos caminos.

## 6. Hitos

Al cierre de cada hito el usuario revisa y aprueba antes de seguir. **[propuesta, sin objeción del usuario]**

| Hito | Contenido | Hecho cuando |
|------|-----------|--------------|
| M0 | Repositorio, SDK extraídos en `third_party/`, tres pruebas desechables: VSR sobre un PNG, FRUC en la 5070 Ti, ida y vuelta de fotogramas por tubería con ffmpeg. Mediciones de límites. | Los tres riesgos de la sección 3 tienen respuesta escrita. |
| M1 | `rtxenh.h` congelado, núcleo con VSR, motor y consola para imágenes. | La consola escala PNG, JPG y WebP; resolución de salida correcta. |
| M2 | Flujo de video con escalado. | La consola escala MP4/AVI/MKV/FLV; audio y duración conservados. |
| M3 | FRUC en el núcleo y en el flujo de video. | Salidas a 60 y 120 fps con número de fotogramas y duración correctos. |
| M4 | Interfaz WPF según 5.5, incluida vista previa antes/después. | Las tres funciones se usan desde la ventana, con vista previa, progreso y cancelación. |
| Después | Camino C. | — |

Lo que sale de M0 es desechable: no se reutiliza su código sin pasar por el ciclo normal.

## 7. Trabajo con subagentes y correcciones

**Reglas fijadas por el usuario**
1. Los subagentes implementadores usan el modelo Haiku, nunca el modelo principal.
2. Las revisiones las hace el modelo principal.
3. Las correcciones las hace el modelo principal o un subagente Haiku, lo que consuma menos.
4. El modelo principal ejecuta compilaciones y pruebas en la GPU local sin pedir permiso.
5. Los subagentes trabajan en paralelo siempre que sea posible.

**Cómo se aplica [propuesta]**
- Contrato primero: `rtxenh.h` y `IVideoPipeline` se congelan antes de paralelizar. A partir de ahí, núcleo C++, motor C# e interfaz WPF avanzan a la vez; el motor y la interfaz se prueban contra un núcleo falso hasta que el real esté listo.
- Un solo escritor por conjunto de archivos. Cada tarea declara qué archivos toca; dos tareas en paralelo nunca comparten archivo.
- Cada tarea para Haiku es pequeña y cerrada: archivos exactos, firmas ya decididas, prueba que debe pasar, comando para comprobarla. Las decisiones de diseño las toma el modelo principal en el plan, no el implementador.
- Prueba antes que código en cada tarea.
- Las pruebas que usan GPU se ejecutan en serie, por el modelo principal. Dos agentes nunca usan la GPU a la vez.

**Ciclo por tarea**
1. Subagente Haiku implementa en su rama.
2. El modelo principal revisa: primero si cumple el diseño, después calidad de código.
3. El modelo principal compila y ejecuta en GPU real; comprueba resolución, número de fotogramas, fps, duración y presencia de audio.
4. Se integra a `main`.

**Correcciones**
- Hallazgos en tres niveles: bloqueante, importante, menor.
- Corrección de pocas líneas y ya entendida: la aplica el modelo principal directamente. Corrección mecánica o amplia: vuelve a un subagente Haiku con instrucciones exactas.
- Máximo dos rondas de corrección por tarea; a la tercera se consulta al usuario.
- Todo fallo se reproduce primero con un archivo de prueba y una prueba que falle; después se arregla.
- La calidad visual la juzga el usuario. Las métricas automáticas comprueban estructura, no si "se ve mejor".

## 8. Pruebas

- Medios de prueba generados con `ffmpeg` (`testsrc2`, pocos segundos, baja resolución, con pista de audio), más algunos archivos reales cortos que aporte el usuario para juzgar calidad.
- Motor: xUnit con núcleo falso (sin GPU) para la lógica de tuberías, progreso y cancelación.
- Extremo a extremo: la consola procesa los medios de prueba y `ffprobe` verifica la salida.
- Núcleo: pruebas nativas de crear/destruir sesión, VSR y FRUC sobre fotogramas sintéticos.

## 9. Queda al constructor

- Firmas exactas de `rtxenh.h` dentro de los requisitos de 5.2.
- Cómo se envuelve NGX (los ejemplos `samples/common/ngx_wrapper/CDx11NGXVSR.h` sirven de referencia).
- Parámetros concretos de NVENC (preajuste, control de tasa).
- Biblioteca de pruebas nativas.
- Estructura interna de la app WPF (MVVM recomendado).

## 10. Enmiendas tras M0 (2026-11-20)

Aprobadas por el usuario al cerrar M0. Donde contradigan el texto anterior, **manda esta sección**. Datos de respaldo en `docs/m0-conclusiones.md`.

1. **Formato de píxel:** RGBA de 8 bits (`DXGI_FORMAT_R8G8B8A8_UNORM`, `-pix_fmt rgba`), no BGRA. Afecta a 5.2, 5.3 y 5.4.
2. **Tamaño exacto (5.5):** VSR acepta cualquier tamaño de salida, así que escala directamente al tamaño pedido. No hay paso de reducción con Lanczos. Se rechaza lo que supere 4x en cualquiera de los dos ejes, y lo que sea menor que el original.
3. **Factores de escala (5.5):** 1x, 1.5x, 2x, 3x, 4x.
4. **Calidad:** niveles 1 a 4 de VSR, mostrados como Baja, Media, Alta, Máxima.
5. **Orden VSR / FRUC (5.4):** el motor admite ambos. Por defecto FRUC → VSR, por velocidad. La decisión final es del usuario, por calidad, en la revisión de M3.
6. **Repetición de fotogramas:** FRUC devuelve el fotograma anterior cuando no alcanza su umbral de calidad. El motor cuenta esas repeticiones y la interfaz avisa cuando superan una proporción apreciable del total.
7. **Interpolación sustituible:** FRUC queda detrás de una interfaz propia del motor. NVIDIA retira el hardware de Optical Flow en las GPU posteriores a la serie 50; ahí la opción de 60/120 fps se desactiva con su motivo.
8. **Núcleo C++:** compilado con `/MT`; integra NGX directamente (no la envoltura `rtx_video_api_*`) para poder informar códigos de error y driver mínimo; recibe la carpeta de las DLL de NVIDIA como parámetro en lugar de depender del directorio de trabajo.
9. **Transporte en la tubería (5.4):** en M2 se evalúa NV12 en lugar de RGBA entre ffmpeg y el motor. En 4K la tubería RGBA se queda en ≈ 13 fps.
10. **Requisitos mínimos:** GPU RTX serie 20 o posterior, driver 550.58 o posterior, Windows 10 1703 o posterior.
11. **`rtxenh.h` congelado** significa: desde M1 solo se añade (funciones y campos al final de estructuras con `struct_size`); no se cambia ni se quita lo existente. La parte de FRUC se añade en M3.

## 11. Enmiendas tras M3 (2026-11-20)

Datos de respaldo en `docs/m3-cierre.md`. Donde contradigan el texto anterior, manda esta sección.

1. **Una instancia de FRUC por proceso.** Dos en el mismo proceso no funcionan. La interpolación usa procesos auxiliares ("carriles"), uno por cada fotograma interpolado que puede caer dentro de un mismo par de fotogramas reales. El auxiliar es `rtxenh.exe fruc-worker`; la app WPF debe distribuir ese ejecutable junto al suyo.
2. **Todo fotograma interpolado sale de dos fotogramas reales**, nunca de otro interpolado.
3. **Tasa de salida:** si la fuente multiplicada por un entero cae a menos del 0,2 % del objetivo, se usa ese múltiplo exacto (29,97 → 59,94 y 119,88) y se conservan todos los fotogramas originales. Si no (24 o 25 → 60), se usa el objetivo exacto.
4. **Añadir fotogramas sin escalar** es una función propia (`--no-upscale`): la interfaz debe permitir FPS sin VSR.
5. **Orden por defecto:** interpolar primero. Pendiente de confirmación visual del usuario.
6. **Fuente que ya alcanza el objetivo:** se rechaza antes de empezar; en la interfaz, la opción aparece desactivada con su motivo.
7. **Aviso de repeticiones:** cuando FRUC repite más del 10 % de los fotogramas interpolados.
8. **`rtxenh.dll` nativo y nombre del ejecutable:** la consola carga el nativo desde la subcarpeta `native\` porque su ensamblado administrado también se llama `rtxenh.dll`.
