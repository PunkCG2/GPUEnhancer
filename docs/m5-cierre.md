# M5 — Cierre: cola de archivos y disposición adaptable

Fecha: 2026-11-20. Equipo: RTX 5070 Ti 16 GB, driver 621.14, Windows 11 en tema oscuro.

Diseño: `docs/superpowers/specs/2026-11-20-cola-y-disposicion-design.md`.

## Qué quedó hecho

- **Cola de archivos.** Imágenes y videos mezclados, añadidos por arrastre (archivos o carpetas), por botón, o como argumentos. Cada fila con sus ajustes, su estado y su vista previa.
- **"Aplicar a todos"** los de su mismo tipo, adaptando lo que no vale para cada fila.
- **Proceso lineal** de arriba abajo; un fallo no detiene el lote; cancelar conserva lo hecho y deja lo pendiente en cola.
- **Carpeta de lote única** con subcarpetas `Video` e `Img` (nombres fijos en el código, independientes del idioma). Nombres repetidos resueltos con `(2)`, `(3)`…, sin preguntar.
- **Abrir la carpeta al terminar**, con casilla recordada, y botón "Abrir carpeta".
- **Tres disposiciones** elegidas por la relación de aspecto de la ventana, con histéresis del 5 %. Solo la vista previa crece.
- Carpeta y casilla recordadas en `%APPDATA%\GpuEnhancer\settings.json`.

Núcleo C++, motor y consola: sin cambios.

## Pruebas

Ejecutadas por el modelo principal tras los últimos cambios:

| Conjunto | Resultado |
|---|---|
| Nativas del núcleo (GPU real) | 41 de 41 |
| Motor | 207 de 207 |
| Consola (GPU real) | 87 de 87 |
| Lógica pura de la app | 54 de 54 |
| App: modelos de vista, disposición, servicio real y autoprueba de lote (GPU real) | 127 de 127 |

Total: 516. Sin procesos sueltos al terminar.

De las 52 pruebas de la ventana de un solo archivo: 50 migradas a nivel de fila y 2 eliminadas porque el diseño las deja sin objeto (confirmación de reemplazo; salida igual a la entrada, que ahora resuelve el planificador).

## Lote real desde la ventana

Seis archivos añadidos como argumentos: `asco.mp4`, `Ceiba.png`, `Fortnite.mp4`, `nik.png`, un `.md` (no válido a propósito) y `WhatsApp Image … .jpeg`. Se eligió 60 fps en `asco.mp4`, "Aplicar a todos los videos" y "Procesar cola", todo por UI Automation.

| Punto | Visto |
|---|---|
| Archivo no válido | Fila "No admitido" con su motivo; no detiene nada |
| "Aplicar a todos los videos" | `asco.mp4` y `Fortnite.mp4` en `2x · 60 fps`; imágenes sin tocar |
| Proceso lineal | "Archivo 1 de 5 · quedan 02:04"; fila con "Procesando 7 %" y su barra |
| Vista previa durante el lote | Desactivada, con su aviso |
| Fin del lote | "Lote terminado: 5 listos"; todas las filas "Listo" |
| Estructura | `Img\` con tres imágenes, `Video\` con dos videos |
| Nombre con la tasa real | `asco_2x_59.94fps.mp4`, `Fortnite_2x_60fps.mp4` |
| Abrir carpeta al terminar | El Explorador se abrió en la carpeta del lote |
| Cierre de la ventana | Código de salida 0, cero procesos `ffmpeg` o `gpuenh` |

**Incidencia de esta verificación.** El modelo principal quiso dirigir el lote a una carpeta del proyecto escribiendo a mano `settings.json`, y lo escribió con JSON inválido. La app lo trató como dañado (comportamiento correcto), usó la carpeta por defecto y procesó en `D:\My Videos\GPU Enhancer` del usuario: 5 archivos, unos 241 MB, y una ventana del Explorador abierta. No se borró nada ni se tocó ningún archivo existente; se comunicó al usuario.

## Disposiciones

Capturas con seis archivos cargados, a 1500×844 (1,78), 2040×854 (2,39) y 560×996 (0,56), en `spikes/out/ui5/` (fuera de git).

| Modo | Fijo | Crece |
|---|---|---|
| Horizontal | Cola 280 px, ajustes 340 px | Vista previa |
| Ultrapanorámico | Cola 340 px con filas de una línea, ajustes 620 px en dos columnas | Vista previa |
| Vertical | Botones y tira de cola 124 px (84 de tira + 40 de botones), ajustes al alto de su contenido, pie | Vista previa, mínimo 220 px de imagen |

El cambio de modo se vio en vivo al redimensionar la misma ventana.

## Correcciones durante el hito

Todas del modelo principal, tras mirar las capturas:

1. **Sin márgenes.** El contenido tocaba los bordes y el texto de la GPU se cortaba.
2. **Vista previa demasiado pequeña en vertical** (unos 120 px). El mínimo estaba en el control y no en la fila; una fila proporcional no crece por el mínimo de su contenido. Se puso en la fila: 220 px de imagen más 124 px para sus controles.
3. **Huecos en los ajustes.** Una rejilla uniforme igualaba la altura de todos los bloques. Sustituida por una rejilla de dos columnas con alturas propias.
4. **Botones de la cola cortados** en 280 px. Ahora saltan de línea; "Quitar los terminados" pasó a "Quitar terminados".
5. **En vertical los botones se comían la tira de 84 px.** La fila pasa a 124 px.

La prueba de disposición vertical se actualizó a estas medidas (124 y 344), con el motivo anotado en la propia prueba.

## Desviaciones aceptadas respecto al plan

1. Los rótulos fijos de la ventana (títulos de sección, botones) están escritos en el XAML, como en la ventana anterior; solo los textos dinámicos pasan por `UiText`. **Afecta a la futura traducción:** habrá que sacarlos a recursos.
2. Si se cancela justo cuando un archivo termina, la fila queda "Listo" y su resultado se conserva.
3. "Aplicar a todos" también funciona con la cola en marcha, sobre las filas pendientes.
4. La autoprueba acepta más escalas y fps de los que pedía el plan, y usa ajustes en memoria y un shell silencioso (no escribe en `%APPDATA%` ni abre el Explorador).
5. Dos subagentes escribieron el código antes que las pruebas.
6. La fila de cola en vertical mide 124 px, no 84 (corrección 5).

## Resuelto tras el cierre

- **Cuatro archivos obsoletos** (`MainViewModel.cs`, `UiCommands.cs`, `MainViewModelTests.cs`, `CommandThreadTests.cs`): borrados por el usuario con `git rm`. Las exclusiones de compilación que los ocultaban se retiraron de los dos `.csproj`. App: 127 de 127 tras el cambio.
- **Resultados de la verificación** en `D:\My Videos\GPU Enhancer` (5 archivos, 241 MB): borrados por el modelo principal con autorización del usuario, tras comprobar que la carpeta solo contenía esos cinco archivos.

## No comprobado

- **Tema claro** (exige cambiar un ajuste de Windows).
- Arrastrar y soltar con el ratón, archivos o carpetas; se probó el añadido por argumentos. La expansión de carpetas está cubierta por pruebas.
- Diálogos de Añadir y de elegir carpeta.
- Cambio de fila durante una vista previa, "Ajustes adaptados", nombres repetidos, cancelar y reanudar: cubiertos por pruebas del modelo de vista; no vistos en pantalla.
- Monitores reales 9:16 y 21:9: se probó con ventanas de esas proporciones en un monitor.
- Comportamiento al mover la ventana entre monitores con distinta escala de pantalla.
- Navegación por teclado.

## Deuda conocida

- En vertical la barra de desplazamiento de la tira se superpone al borde inferior de las tarjetas.
- El texto de error de una fila se corta a 280 px en horizontal (completo en la información emergente).
- La fila seleccionada usa un bloque de color de énfasis muy saturado.
- Rótulos fijos en XAML (desviación 1).
- Una sola instancia de la app a la vez.

## Proceso

Tres subagentes Haiku: modelos de vista y lógica pura en paralelo, ventana después. Ninguna tarea necesitó ronda de corrección por defectos de lógica; la pasada visual produjo cinco correcciones de maquetación, hechas por el modelo principal.
