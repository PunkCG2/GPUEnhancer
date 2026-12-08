# M13 — Cierre: componentes del sistema y descarga en la primera ejecución

Fecha: 2026-11-21. Equipo: RTX 5070 Ti 16 GB, driver 621.14, Windows 11.
Diseño: `docs/superpowers/specs/2026-11-21-componentes-del-sistema-design.md`. Plan: `docs/superpowers/plans/2026-11-21-m13-componentes-del-sistema.md`.

## Qué se hizo

El paquete ya no lleva .NET ni ffmpeg. Cada uno se usa del sistema si está; si no, se descarga la primera vez con el progreso a la vista.

- **Lanzador nativo** (`src\launcher`, C++): es el `GpuEnhancer.exe` de la raíz del paquete. Busca .NET 10 en el sistema, junto a él y en `%LOCALAPPDATA%\GpuEnhancer\dotnet`. Si lo hay, abre `app\GpuEnhancer.exe` sin mostrar nada. Si no, muestra una ventana de progreso, descarga los dos archivos de .NET 10.0.15 de Microsoft, comprueba su SHA-512, los descomprime y abre la app usando esa copia.
- **Descargas verificadas en el motor:** tamaño con tope duro y SHA-256 comprobados antes de extraer nada; solo HTTPS; extracción por nombres fijos; un único acceso exclusivo al archivo desde la descarga hasta la extracción.
- **Búsqueda de ffmpeg:** `PATH`, luego `ffmpeg\` junto a la app, luego `%LOCALAPPDATA%\GpuEnhancer\ffmpeg`. Solo cuenta si están `ffmpeg.exe` y `ffprobe.exe` y tiene NVENC y AAC.
- **Panel de descarga en la app:** si falta ffmpeg, un panel sobre toda la ventana lo descarga al momento, con progreso, **Cancelar**, y tras un fallo **Reintentar** y **Cerrar**. El resto de la ventana queda deshabilitado. `--selftest` y la consola no descargan nunca.
- **Publicación:** la app se publica dependiente del sistema en `app\`, y el lanzador va en la raíz. `DirectML.dll` sigue incluido (decisión del usuario: el paquete de Microsoft del que habría que extraerlo pesa 192,9 MB).

## Medido

| | M12 | M13 |
|---|---|---|
| Carpeta del paquete | 199,7 MB | 60,5 MB |
| ZIP | 96,4 MB | 34,4 MB |
| Archivos | 418 | 24 |

| Descarga, si hace falta | Tamaño | En disco |
|---|---|---|
| .NET 10.0.15 (dos archivos, Microsoft) | 72,7 MB | 171,4 MB, 480 archivos |
| ffmpeg 9.1 (gyan.dev, GitHub) | 113,9 MB | 210,8 MB |

- Lanzador con .NET ya presente: 152 ms hasta abrir la app. Ejecutable de 245 KB.
- En este equipo y esta red: .NET descargado y listo en 3 s; ffmpeg en unos 7 s.

## Comprobado con descargas reales

Sobre una copia del paquete en otra ruta (con un espacio en el nombre):

- **.NET:** forzando al lanzador a ignorar el .NET del sistema. Ventana de progreso vista. Descarga, huella y descompresión correctas; sin restos. La app arrancó cargando `coreclr.dll` desde `dotnet\` de la copia, y procesó un video a 120 fps, que usa los procesos auxiliares de FRUC (heredan la copia de .NET).
- **ffmpeg:** con el `PATH` sin ffmpeg. El panel apareció, se pulsó **Cancelar** a media descarga (estado de fallo con Reintentar y Cerrar, visto), se pulsó **Reintentar** y terminó. Quedaron `ffmpeg.exe`, `ffprobe.exe` y `LICENSE.txt` en `app\ffmpeg\`, sin restos. La cabecera pasó a "GeForce RTX 5070 Ti · VSR · FRUC". Con ese ffmpeg y el `PATH` aún sin ffmpeg: una imagen a 2x y un video a 2x y 60 fps, correctos.

## Pruebas del lanzador: seguridad y estabilidad

35 pruebas en `tests\launcher` (`run_tests.ps1`), contra un servidor local. Todas pasan.

**Seguridad**
- SHA-512 incorrecto: rechazado y borrado. Con un valor que no es una huella real, falla cerrado.
- Cuerpo un byte más largo que lo esperado: rechazado en el tope.
- `http://` y redirección de `https` a `http`: rechazados.
- Archivo con entradas `..\`, ruta absoluta o enlaces: nada escrito fuera del destino.
- Un `tar.exe` falso en la carpeta actual y al principio del `PATH`: no se ejecuta (se usa siempre el de `System32` por su ruta completa).
- El archivo descargado no admite escritores mientras se comprueba y se extrae.
- Los argumentos (espacios, comillas, barras finales, `ñ`, emoji) llegan intactos a la app.
- Una ruta con espacios no abre otro programa de nombre parecido.
- Protecciones del ejecutable, comprobadas con `dumpbin`: direcciones aleatorias, sin ejecución de datos, Control Flow Guard; `winhttp.dll` y `bcrypt.dll` se cargan de forma diferida, después de restringir la carga de bibliotecas a `System32`.

**Estabilidad**
- Corte a media descarga, servidor bloqueado, 404, 500 y sin servidor: error, sin restos, y el reintento funciona.
- Cancelar antes, durante y justo antes de terminar: sin restos.
- Carpeta `dotnet` a medias: cuenta como ausente y se repone.
- Carpeta sin permiso de escritura: usa la del usuario.
- Dos peticiones a la vez: una sola descarga.
- Carpeta con espacios, `ñ` y emoji.
- 50 ejecuciones seguidas con .NET presente: todas correctas y sin procesos colgados.

**Revisión de código:** leí el lanzador entero. Dos cambios míos: las huellas reales de Microsoft y la configuración de proxy automática de Windows. No encontré fallos de seguridad.

## Pruebas, todas

| Conjunto | Resultado |
|---|---|
| Nativas del núcleo (GPU real) | 48 de 48 |
| Lanzador | 35 de 35 |
| Lógica pura de la app | 119 de 119 |
| Motor | 340 de 340 |
| App (GPU real) | 210 de 210 |
| Consola (GPU real) | 94 de 94 |

Total: 846. Nuevas en este hito: 35 del lanzador, 33 del motor y 11 de la app.

## Límites encontrados

- **Carpeta de .NET de hasta 180 caracteres.** `tar.exe` de Windows no extrae en rutas más largas (con 270 caracteres termina sin error y sin extraer nada). Si la carpeta del paquete es más larga, el lanzador usa `%LOCALAPPDATA%`; si tampoco cabe, avisa antes de descargar.
- **Cancelar con la red bloqueada** puede tardar hasta 30 s en el lanzador: la cancelación se mira entre lecturas.

## Sin resolver o sin comprobar

- **Un Windows sin .NET de verdad.** Aquí solo forzando al lanzador a ignorar el del sistema.
- **Fallo real de red en la ventana del lanzador:** los estados de error, Reintentar y Cerrar del lanzador solo se han probado en la biblioteca, no vistos en pantalla. Los del panel de la app sí.
- **"Sin ventana cuando hay .NET":** no medido en pantalla; se deduce del código y del tiempo de 152 ms.
- **Dos lanzadores como dos procesos a la vez:** probado con dos hilos, no con dos procesos.
- **Carga de una DLL falsa junto al lanzador:** no probada en ejecución; se comprobó que el ejecutable no importa de forma directa ninguna biblioteca que no sea del sistema.
- **`tar.exe` con archivos hostiles:** mis comprobaciones rechazan esos archivos antes de que `tar` los toque, así que el comportamiento propio de `tar` no se ejercitó. Como la huella se comprueba antes, el archivo que llega a `tar` es exactamente el de Microsoft.
- **Proxy con autenticación, antivirus:** sin probar.
- **Icono de la barra de tareas** con dos ejecutables: sin comprobar.
- **Con ffmpeg ausente, añadir archivos** sigue intentando analizarlos y las filas muestran el error de ffmpeg. Sin prueba.
- **Enlaces de `LICENCIAS.txt`:** sin abrir. Ninguna licencia leída. ffmpeg descargado es GPL versión 3.
- **`FrucLaneInterpolatorTests.Cancel_during_startup`:** volvió a fallar una vez con el equipo cargado, durante la tarea 1, y pasó al repetir. Dos apariciones en total. Sin causa confirmada.
- **Pruebas en rojo primero:** motor y lanzador, sí. App: el rojo fue un error de compilación, no cada prueba fallando.

## Proceso

Cuatro tareas. Motor y lanzador en paralelo (C# y C++ nativo: ni compilación ni GPU compartidas), después la app; cada una con un subagente Haiku. El script de publicación lo hice yo: eran unas 30 líneas. Revisión de cada diff, las descargas reales y este informe, por el modelo principal. Correcciones mías: acceso único y exclusivo al archivo descargado en el motor; errores de disco traducidos; tamaño real de ffmpeg; huellas de .NET; proxy automático; fondo de la ventana del lanzador; velo y tarjeta opacos en el panel de la app.

Descargas hechas en las pruebas: los dos archivos de .NET, dos veces; el de ffmpeg, dos veces. Las copias de prueba se borraron.
