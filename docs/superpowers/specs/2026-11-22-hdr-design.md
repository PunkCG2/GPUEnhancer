# Conversión a HDR — diseño

Fecha: 2026-11-22. Último proyecto de la pestaña Mejorar. Prueba previa: `docs\hdr-conclusiones.md`.

## Qué es y por qué

Tomar video normal (SDR) y sacar video HDR10 con RTX Video HDR (TrueHDR), la misma función que usan los reproductores con tarjetas RTX. Es la única función nueva de GPU que quedaba en la lista y la que más distingue a la app. El usuario tiene monitor HDR y verá los resultados ahí; el modelo no puede ver HDR.

La prueba demostró que la biblioteca funciona fuera de un reproductor, que convive con VSR en el mismo proceso y que el archivo resultante es HDR10 válido.

## Objetivos

1. Una opción **HDR** en los videos de la pestaña Mejorar, combinable con cualquier método (RTX VSR, Generativo, Mixto), con cualquier escala (también sin escalar) y con fotogramas añadidos.
2. Cuatro ajustes cuando HDR está activo: contraste, saturación, gris medio y brillo máximo de pantalla.
3. Salida HDR10: 10 bits, primarios BT.2020, curva PQ, en HEVC o AV1.
4. Todo el camino nuevo en GPU, salvo donde se mida que la CPU es más rápida.

## Fuera de alcance

- Imágenes en HDR.
- Fuentes que ya son HDR: la app las sigue rechazando.
- Dolby Vision, HDR10+ y HLG.
- Mostrar HDR dentro de la app.

## Qué no debe pasar

- Que un video sin HDR cambie en nada: mismos argumentos, mismos bytes, misma velocidad.
- Que se ofrezca HDR donde no puede funcionar (sin la biblioteca, sin soporte del driver, con H.264).
- Que el archivo se vea lavado o con colores falsos en un reproductor HDR por marcas mal escritas.

## Enfoques

**Dónde entra HDR en la cadena**

- **A. Etapa propia al final (elegido).** El fotograma ya escalado y con sus fotogramas añadidos, todavía en SDR, pasa por una etapa nueva que lo convierte a HDR. Sirve igual para los tres métodos y para cualquier combinación, y no toca lo que ya existe. Coste: una subida y una bajada más por fotograma.
- B. VSR y HDR en la misma llamada. Ahorra esa subida y bajada, pero solo vale con RTX VSR y sin fotogramas añadidos después; con Generativo y Mixto haría falta A de todos modos. Queda como optimización posterior si la medición lo pide.

**Cómo llega el fotograma de 10 bits al codificador**

- **A. El núcleo entrega P010 (elegido).** La conversión de RGB de 10 bits a YUV se hace en la GPU, dentro del núcleo, y por la tubería viaja lo mínimo (3 bytes por píxel). El codificador lo recibe tal cual, como hoy recibe NV12.
- B. El núcleo entrega RGB de 10 bits y convierte ffmpeg. Fue lo de la prueba: conversión en CPU y 4 bytes por píxel.

## Diseño

### Interfaz

- En los ajustes de un video, una casilla **HDR**. Al marcarla aparecen cuatro deslizadores:

| Ajuste | Rango | Paso | Inicial |
|---|---|---|---|
| Contraste | 0 a 200 | 10 | 100 |
| Saturación | 0 a 200 | 10 | 100 |
| Gris medio | 10 a 100 | 10 | 50 |
| Brillo máximo (nits) | 400 a 2000 | 100 | 1000 |

- Texto de ayuda del brillo máximo: el de la pantalla donde se va a ver.
- Con HDR, el códec H.264 queda deshabilitado con su motivo (no admite 10 bits); una fila en H.264 pasa a HEVC.
- HDR cuenta como trabajo: una fila a 1x sin limpiar y con los fotogramas originales es válida si tiene HDR.
- HDR se deshabilita con su motivo cuando la biblioteca falta o el driver no la admite.
- **Vista previa:** se queda en SDR, sin aplicar HDR, y lo dice junto a la casilla ("La vista previa no muestra HDR"). Cambiar HDR o sus ajustes no invalida la vista previa.
- Las imágenes no muestran la opción.
- "Aplicar a todos los videos" copia HDR y sus cuatro ajustes; donde HDR no se puede, se desmarca y cuenta como adaptación.
- El nombre de salida añade `_hdr` (por ejemplo `clip_2x_hdr.mp4`).

### Núcleo nativo

- Un objeto nuevo de conversión a HDR, junto a los de VSR y FRUC: recibe un fotograma NV12 de 8 bits y entrega un fotograma P010 del mismo tamaño. Por dentro: NV12 a RGBA en GPU (lo que ya hace el núcleo), TrueHDR, y RGB de 10 bits a P010 en GPU.
- Los cuatro ajustes se pueden cambiar sin recrear el objeto.
- Las capacidades del núcleo informan de si TrueHDR está disponible y, si no, del driver mínimo.
- `nvngx_truehdr.dll` viaja con el núcleo. Si falta, HDR no está disponible y el resto funciona.

### Motor

- La tubería de video gana una etapa final, con su propia tarea, entre el último paso SDR y el codificador. Sin HDR, la etapa no existe y nada cambia.
- Con HDR, el codificador recibe `p010le`, codifica en perfil de 10 bits y marca el flujo: primarios `bt2020`, curva `smpte2084`, matriz `bt2020nc`, rango limitado.
- El trabajo de video lleva HDR (sí o no) y sus cuatro ajustes; el motor rechaza valores fuera de rango y HDR con H.264.

### Consola

- `--hdr`, y con él `--hdr-contrast`, `--hdr-saturation`, `--hdr-middle-gray`, `--hdr-max-nits`.

### Paquete

- Un archivo más, `nvngx_truehdr.dll` (4 MB), listado en las licencias junto al de VSR.

## Riesgo principal y orden

La conversión de RGB de 10 bits a P010 en la GPU no está probada. Se construye y se comprueba primero, sola, antes de tocar la tubería. Si el convertidor de video de Direct3D no la hace bien, se usa un sombreador propio; como último recurso, la conversión en CPU de la prueba.

## Comprobaciones

- Un video sin HDR da los mismos argumentos de ffmpeg que antes.
- Un video con HDR: `ffprobe` dice 10 bits, `bt2020`, `smpte2084`, `bt2020nc`; mismo número de fotogramas que sin HDR.
- La conversión del núcleo frente a la de referencia en CPU: misma imagen dentro de un margen pequeño, en gris, colores primarios y una imagen real.
- Blanco SDR puro no supera el brillo máximo pedido; negro sigue siendo negro.
- HDR con cada método, con 60 fps y sin escalar.
- Cancelar un video HDR no deja procesos ni archivos.
- Velocidad con y sin HDR: VSR 2x a 1440p y a 4K, generativo 2x, y HDR solo a 1080p.
- HDR deshabilitado con su motivo sin la biblioteca.

## Sin comprobar todavía

- El aspecto en una pantalla HDR y el efecto real de cada ajuste: lo mira el usuario cuando esté hecho. Los rangos e iniciales de los deslizadores pueden cambiar después de verlo.
- Datos de masterización HDR10 (brillo máximo del contenido): el archivo no los llevará en esta versión. La mayoría de reproductores no los exige; se revisa si alguno se queja.
- TrueHDR en GPU anteriores a la serie 40 o con drivers viejos.

## A decisión de quien lo construya

- Nombres internos y de la interfaz del núcleo.
- Tamaño de las colas de la etapa nueva.
- Cómo se marca AV1 de 10 bits en ffmpeg.
