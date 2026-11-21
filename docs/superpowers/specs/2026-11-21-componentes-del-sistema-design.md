# Componentes del sistema y descarga en la primera ejecución — diseño

Fecha: 2026-11-21. Estado: pendiente de aprobación.
Modifica la distribución portable (M12, `2026-11-20-distribucion-portable-design.md`).

## Qué se quiere y por qué

El paquete no debe llevar lo que el equipo ya tiene. La app detecta cada componente en el sistema; si está y sirve, lo usa; si no, lo descarga ella misma la primera vez, con un panel de progreso y la interfaz deshabilitada mientras tanto. Lo descargado queda en la carpeta donde se descomprimió la app.

## Decisiones del usuario

- ffmpeg: usar el del sistema si existe; si no, descargarlo en la primera ejecución. Durante la descarga, interfaz deshabilitada y panel con el progreso.
- Origen de ffmpeg: `ffmpeg-9.1-essentials_build.zip` de gyan.dev (GitHub `GyanD/codexffmpeg`, versión 9.1), 113,9 MB, SHA-256 `b9bbbb3a…d658fd`. Licencia GPL v3.
- .NET: usar el instalado en el sistema; deja de ir en el paquete. Si falta, se descarga con su progreso a la vista, como lo demás: para eso se añade un lanzador nativo.
- `DirectML.dll`: usar el de Windows cuando sea lo bastante nuevo; deja de ir en el paquete.

## Qué componentes admiten esto, y cuáles no

| Componente | ¿Puede estar ya en el sistema? | Qué se hace |
|---|---|---|
| ffmpeg y ffprobe | Sí, a menudo | Sistema, o descarga con panel |
| .NET 10 Desktop Runtime | Sí | Sistema, o descarga con ventana de progreso del lanzador |
| `DirectML.dll` | Sí, viene con Windows | Windows si es 1.15.4 o posterior; si no, descarga con panel |
| `onnxruntime.dll` y compañía (16,7 MB) | No | Siguen en el paquete |
| Modelo generativo (4,7 MB) | No | Sigue en el paquete. El archivo público tiene tamaño fijo y hay que convertirlo con `tools\make_onnx_dynamic.py`; la app no puede hacerlo sola |
| `nvngx_vsr.dll`, `NvOFFRUC.dll`, `cudart64_110.dll` | No de forma fiable | Siguen en el paquete. Son de los SDK de NVIDIA; el controlador no garantiza tenerlos |

## Alternativas consideradas

| Alternativa | Por qué no |
|---|---|
| Incluir ffmpeg en el ZIP (diseño anterior) | Sustituida por decisión del usuario. Añadía 100 MB o más a un paquete que muchos equipos no necesitan completo. |
| Descargar ffmpeg sin verificar la huella | Un programa que descarga y ejecuta un `.exe` sin comprobarlo ejecuta lo que le den. |
| FFmpeg-Builds LGPL | Sus archivos cambian cada día o se borran: no se puede fijar una huella duradera. Descartada por el usuario. |
| Dejar que Windows avise de que falta .NET | Descartada por el usuario: todas las descargas deben verse en la app. |
| Lanzador que ejecute el instalador de .NET de Microsoft | Pide permisos de administrador e instala en el sistema. Los archivos sueltos no lo necesitan y quedan en la carpeta. |
| Volver a incluir .NET en el paquete | Descartada por el usuario. El ZIP subiría de unos 25 MB a unos 80. |
| Descargar también ONNX Runtime bajo demanda | Ahorra 16,7 MB a cambio de otra descarga y otro punto de fallo. No está en el sistema, que era el criterio. |

## Diseño

### ffmpeg

**Dónde se busca, en este orden:**
1. En el `PATH` del sistema.
2. En `ffmpeg\` junto a la app (descarga anterior).
3. En `%LOCALAPPDATA%\RtxEnhancer\ffmpeg\` (descarga anterior, cuando la carpeta de la app no admite escritura).

El orden cambia respecto a hoy (hoy gana la copia junto a la app): lo pide el usuario, el del sistema primero.

**"Sirve" significa:** existen `ffmpeg.exe` y `ffprobe.exe` en la misma carpeta, y `ffmpeg -encoders` lista `h264_nvenc`, `hevc_nvenc` y `aac`. Un ffmpeg del sistema sin NVENC cuenta como ausente y se pasa al siguiente lugar. La comprobación se hace una vez al arrancar, en paralelo con la creación del núcleo.

**Si ninguno sirve:** la app descarga el archivo elegido, sin preguntar. Pasos: descargar a un archivo temporal, comprobar tamaño y SHA-256, extraer solo `ffmpeg.exe`, `ffprobe.exe` y el archivo de licencia, comprobar los codificadores, y dejarlo listo. Hasta que la huella coincide no se extrae ni se ejecuta nada. Se extrae por nombres de entrada exactos, nunca "todo el ZIP".

**Dónde queda:** `ffmpeg\` junto a la app. Si esa carpeta no admite escritura (por ejemplo, bajo `Archivos de programa`), en `%LOCALAPPDATA%\RtxEnhancer\ffmpeg\`. Propuesta mía; sin ella la descarga fallaría en esas carpetas.

**En disco:** unos 190 MB (dos ejecutables estáticos). Estimado; se medirá.

### DirectML

- Sin copia propia, ONNX Runtime carga el `DirectML.dll` de Windows. La app mira la versión del archivo de `System32`: si es 1.15.4 o posterior (la versión con la que se probó), "Generativo" funciona sin más.
- Si es anterior o falta: la primera vez que se elige "Generativo", la app descarga el paquete `Microsoft.AI.DirectML` 1.15.4 de nuget.org (Microsoft), comprueba su SHA-256 y extrae solo `DirectML.dll` a la carpeta de la app, o a `%LOCALAPPDATA%\RtxEnhancer\` si no admite escritura. Mismo panel que ffmpeg.
- Una copia propia, si existe, gana siempre a la de Windows.
- La detección de componentes de M12 cambia: `DirectML.dll` deja de ser un archivo obligatorio junto a la app y pasa a tener tres estados: disponible, descargable, no disponible.

### .NET y el lanzador nativo

La app es un programa .NET: sin .NET no arranca y no puede mostrar nada. Por eso el `RtxEnhancer.exe` de la carpeta pasa a ser un **lanzador nativo** (C++, sin dependencias), y la app queda en una subcarpeta.

```
RtxEnhancer\
  RtxEnhancer.exe      lanzador nativo
  LICENCIAS.txt
  app\                 la app .NET y sus bibliotecas (su ejecutable sigue llamándose RtxEnhancer.exe)
  dotnet\              solo si se descargó .NET
```

**Qué hace el lanzador:**
1. Busca .NET 10 Desktop Runtime: primero el del sistema, luego `dotnet\` junto a él, luego `%LOCALAPPDATA%\RtxEnhancer\dotnet\`.
2. Si lo encuentra, abre `app\RtxEnhancer.exe` con los mismos argumentos y termina. No muestra nada.
3. Si no, muestra una ventana con el progreso y descarga de Microsoft los dos archivos de .NET 10.0.15 en su versión de archivos sueltos (no el instalador):
   - `dotnet-runtime-10.0.15-win-x64.zip`, 35,3 MB.
   - `windowsdesktop-runtime-10.0.15-win-x64.zip`, 37,4 MB.
   Ambos de `builds.dotnet.microsoft.com`, con el SHA-512 que publica Microsoft en sus metadatos oficiales, fijado en el código.
4. Comprueba las huellas, descomprime los dos en `dotnet\` y abre la app indicándole que use esa copia (variable de entorno `DOTNET_ROOT`, que heredan también los procesos auxiliares de FRUC).

- Sin instalador y sin permisos de administrador. Nada se instala en el sistema.
- Si la carpeta no admite escritura: `%LOCALAPPDATA%\RtxEnhancer\dotnet\`.
- La ventana del lanzador es una ventana nativa de Windows: barra de progreso, megabytes, origen y **Cancelar**. Se parece al panel de la app pero no es el mismo: no puede usar la interfaz de la app. Idioma: el de Windows (español, inglés o portugués; inglés en otro caso), porque aún no puede leer el de la app.
- Fallo o cancelación: mensaje con el motivo, **Reintentar** y **Cerrar**. El texto dice la alternativa: instalar .NET 10 Desktop Runtime.
- El lanzador no espera a que la app termine. Las pruebas y la automatización usan `app\RtxEnhancer.exe` directamente.
- Lo que la app descarga (ffmpeg, DirectML) queda dentro de `app\`.
- En disco: unos 170 MB. Estimado; se medirá.

### Interfaz

- Un panel sobre toda la ventana, que deja el resto deshabilitado: qué se descarga, de dónde, barra de progreso, megabytes descargados y totales, y un botón **Cancelar**.
- **Fallo o cancelación de ffmpeg:** el panel muestra el motivo, **Reintentar** y **Cerrar**. Al cerrar, la app queda como hoy cuando no encuentra ffmpeg (no se puede procesar), con un botón para volver a intentarlo. El texto dice la alternativa: instalar ffmpeg en el sistema.
- **Fallo o cancelación de DirectML:** la fila vuelve a VSR y "Generativo" queda deshabilitado con el motivo, como ya hace M12 con un componente ausente.
- Textos en los tres idiomas.

### Red y privacidad

- Solo cuatro descargas HTTPS posibles, a direcciones fijas en el código: la versión 9.1 de `GyanD/codexffmpeg` en GitHub, el paquete 1.15.4 de `Microsoft.AI.DirectML` en nuget.org, y los dos archivos de .NET 10.0.15 en `builds.dotnet.microsoft.com`.
- No se envía ningún dato del usuario. La petición se identifica como `RtxEnhancer/<versión>`.
- No hay búsqueda de actualizaciones ni ninguna otra conexión.

### Consola y modo de prueba

- `rtxenh.exe` y `RtxEnhancer.exe --selftest` no descargan nada: si falta un componente, lo dicen y terminan.

### Paquete y script de publicación

- `tools\publicar.ps1` deja de copiar ffmpeg; desaparecen `-SinFfmpeg` y `third_party\ffmpeg\`.
- Publica dependiente del sistema y sin `DirectML.dll`, en `app\`, y compila y copia el lanzador nativo a la raíz. Comprueba que el lanzador abre la app.
- `LICENCIAS.txt`: salen .NET y DirectML como componentes incluidos; ffmpeg y DirectML pasan a un apartado "se descargan si hacen falta", con su origen y licencia. La licencia de ffmpeg se guarda junto a los ejecutables descargados.
- `LICENCIAS.txt` añade .NET al apartado "se descargan si hacen falta".
- Tamaño estimado, sin medir: carpeta de unos 45 MB, ZIP de unos 25 MB (hoy 200 y 96).

## Fuera de alcance

- Actualizar ffmpeg o DirectML una vez descargados.
- Elegir a mano un `ffmpeg.exe` desde la interfaz.
- Actualizar .NET una vez descargado: la versión va fijada en el lanzador. Una corrección de seguridad de .NET pide publicar una versión nueva de la app, o que el usuario instale .NET en el sistema (que tiene prioridad).
- Servidores intermedios (proxy) con autenticación: se usa la configuración de red de Windows tal cual.

## Riesgos conocidos

- **El enlace de gyan.dev puede desaparecer.** Es una versión publicada con enlace permanente, pero depende de un tercero. Si desaparece, la descarga falla con un mensaje claro y hay que publicar una versión nueva de la app. No hay segundo origen.
- **`DirectML.dll` de Windows en versiones no probadas.** Solo se ha visto la 1.15.6 de este equipo. Una versión posterior a la 1.15.4 podría comportarse distinto; no hay forma de probarlas todas.
- **Los enlaces de .NET de Microsoft** son de una versión concreta. Microsoft los mantiene desde hace años, pero es un tercero.
- **El lanzador es código nuevo en C++ que descarga y descomprime.** Es la pieza con más superficie de fallo de este diseño.
- **Icono de la barra de tareas:** al ser dos ejecutables, un acceso anclado al lanzador puede aparecer separado de la ventana de la app. Se comprobará; si ocurre, se corrige dando a ambos el mismo identificador de aplicación.
- **Licencia GPL de ffmpeg.** La app no lo distribuye: lo descarga el equipo del usuario desde su publicador. Esto no es una revisión legal.
- **Antivirus.** Un programa que descarga un `.exe` y lo ejecuta puede despertar avisos.
- **Sin conexión en la primera ejecución** y sin ffmpeg en el sistema: la app no puede procesar hasta que haya red o se instale ffmpeg.

## Comprobación

- Pruebas del motor con un servidor HTTP local (sin internet): descarga correcta, huella incorrecta (no se extrae nada), tamaño incorrecto, corte a media descarga, cancelación (no queda archivo temporal), ZIP sin las entradas esperadas, carpeta sin permiso de escritura (usa la otra).
- Búsqueda de ffmpeg: sistema con NVENC; sistema sin NVENC más copia descargada; nada.
- Modelo de vista con servicio simulado: panel visible e interfaz deshabilitada durante la descarga; fallo; cancelación; reintento.
- DirectML: versión de Windows suficiente, insuficiente y ausente, con rutas simuladas.
- **Una descarga real, hecha por mí en este equipo, que la aprobación de este diseño autoriza:** `ffmpeg-9.1-essentials_build.zip`, 113,9 MB, de `github.com/GyanD/codexffmpeg`, con el `PATH` sin ffmpeg, desde la carpeta publicada copiada a otra ruta; después, una imagen y un video procesados con ese ffmpeg.
- La descarga real de DirectML no se puede provocar aquí sin simular una versión antigua: se comprueba forzándola con una variable de entorno de pruebas. Archivo: `microsoft.ai.directml.1.15.4.nupkg`, de `api.nuget.org`; el tamaño se dirá antes de descargarlo.
- Lanzador: pruebas nativas de sus piezas (búsqueda de .NET con carpetas simuladas, comprobación de huella, descompresión). Con .NET en el sistema, abre la app sin mostrar ventana y pasa los argumentos.
- **Descarga real de .NET, que la aprobación de este diseño autoriza:** los dos archivos indicados arriba (35,3 y 37,4 MB, de `builds.dotnet.microsoft.com`), forzada con una variable de entorno de pruebas porque este equipo ya tiene .NET 10. Después: la app arranca usando la copia de `dotnet\` (se comprueba mirando de qué carpeta cargó sus bibliotecas) y procesa un video a 120 fps, que usa los procesos auxiliares.
- No comprobable aquí: un Windows sin .NET de verdad, y un Windows con un DirectML antiguo de verdad.
