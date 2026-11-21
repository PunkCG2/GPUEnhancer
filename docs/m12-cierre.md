# M12 — Cierre: distribución portable

Fecha: 2026-11-21. Equipo: RTX 5070 Ti 16 GB, driver 621.14.
Diseño: `docs/superpowers/specs/2026-11-20-distribucion-portable-design.md`. Plan: `docs/superpowers/plans/2026-11-21-m12-distribucion-portable.md`.

## Qué se hizo

`tools\publicar.ps1` genera `dist\RtxEnhancer-1.0.0-win-x64.zip`: una carpeta `RtxEnhancer\` con .NET incluido, que se descomprime y se ejecuta.

- **Detección de componentes del método generativo.** Se comprueban seis archivos (los dos del modelo y cuatro bibliotecas). Si falta uno, "Generativo" aparece deshabilitado y el motivo dice la ruta del archivo. Si el modelo no se puede abrir, el trabajo o la vista previa falla, la opción queda deshabilitada hasta cerrar la app y las filas que la tenían vuelven a VSR con el aviso de ajustes adaptados. Las filas ya terminadas no se tocan.
- **El auxiliar de FRUC es `RtxEnhancer.exe fruc-worker`.** Desaparecen la carpeta `worker\` y la dependencia de la app sobre la consola. El modo auxiliar sale antes de usar la interfaz: sin ventana y sin participar en la instancia única. La consola conserva `rtxenh.exe fruc-worker` con el mismo código.
- **Versión 1.0.0** en la app.
- **Script de publicación**, un solo comando: compila el núcleo nativo, publica con .NET incluido en carpetas propias bajo `dist\`, copia ffmpeg y lo comprueba, comprueba el modelo, escribe `LICENCIAS.txt`, copia los archivos de licencia de los paquetes NuGet, limpia archivos de depuración, comprueba el contenido y el auxiliar, y comprime. `-SinFfmpeg` empaqueta sin ffmpeg y lo dice en el resumen.

## Medido

| | |
|---|---|
| Carpeta publicada, sin ffmpeg | 199,7 MB, 418 archivos |
| ZIP, sin ffmpeg | 96,4 MB |
| Arranque del auxiliar nuevo (`fruc-worker --probe`) | 0,47 a 0,56 s |

El diseño estimaba unos 200 MB sin ffmpeg: coincide.

## Comprobado

Carpeta publicada copiada a otra ruta (con un espacio en el nombre) y ejecutada desde allí con `--selftest`:

| Prueba | Resultado |
|---|---|
| Imagen 2x, VSR | 1312×1038 |
| Video 2x, VSR | 1280×716, 30 fps |
| Video 2x a 120 fps, VSR (usa el auxiliar) | 1280×716, 120 fps |
| Imagen 2x, Generativo | 1312×1038 |
| Video 2x, Generativo | 1280×716, 30 fps |
| Video 2x a 60 fps, Generativo (modelo y auxiliar a la vez) | 1280×716, 60 fps |
| Sin `DirectML.dll`: Generativo | rechazado, el mensaje nombra el archivo |
| Sin `DirectML.dll`: VSR | funciona |
| Sin `Microsoft.ML.OnnxRuntime.dll`: Generativo | rechazado, el mensaje nombra el archivo |
| Sin `Microsoft.ML.OnnxRuntime.dll`: VSR | funciona; la app arranca |

- Tras publicar, la compilación de desarrollo no cambió (mismas fechas en `bin`, mismo contenido en `obj`), `git status` no muestra `dist` y las pruebas de la app pasan, FRUC incluido.
- Sin `-SinFfmpeg` y sin ffmpeg aportado, el script se detiene antes de compilar con un mensaje que dice dónde ponerlo.

## Pruebas

| Conjunto | Resultado |
|---|---|
| Nativas del núcleo (GPU real) | 48 de 48 |
| Lógica pura de la app | 119 de 119 |
| Motor | 307 de 307 |
| App (GPU real) | 199 de 199 |
| Consola (GPU real) | 94 de 94 |

Total: 767. Nuevas en este hito: 11 del motor y 4 de la app.

## Sin resolver o sin comprobar

- **ffmpeg no está incluido.** `third_party\ffmpeg\bin\` no existe. El ZIP actual usa el ffmpeg del `PATH`. La copia de ffmpeg, la comprobación de codificadores y la de licencia del script no se han ejecutado nunca. Tampoco se ha comprobado que la app publicada use su propio ffmpeg antes que el del `PATH` (eso sí tiene prueba del motor).
- **Windows sin .NET instalado:** no comprobable en este equipo.
- **Interfaz de la carpeta publicada:** solo se ejecutó `--selftest`. No se abrió la ventana desde la copia ni se vio en pantalla la opción deshabilitada con su tooltip.
- **Modelo dañado en la app real:** cubierto por pruebas del motor y del modelo de vista; no provocado en la carpeta publicada.
- **Enlaces de `LICENCIAS.txt`:** escritos de memoria por el subagente, sin abrir. Los de NVIDIA apuntan solo al dominio. Ninguna licencia se ha leído.
- **`NvOFFRUC.dll` escribe `Optical Flow Grid Size: 4` en la salida estándar** al terminar. Ya ocurría con la consola. Llega después del último dato del protocolo, así que no lo rompe, pero la salida del auxiliar no lleva solo protocolo.
- **Pruebas en rojo primero:** tarea 2, sí. Tarea 1, solo la del modelo de vista; las del motor se escribieron y pasaron sin verse fallar.
- **Fallo intermitente de `FrucLaneInterpolatorTests.Cancel_during_startup`:** visto una vez antes de este hito; no reproducido en 101 ejecuciones. Sin causa.
- **Carpeta `native\` antigua** en la salida de desarrollo de la app (del 20 de noviembre): nada la genera ya. No se borró. No llega al paquete.
- Firma de binarios, "Abrir con" y actualizaciones: fuera de alcance, como en el diseño.

## Proceso

Tres tareas en serie, cada una con un subagente Haiku: compartían compilación y la única GPU. Revisión de cada diff por el modelo principal, con dos correcciones: las filas terminadas ya no vuelven a VSR cuando el método generativo deja de estar disponible, y el script comprueba ffmpeg antes de compilar.
