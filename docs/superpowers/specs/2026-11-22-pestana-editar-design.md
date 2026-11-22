# Pestaña Editar — diseño

Fecha: 2026-11-22. Notas de partida: `docs\pendiente-pestana-editar.md`.

## Qué es y por qué

La pestaña Editar existe pero está vacía. Su uso es tomar **un video**, quedarse con la parte que interesa y convertir en cámara lenta uno o varios momentos de esa parte, usando los fotogramas generados (FRUC) que la app ya tiene. Recortar el encuadre a los aspectos más comunes completa el uso: sacar un clip listo para publicar. Exporta por su cuenta; no pasa nada a Mejorar.

## Objetivos

1. Abrir un video (botón o arrastrar), uno a la vez.
2. **Recortar un tramo** con marcas de inicio y fin. Al recortar, el editor pasa a trabajar sobre ese recorte: la línea de tiempo muestra solo el tramo recortado y se puede volver a recortar dentro de él. "Deshacer recorte" vuelve al tramo anterior.
3. **Cámara lenta:** hasta **3 tramos** dentro del recorte, cada uno a **2x o 4x**. El archivo sale entero, con los tramos lentos dentro: velocidad normal, frena, vuelve a normal.
4. **Audio del tramo lento elegible:** silencio o estirado conservando el tono. Una sola elección para todos los tramos.
5. **Recortar el encuadre** con presets de aspecto.
6. **Volumen general**, solo en Editar.
7. Exportar con códec, calidad y audio: los mismos controles que Mejorar, de una sola implementación.
8. Todo en GPU salvo donde se mida que la CPU es más rápida.

## Fuera de alcance

- Imágenes. Editar es solo para video: no acepta imágenes al arrastrar y el diálogo de abrir solo muestra videos compatibles.
- Sacar varios clips de un mismo video, unir clips, quitar trozos del medio.
- Girar.
- Escalado, fotogramas añadidos (60/120 fps) y HDR: son de Mejorar.
- Ver la cámara lenta antes de exportar.
- Corte sin recodificar (copia de flujo). Se puede añadir después como "exportación rápida" cuando no hay lenta, encuadre ni volumen.
- Guardar la edición entre sesiones de la app.

## Qué no debe pasar

- Que Mejorar cambie en nada al sacar los controles de exportación a una pieza compartida: mismas reglas, mismos argumentos de ffmpeg, mismos bytes.
- Que un trabajo de video sin edición (sin encuadre, sin tramos lentos, volumen 100) dé argumentos distintos a los de hoy.
- Que el audio se desfase respecto a la imagen después de un tramo lento.
- Chasquidos o saltos en las uniones entre tramo normal y tramo lento.
- Recodificar dos veces: recortar no genera archivos; solo exportar procesa.

## Enfoques

- **A. Una pasada con velocidad variable (elegido).** Un planificador de fotogramas nuevo, hermano de `FrameSchedule`, que en los tramos lentos genera 2 o 4 fotogramas por fotograma fuente y en el resto uno solo, todo a la tasa original. Encuadre como filtro en el decodificador; audio con un grafo de filtros en el codificador. Una codificación, cortes exactos, sin temporales, reutiliza los carriles FRUC tal cual. Coste: el trabajo está en el motor.
- B. Exportar cada tramo aparte con el pipeline actual y unirlos con copia de flujo. Hasta 7 arranques de ffmpeg y FRUC, riesgo de chasquidos (relleno de AAC) y de saltos en las uniones. Más frágil.
- Descartado: interpolar a 60/120 y ralentizar con `setpts`; codifica dos veces.

## Diseño

### Interfaz

```
+----------------------------------------------------------------+
| [Abrir video]   clip.mp4 · 1920x1080 · 29,97 fps · 02:14       |
|                                                                |
|            +----------------------------+                      |
|            |   fotograma en el cursor   |  ← rectángulo del    |
|            |   [====== encuadre ======] |    encuadre encima   |
|            +----------------------------+                      |
|  [▶]  00:18,40                                                  |
|  |-----[====|lenta 2x|=====|lenta 4x|=====]-------|  ← línea   |
|      inicio                             fin                    |
|  [Marcar inicio] [Marcar fin] [Recortar] [Deshacer recorte]    |
|  [Añadir tramo lento]  tramos: 1) 00:18–00:20 2x [x]           |
|  Audio en lento: (•) Silencio ( ) Estirado                     |
|  Encuadre: Original | Libre | 16:9 | 9:16 | 1:1 | 4:3 | 4:5 | 21:9 |
|  Volumen ────●──── 100 %                                        |
|  [controles de exportación compartidos]       [Exportar]       |
+----------------------------------------------------------------+
```

- **Abrir:** botón "Abrir video" con el diálogo filtrado a las extensiones de video compatibles, y arrastrar sobre la ventana mientras Editar está activa. Arrastrar imágenes no se acepta (el cursor lo indica). Varios archivos a la vez: no se acepta, con aviso "Editar abre un video a la vez". Si ya hay un video con cambios, pide confirmación antes de reemplazarlo.
- **Imagen y reproducción** (decisión del diseño): el cuadro muestra el fotograma en el cursor, sacado con `VideoFrameExtractor`, que lee cualquier formato que el motor lee y con los mismos filtros (desentrelazado, píxeles cuadrados). El botón ▶ reproduce el original con el reproductor de Windows que ya usa `CompareView`, con sonido al volumen elegido; si Windows no puede reproducir el archivo, el botón se deshabilita con su motivo y la imagen por cursor sigue funcionando. La reproducción no muestra la cámara lenta.
- **Línea de tiempo:** abarca el recorte actual (al abrir, el video entero). Marcas de inicio y fin arrastrables; botones para ponerlas en el cursor. Los tramos lentos se ven como bandas con su factor.
- **Recortar:** con inicio y fin puestos, "Recortar" hace que el recorte actual sea ese tramo. Una pila de recortes: "Deshacer recorte" vuelve al anterior, hasta el video entero. No se procesa nada.
- **Tramos lentos:** "Añadir tramo lento" crea uno entre las marcas de inicio y fin actuales (o un tramo corto en el cursor si no hay marcas, decisión del constructor). Cada tramo tiene su factor 2x / 4x y se puede quitar. Máximo 3; no se solapan. Se guardan en tiempos del archivo original: un recorte posterior que los deja fuera los oculta y los recorta al exportar; deshacer el recorte los devuelve.
- **Encuadre:** "Original" (sin recorte de encuadre, inicial), "Libre" y los presets 16:9, 9:16, 1:1, 4:3, 4:5, 21:9. El preset fija la proporción; el rectángulo se mueve y se escala sobre la imagen con la proporción bloqueada. Al elegir un preset, el rectángulo inicial es el mayor que cabe, centrado. Medidas pares, en píxeles del tamaño mostrado (después de píxeles cuadrados).
- **Volumen:** 0 a 200 %, paso 10, inicial 100.
- **Exportación:** los controles compartidos (códec, calidad, audio Original / AAC / sin audio y su tasa de bits). Con tramos lentos o volumen distinto de 100, "Original" no puede copiar el audio: se codifica a AAC a 192 kbps y se dice junto al control. "Sin audio" desactiva el volumen y la elección del audio en lento.
- **Nombre de salida:** junto al original con el sufijo `_edit` (por ejemplo `clip_edit.mp4`), con las mismas reglas de nombre ocupado y sobrescritura que Mejorar.
- **Progreso:** barra, fotogramas por segundo y botón Cancelar en la pestaña. Cancelar no deja procesos ni archivos.
- **Con la cola de Mejorar procesando** (decisión del diseño): Exportar en Editar se deshabilita con su motivo, y la cola de Mejorar no empieza un elemento nuevo mientras Editar exporta. Una sola GPU y FRUC con varios procesos: dos trabajos a la vez se estorban.

### Pieza compartida de exportación

- Los controles de exportación de video salen de `SettingsPanel` y `QueueItemViewModel` a una pieza propia (modelo de vista y control) con sus reglas (códec por tamaño, AV1 solo si está disponible, tasa de bits solo con AAC). Mejorar la usa por fila; Editar tiene la suya. Comportamiento de Mejorar idéntico al de hoy, comprobado por sus pruebas existentes.
- Lo de imagen (formato, calidad de imagen) no entra en Editar.

### Motor

- `VideoJob` gana tres campos opcionales; con sus valores por defecto nada cambia:
  - **Encuadre:** rectángulo en píxeles del tamaño mostrado. Entra en el decodificador como `crop` después del filtro de píxeles cuadrados y antes del redondeo a pares.
  - **Tramos lentos:** lista de hasta 3 `(inicio, fin, factor)` en tiempo del archivo, factor 2 o 4, sin solapes, dentro de `Start`/`Duration`. Se ajustan al fotograma fuente más cercano.
  - **Audio:** volumen (0 a 200 %) y modo del audio en lento (silencio / estirado).
- **Planificador de velocidad variable:** misma forma de salida que `FrameSchedule` (`OutputFrame` con `SourceIndex` y `Phase`). En un fotograma fuente de un tramo a factor f: f fotogramas con fases 0, 1/f, …; fuera de tramos: uno con fase 0. Tasa de salida = tasa de la fuente. Carriles: 1 si solo hay 2x, 3 si hay algún 4x (el caso de 4x ya existe hoy de 30 a 120 fps). El pipeline usa este planificador o `FrameSchedule`, nunca los dos; tramos lentos y `TargetFps` juntos se rechazan.
- **Audio:** con tramos lentos o volumen distinto de 100, el codificador recibe un grafo de filtros: cada tramo normal y lento se recorta (`atrim`, `asetpts`); en lento, estirado con `atempo` (2x: `atempo=0.5`; 4x: `atempo=0.5,atempo=0.5`) o silencio de la duración estirada; se unen con `concat` y al final `volume`. Se codifica a AAC. La duración de cada trozo de audio sale del número de fotogramas de su trozo de video, para que no haya deriva.
- **Validación** en el motor: tramos solapados, fuera del segmento, más de 3, factor distinto de 2 y 4, encuadre fuera de la imagen o menor que el mínimo del códec, volumen fuera de rango.

### Consola

- `--crop x,y,w,h`, `--slow inicio-fin:factor` (hasta 3 veces), `--slow-audio silence|stretch`, `--volume N`. Se combinan con `--start` y `--duration`.

### Prueba automática de la app

- Un caso de Editar en la prueba automática que ya existe: recorte, un tramo 2x, encuadre 9:16 y volumen 50 sobre un clip corto.

## Cambios tras escuchar y ver los clips de prueba (2026-11-22)

- **Fotogramas generados con texto.** FRUC deforma el texto. No es un fallo de la cámara lenta: los fotogramas del tramo a 4x coinciden con los de pasar a 120 fps en Mejorar (PSNR de unos 49 dB, la diferencia es ruido de codificación). A 120 fps el defecto apenas se ve; en cámara lenta cada fotograma generado dura 4 veces más. La interpolación `minterpolate` de ffmpeg (modo `mci`) trata mejor el texto, y FRUC da más calidad cuando no lo hay. Por eso cada tramo lento elige cómo se generan sus fotogramas:
  - **CPU (ffmpeg mci):** inicial. Al verlo en un video sin fotogramas repetidos (`asign.mp4`), el usuario lo eligió como el mejor. Es lento.
  - **GPU (FRUC):** rápido. Medido a 1080p: unos 3,6 fps a 2x y 2,6 fps a 4x, así que un tramo de 2 s a 4x tarda cerca de 1,5 min. Junto a la opción de CPU se avisa de que es más lenta.
- **Tirones en videos con fotogramas repetidos:** `ivaaaaaa.mp4` repite uno de cada 3 o 4 fotogramas (material a unos 24 fps en un archivo de 30), y la cámara lenta se ve a saltos. Queda fuera de este hito: quitar los repetidos antes de interpolar es una mejora aparte, que también sirve a Mejorar.
  Se elige por calidad y no por velocidad, por decisión del usuario.
- **Audio del tramo lento: tres modos.** `atempo` sonaba mal y se quita.
  - **Silencio:** inicial.
  - **Grave:** el audio se ralentiza y el tono baja, como una cinta lenta (una octava a 2x, dos a 4x).
  - **Estirado:** se conserva el tono, con `rubberband` en ajustes de calidad. Viene en el ffmpeg "essentials" que descarga la app.
  El usuario oyó las versiones normal y de calidad de `rubberband` y las dos le parecieron bien. Se usa la de calidad.
- **Motor:** con algún tramo en CPU, el decodificador corta el video en trozos, interpola los de CPU con `minterpolate` y los une. Así entrega esos tramos ya alargados. El planificador cuenta esos fotogramas como normales; FRUC solo trabaja en los tramos de GPU. Probado a mano: 12 s a 30 fps con un tramo de 1 s a 4x en CPU dan exactamente 450 fotogramas en una pasada.

## Riesgo principal y orden

El audio con tramos lentos (duraciones exactas, uniones sin chasquido) es lo menos probado. Orden:

1. Motor: planificador y audio, por consola, comprobado con `ffprobe` y escuchando las uniones (el usuario oye un clip de prueba con silencio y otro estirado).
2. Encuadre y volumen en el motor.
3. Pieza compartida de exportación, con Mejorar sin cambios.
4. Pestaña Editar.

## Comprobaciones

- Trabajo sin edición: mismos argumentos de ffmpeg que hoy.
- Planificador: número de fotogramas = normales + f × lentos; fases correctas; carriles 1 o 3.
- Archivo con un tramo 2x de 2 s en un clip de 10 s: dura 12 s; video y audio con la misma duración (diferencia menor que un fotograma); sin desfase al final.
- 4x y tres tramos en un mismo archivo.
- Estirado y silencio: duración correcta de cada trozo.
- Encuadre: tamaño de salida igual al rectángulo (par); con fuente anamórfica y entrelazada.
- Volumen 0, 50, 200.
- Cancelar durante un tramo 4x no deja procesos ni archivos.
- Mejorar: todas sus pruebas pasan sin cambios.
- Velocidad: tramo 4x a 1080p frente a la conversión de 30 a 120 de hoy (debería ser parecida).

## Sin comprobar todavía

- Cómo se ve la cámara lenta 4x en movimientos rápidos: lo mira el usuario con clips reales.
- Si `atempo` a 4x suena aceptable: lo oye el usuario; si no, puede quedar solo silencio para 4x.

## A decisión de quien lo construya

- Nombres internos, del planificador y de los campos nuevos de `VideoJob`.
- Dibujo de la línea de tiempo y del rectángulo de encuadre (controles propios en WPF).
- Duración mínima de un tramo lento y comportamiento de "Añadir tramo lento" sin marcas.
- Cómo se generan los silencios (`anullsrc` o `volume=0` sobre el trozo estirado).
- Textos de la interfaz en los tres idiomas, siguiendo los existentes.
