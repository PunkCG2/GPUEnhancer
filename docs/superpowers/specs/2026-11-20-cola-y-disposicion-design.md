# GPU Enhancer — Cola de archivos y disposición adaptable: diseño

Fecha: 2026-11-20. Estado: aprobado por el usuario el 2026-11-20.

Amplía `2026-11-20-gpu-enhancer-design.md`. Donde lo contradiga, manda este documento.
Las decisiones marcadas **[usuario]** las tomó el usuario. Las marcadas **[propuesta]** son de Claude y se pueden corregir.

## 1. Intención

La app procesa hoy un archivo cada vez. El usuario necesita preparar varios archivos y dejarlos procesando sin atenderlos uno a uno, **sin perder la vista previa**. **[usuario]**

Además, la ventana debe reorganizarse según su forma, porque se usará maximizada en una pantalla vertical (1080×1920), en una horizontal normal y en una ultrapanorámica (3440×1440). **[usuario]**

## 2. Objetivos, no-objetivos, anti-objetivos

**Objetivos**
- Cola de archivos (imágenes y videos mezclados) con ajustes propios por archivo. **[usuario]**
- Proceso lineal: uno tras otro, de arriba abajo. **[usuario]**
- Vista previa antes/después del archivo seleccionado, como hoy. **[usuario]**
- Carpeta de salida única para el lote, con subcarpetas `Video` e `Img`. **[usuario]**
- Disposición elegida por la relación de aspecto de la ventana. **[usuario]**

**No-objetivos**
- Proceso en paralelo. Con una sola GPU, dos videos a la vez tardan casi lo mismo que en serie y usan el doble de memoria.
- Guardar la cola entre sesiones.
- Reordenar la cola arrastrando filas (se puede quitar y volver a añadir).
- Traducción de la interfaz. Solo se deja preparado lo que aquí se indica.
- Cambios en el núcleo C++, el motor o la consola.

**Anti-objetivos**
- Que un archivo que falla detenga el lote.
- Que haya que confirmar algo por cada archivo.
- Que el nombre de una carpeta o de un archivo de salida dependa del idioma de la app.

## 3. Enfoques considerados

**Ajustes**
- A. Un ajuste para todo el lote. Simple, pero un lote con fotos y videos, o con videos a 30 y a 60 fps, no admite un único ajuste.
- **B. Ajustes por archivo, con "Aplicar a todos" — elegido [usuario].** La ventana actual con una lista al lado; resuelve el lote mixto y la vista previa sigue siendo de un archivo concreto.

**Proceso**
- **Cola lineal — elegido [usuario].** Usa el motor tal cual está.
- Paralelo. Descartado por ahora (ver no-objetivos).

**Disposición**
- Por ancho en píxeles. Descartado **[usuario]**: una ventana maximizada en una pantalla 1080×1920 es ancha en píxeles y aun así vertical.
- **Por relación de aspecto — elegido [usuario].**

## 4. Comportamiento de la cola

**Añadir**
- Arrastrar a la ventana uno o varios archivos, o carpetas (se añaden los archivos admitidos que contengan, sin entrar en subcarpetas **[propuesta]**), o botón Añadir (selección múltiple).
- Se puede añadir mientras la cola corre; lo nuevo va al final.
- Cada archivo se sondea al añadirlo. Si no es imagen ni video admitido, entra igualmente en la lista marcado con error y su motivo, para que el usuario vea qué se descartó; no se procesa. **[propuesta]**
- El mismo archivo añadido dos veces da dos filas: sirve para sacar dos variantes. **[propuesta]**
- Al añadir, el primer archivo nuevo queda seleccionado si no había ninguno.

**Filas**
- Cada fila muestra nombre, resumen de ajustes (`2x · 60 fps`) y estado.
- Estados: `En cola`, `Procesando` (con su porcentaje), `Listo`, `Error` (con motivo), `Cancelado`.
- Quitar: la fila seleccionada, o "Quitar los terminados". No se puede quitar la que está en proceso.

**Seleccionar**
- Seleccionar una fila muestra su vista previa y sus ajustes, con el mismo comportamiento de hoy.
- Fila en `Procesando` o `Listo`: ajustes en solo lectura. Una fila `Listo`, `Error` o `Cancelado` tiene "Volver a poner en cola", que la devuelve a `En cola` y desbloquea sus ajustes. **[propuesta]**

**Ajustes por archivo**
- Valores por defecto al añadir: los mismos de hoy (2x, calidad Alta, FPS Original, HEVC, formato Igual, compresión 92).
- "Aplicar a todos los videos" / "Aplicar a todas las imágenes" copia los ajustes de la fila seleccionada a las demás filas `En cola` de su mismo tipo.
- Si un ajuste copiado no vale para otra fila, se adapta y la fila queda marcada "Ajustes adaptados" hasta que el usuario la seleccione **[propuesta]**:
  - FPS que la fuente ya alcanza → Original.
  - Factor o tamaño exacto no permitido → el mayor factor permitido para esa fila.
  - H.264 con salida mayor de 4096 → HEVC.
  - "Sin escalar" con FPS que quedó en Original → 2x.

**Procesar**
- "Procesar cola" recorre las filas `En cola` de arriba abajo.
- Un fallo marca la fila como `Error` y la cola sigue con la siguiente.
- "Cancelar" detiene la fila en curso (queda `Cancelado`, sin archivo parcial) y detiene la cola. Lo terminado se conserva; lo pendiente sigue `En cola`. "Procesar cola" de nuevo continúa con lo pendiente.
- Al terminar: resumen en la línea de estado, `Lote terminado: 3 listos, 1 con error`.
- Cerrar la ventana durante el proceso: se cancela como hoy, sin procesos ni archivos sueltos.

**Vista previa**
- Igual que hoy para la fila seleccionada: imagen, sola al cambiar ajustes; video, con su botón y el tope del 15 %.
- Mientras la cola procesa: desactivada, con su motivo. La GPU es una sola.
- Cada fila conserva su vista previa mientras sus ajustes no cambien, para no regenerarla al volver a seleccionarla. Se libera al quitar la fila. **[propuesta]**

**Progreso**
- Por fila: su porcentaje.
- Del lote: `Archivo 2 de 4 · quedan 03:10`. El tiempo restante es el del archivo en curso; no se estima el del lote entero, porque depende de archivos aún sin empezar. **[propuesta]**

## 5. Salida

```
<carpeta del lote>\
    Img\      foto1_2x.jpg, logo_3x.png
    Video\    clip_a_2x_60fps.mp4, clip_b_4x.mp4
```

- Una carpeta para todo el lote, elegida por el usuario y visible junto a "Procesar cola". **[usuario]**
- Subcarpetas `Video` e `Img`, con esos nombres exactos y fijos en el código. **[usuario]**
- Las subcarpetas se crean al procesar el primer archivo de cada tipo.
- En cada fila se puede editar el **nombre** del archivo; la carpeta la determina el lote.
- Nombre sugerido: el de hoy (`<nombre>_<etiqueta>.<ext>`).
- Nunca se pregunta por archivo. Si el nombre ya existe en disco, o coincide con el de otra fila del lote, se usa `nombre (2)`, `nombre (3)`… El nombre definitivo se fija al empezar a procesar la fila. **[propuesta]**
- Nunca se escribe sobre un archivo de entrada.
- Carpeta por defecto: la última usada; la primera vez, `Videos\GPU Enhancer` del usuario. La elección se recuerda entre sesiones. **[propuesta]**
- Sin carpeta válida o sin permiso de escritura: "Procesar cola" desactivado con su motivo.

**Abrir la carpeta al terminar [usuario]**
- Casilla "Abrir la carpeta al terminar", junto a la carpeta del lote. Activada por defecto; su estado se recuerda entre sesiones. **[valor por defecto: propuesta]**
- Al terminar el lote con al menos un archivo listo, se abre la carpeta del lote en el Explorador de Windows. Si todos fallaron o se canceló, no se abre.
- Botón "Abrir carpeta", siempre disponible, para abrirla a mano en cualquier momento.

**Regla para la futura traducción [usuario]:** todo lo que acaba en disco (nombres de carpeta, etiquetas `_2x`, `_60fps`) es independiente del idioma de la app y vive fuera de los textos traducibles.

## 6. Disposición según la forma de la ventana

La disposición la decide la relación de aspecto de la ventana (ancho ÷ alto del área útil), no sus píxeles ni el monitor. Cambia en vivo al redimensionar o al mover la ventana entre monitores. **[usuario]**

| Modo | Relación | Ejemplos |
|---|---|---|
| Vertical | menor de 1,25 | 1080×1920 maximizada (0,56) |
| Horizontal | de 1,25 a 2,1 | 1920×1080 (1,78), 16:10 (1,6) |
| Ultrapanorámico | 2,1 o más | 3440×1440 (2,39) |

Umbrales 1,25 y 2,1 **[propuesta]**. Para evitar parpadeo al arrastrar el borde, el modo solo cambia cuando la relación supera el umbral en un 5 %.

**Regla de tamaños [usuario]:** solo la vista previa crece con la ventana. Lo demás mantiene su tamaño.

**Horizontal**

```
+------------------------------------------------------------------+
| título                                          GPU · VSR · FRUC |
+-----------+------------------------------------+-----------------+
| cola      |                                    | ajustes         |
| 280 px    |   vista previa (ocupa el resto)    | 340 px          |
| fijo      |                                    | fijo            |
+-----------+------------------------------------+-----------------+
| [Procesar cola] [Cancelar]  carpeta   [progreso]  Archivo 2 de 4 |
+------------------------------------------------------------------+
```

- Cola: 280 px de ancho. Ajustes: 340 px. Vista previa: todo lo demás. **[anchos: propuesta]**
- Cola y ajustes se desplazan por dentro si su contenido no cabe de alto.

**Ultrapanorámico**

- Misma estructura y misma regla. Cambian dos anchos fijos: cola 340 px (el resumen de ajustes cabe en la misma línea que el nombre) y ajustes 620 px en dos columnas, sin desplazamiento. La vista previa ocupa el resto. **[propuesta]**

**Vertical**

```
+--------------------------------+
| título        GPU · VSR · FRUC |
+--------------------------------+
| cola: tira horizontal, 84 px   |
+--------------------------------+
|                                |
|  vista previa (ocupa el resto) |
|                                |
+--------------------------------+
| ajustes, dos columnas          |
| alto de su contenido           |
+--------------------------------+
| carpeta del lote               |
| [Procesar cola] [Cancelar] ▓▓▓ |
| Archivo 2 de 4 · quedan 03:10  |
+--------------------------------+
```

- Cola: tira de 84 px de alto que se desliza de lado. Ajustes: el alto de su contenido. Pie: fijo. Vista previa: el resto. **[usuario; medidas: propuesta]**
- La vista previa nunca baja de 220 px de alto. Si la ventana es tan baja que no cabe, los ajustes pasan a desplazarse por dentro. **[propuesta]**

**Tamaño mínimo de ventana:** 520 × 600. **[propuesta]**

**Mismo contenido en los tres modos.** Solo cambia la colocación; ningún control desaparece.

## 7. Cómo encaja en lo construido

- **Sin cambios:** `gpuenh.dll`, `GpuEnhancer.Engine`, consola, `IEnhancerService` salvo lo indicado.
- **`MainViewModel` actual** contiene la lógica de un archivo: opciones, tamaño, vista previa, validación. Esa lógica pasa a ser la de cada fila (`QueueItemViewModel`). Encima va un modelo de vista de cola (`QueueViewModel`) con la lista, la selección, la carpeta del lote, "Aplicar a todos", el recorrido lineal y el progreso del lote.
- **Servicio:** hace falta sugerir nombre dentro de una carpeta dada y resolver nombres únicos dentro del lote. La confirmación de reemplazo por archivo desaparece de la interfaz.
- **Ventana:** tres plantillas de disposición sobre los mismos controles; un selector de modo por relación de aspecto con histéresis, probado como lógica pura.
- **Ajuste recordado** (carpeta del lote): archivo de configuración del usuario en `%APPDATA%\GpuEnhancer\`. **[propuesta]**
- **Pruebas existentes:** las 51 del modelo de vista de un archivo se adaptan al de fila; el comportamiento que cubren no cambia, salvo la confirmación de reemplazo, que se elimina.
- **Autoprueba** (`--selftest`): se amplía para aceptar varios archivos y comprobar la estructura `Video` / `Img`.

## 8. Queda al constructor

- Nombres exactos de clases y reparto en archivos.
- Aspecto de la fila en cada modo (dentro de lo descrito).
- Formato del archivo de configuración.
- Miniaturas en las filas: no se piden; si se añaden, que no ralenticen el añadido de muchos archivos.

## 9. Cómo se comprobará

- Lógica de cola, adaptación de ajustes, nombres únicos y selector de modo: pruebas sin GPU.
- Lote real de imágenes y videos contra motor y GPU: autoprueba.
- Las tres disposiciones: capturas de la ventana a 1080×1920, 1920×1080 y 3440×1440 de proporción.
- Cierre y cancelación con cola en marcha: sin procesos ni archivos sueltos.
