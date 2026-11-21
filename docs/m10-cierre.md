# M10 — Cierre: limpieza de código

Fecha: 2026-11-20.
Origen: bloque 4 del análisis general de optimización. Sin cambio de comportamiento; hecho por el modelo principal.

## 1. Un único arranque de procesos

El bloque que prepara un proceso auxiliar (sin shell, sin ventana, tres flujos redirigidos, argumentos uno a uno) estaba escrito cinco veces.

- `PipedProcess.StartInfo` (motor): una sola definición. La usan `FfmpegRunner`, `FfmpegPipePipeline` y los dos puntos de `FrucLaneInterpolator`.
- `FfmpegTool.Run` (motor, público): ejecutar ffmpeg desde fuera del motor. La app lo usa para el segmento original de la vista previa.
- Se eliminó `EnhancerService.RunFfmpeg` (unas 50 líneas): era un quinto ejecutor de ffmpeg propio de la app.
- Se eliminaron tres textos que solo usaba ese ejecutor, en los tres idiomas: `Err_FfmpegNotStarted`, `Err_FfmpegFailed`, `Err_NoDetails`.

Cambio visible menor: si ffmpeg falla al codificar el segmento original de una vista previa, el mensaje es ahora el del motor ("ffmpeg.exe terminó con código N") con las últimas líneas de stderr como detalle técnico, igual que el resto de errores de ffmpeg. Antes era "ffmpeg falló: última línea".

Lo que no se unificó: la lógica alrededor del arranque (lectura de tuberías, cancelación, esperas) es distinta en cada sitio por necesidad y se dejó como estaba.

## 2. `QueueItemViewModel` en cinco archivos

Era un archivo de 1567 líneas. Ahora es una clase parcial repartida por secciones:

| Archivo | Contenido | Líneas |
|---|---|---|
| `QueueItemViewModel.cs` | Campos, identidad y estado de la fila, nombre de salida, ayudas | 335 |
| `QueueItemViewModel.Options.cs` | Opciones que lee y fija el panel de ajustes | 232 |
| `QueueItemViewModel.Preview.cs` | Vista previa: lo que enlaza el panel y cómo se lanza, cancela y guarda | 220 |
| `QueueItemViewModel.Queue.cs` | Lo que la cola hace con una fila | 293 |
| `QueueItemViewModel.Rules.cs` | Reglas de las opciones: qué se puede elegir, tamaño, nombre sugerido, bloqueos | 536 |

Es solo mover código: comprobado comparando todas las líneas antes y después (las únicas diferencias son las cabeceras de los archivos nuevos).

**Alcance real frente al análisis.** El análisis proponía partirla en tres clases. No se hizo: sigue siendo una clase. Separarla en clases exige repartir un estado que hoy se protege con un único cerrojo, con riesgo real de regresiones y sin beneficio para el usuario. Lo conseguido es navegabilidad, no menos acoplamiento.

## Pruebas

| Conjunto | Resultado |
|---|---|
| Nativas del núcleo (GPU real) | 48 de 48 |
| Lógica pura de la app | 104 de 104 |
| Motor | 256 de 256 |
| App (GPU real) | 158 de 158 |
| Consola (GPU real) | 87 de 87 |

Total: 653, las mismas que antes. No se añadieron pruebas: no hay comportamiento nuevo.

## Sin hacer

- `FfmpegTool.Run` no tiene prueba propia; lo cubren las pruebas de vista previa de video del servicio.
- El mensaje nuevo de fallo del segmento original no se provocó ni se vio en la app.
- `Rules.cs` sigue siendo grande (536 líneas).

## Estado del análisis general

Bloques 1 a 4 cerrados (M8, M9, prueba de NGX, M10). Hallazgos retirados por infundados: S1 (lista blanca de ffmpeg), P2 (arranque de NGX) y P4 (`ReadyToRun`). Sin tocar: P7 (decodificación por GPU, no recomendada) y S5 (firma de binarios, decisión de distribución).
