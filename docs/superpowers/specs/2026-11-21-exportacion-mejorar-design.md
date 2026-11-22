# Exportación en la pestaña Mejorar — diseño

Fecha: 2026-11-21. Primer proyecto de la reorganización en dos pestañas (Mejorar y Editar).

## Contexto

La app pasa a tener dos pestañas que no se comunican entre sí:

- **Mejorar:** lo que existe hoy (cola de varios archivos, escalado, fotogramas), más controles de exportación, generativo por baldosas, limpieza de video viejo y HDR.
- **Editar:** un archivo a la vez; recortar y cámara lenta. Exporta por su cuenta.

Las dos usan la misma implementación de exportación; cada una muestra sus propios controles. Este documento cubre solo los controles de exportación en Mejorar. Baldosas, limpieza, HDR y la pestaña Editar tienen su propio diseño después.

## Por qué

La salida de hoy es correcta y está optimizada; no se corrige nada. Se añade control sobre calidad, códec y audio, que hoy son fijos (`-preset p5 -cq 20`, HEVC o H.264, audio copiado o AAC a 192k).

## Objetivos

1. **Calidad de video:** deslizador de 10 a 100 en pasos de 10.
2. **AV1** como tercer códec.
3. **WebP sin pérdida.**
4. **Audio:** Original, AAC con tasa elegible, o sin audio.
5. El deslizador de imagen pasa a llamarse "Calidad" y a moverse en pasos de 10.
6. **Barra de pestañas** Mejorar / Editar, con Editar vacía, para ver la ventana como va a quedar.

## Fuera de alcance

- Velocidad de codificación (preset), 10 bits, metadatos de imagen: descartados por el usuario.
- Volumen: solo en Editar.
- El contenido de la pestaña Editar.

## Qué no debe pasar

- Que la salida por defecto cambie: con los valores iniciales, un video sale con los mismos argumentos de ffmpeg que hoy.
- Que se ofrezca una opción que luego falla (AV1 en una GPU que no lo codifica).
- Que algún control nuevo haga el proceso más lento por defecto.

## Enfoques

**Equivalencia de calidad entre códecs**

- **A. Tabla medida (elegido).** Para cada paso del deslizador, un valor de `-cq` por códec, sacado de medir la calidad objetiva (SSIM o VMAF con ffmpeg) sobre varios clips. El mismo número da calidad parecida en H.264, HEVC y AV1.
- B. El mismo `-cq` para los tres. Sin medición, pero el mismo número daría calidades distintas según el códec, y AV1 usa otra escala.
- C. Tasa de bits fija en vez de calidad. Tamaño predecible, pero calidad desigual según el contenido; no es lo pedido.

**Saber si la GPU codifica AV1**

- **A. Codificación de prueba (elegido).** Una vez por arranque, en segundo plano, se codifica un fotograma con `av1_nvenc`. Si falla, AV1 no aparece. Cuesta un arranque de ffmpeg y no retrasa la ventana.
- B. Lista de modelos de GPU. Sin coste, pero hay que mantenerla y falla con modelos nuevos.

## Diseño

### Pestañas

- Dos pestañas en la cabecera, a la izquierda: **Mejorar** (seleccionada al abrir) y **Editar**.
- Mejorar muestra lo de hoy sin cambios: botones de la cola, cola, vista previa, ajustes y pie.
- Editar oculta todo eso y muestra un panel vacío con un texto ("Aquí irá el editor"). El equipo detectado, el idioma y los avisos de arranque siguen en la cabecera en las dos.
- Cambiar de pestaña no detiene ni altera la cola: lo que se procesa en Mejorar sigue, y al volver todo está como se dejó (decisión mía).
- En Editar, soltar archivos sobre la ventana no hace nada por ahora.
- La barra funciona en las tres disposiciones (apaisada, ultrapanorámica y vertical).

### Calidad de video

- Deslizador "Calidad", valores 10, 20, …, 100. Visible en videos.
- Valor inicial: 80. Con 80, H.264 y HEVC usan `-cq 20`, lo de hoy.
- El resto de la tabla sale de la medición (enfoque A) y se guarda en el motor como constantes, con el informe de la medición en `docs`. Requisito: la calidad medida sube de forma estricta con cada paso, y 100 no llega a sin pérdida.
- El resto de argumentos del codificador no cambia (`-preset p5 -rc vbr -b:v 0 -pix_fmt nv12`).

### AV1

- Tercera opción del selector de códec, tras HEVC (por defecto) y H.264. Sale en MP4 como los otros.
- Aparece solo si el ffmpeg en uso lista `av1_nvenc` y la codificación de prueba funciona. Que falte `av1_nvenc` no invalida el ffmpeg ni provoca una descarga.
- Mientras la prueba no termina, la opción no está. Si una fila tenía AV1 y deja de estar disponible, vuelve a HEVC.
- Texto de ayuda: archivos más pequeños; algunos reproductores y televisores antiguos no lo abren.

### Imágenes

- "Compresión" pasa a llamarse "Calidad". Pasos de 10, valores 10 a 100. Valor inicial 90 (hoy 92): única salida por defecto que cambia, y poco (decisión mía, consecuencia de los pasos de 10).
- Casilla "Sin pérdida", visible solo cuando el formato efectivo es WebP. Marcada: oculta el deslizador y escribe con `-lossless 1`. Conserva la transparencia como hoy.

### Audio

- Selector en videos con audio: **Original** (por defecto), **AAC**, **Sin audio**.
- Original: lo de hoy. Se copia si el formato cabe en MP4; si no, AAC a 192k.
- AAC: siempre recodifica. Deslizador de tasa con los valores 96, 128, 160, 192, 256 y 320 kbps; inicial 192.
- Sin audio: `-an`.
- En videos sin audio el selector no aparece.

### Reglas comunes

- Ninguna de estas opciones cambia la vista previa (como hoy el códec y el formato).
- Se copian entre filas con las mismas reglas que el códec y el formato actuales.
- La consola recibe las mismas opciones, para medir y para las pruebas: calidad de video, `av1`, sin pérdida, modo y tasa de audio.
- Textos en español, inglés y portugués.

## Comprobaciones

- Pestañas: en Editar no se ve ningún panel de Mejorar; al volver, la selección, las opciones y el progreso de la cola son los mismos; una fila en proceso termina aunque se esté en Editar.

- Con los valores iniciales, los argumentos de ffmpeg de un video son idénticos a los de hoy.
- Cada paso de calidad da un archivo de calidad medida mayor que el anterior, en los tres códecs.
- AV1: el archivo se abre y ffprobe lo reconoce como `av1`; la opción no aparece cuando la prueba falla.
- WebP sin pérdida: la imagen decodificada es idéntica a la de entrada al codificador, con y sin transparencia.
- Audio: Original copia cuando hoy copia; AAC recodifica a la tasa pedida; Sin audio deja el archivo sin pista.
- Velocidad: AV1 y los extremos de calidad medidos frente a HEVC a 80, en VSR 2x y en generativo.

## Sin comprobar todavía

- Que el ffmpeg 9.1 "essentials" que descarga la app liste `av1_nvenc` (el 9.0.2 completo de este equipo sí, y codifica).
- Velocidad de `av1_nvenc` frente a `hevc_nvenc` a 4K.

## A decisión de quien lo construya

- Nombres internos y de las opciones de consola.
- Qué métrica (SSIM o VMAF) y qué clips usa la medición, mientras se documente.
- Dónde vive la codificación de prueba y cómo se guarda su resultado durante la sesión.
