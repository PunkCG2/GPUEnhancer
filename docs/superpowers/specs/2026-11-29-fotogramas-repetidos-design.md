# Fotogramas repetidos — diseño

Fecha: 2026-11-29. Pendiente anotado en `docs\m21-cierre.md` ("Quitar fotogramas repetidos antes de interpolar. Sirve también a Mejorar").

## Por qué

Hay videos que repiten fotogramas: material de menos fotogramas guardado en un archivo de más. `tests\media\ivaaaaaa.mp4` (30 fps) repite 2 de cada 7: `mpdecimate` conserva 379 de 531, con huecos entre fotogramas conservados que siguen el patrón `1 2 1 2 1`. El contenido real va a unos 21,4 fps.

Hoy el interpolador recibe la copia como si fuera un fotograma nuevo. Entre un fotograma y su copia no hay movimiento, así que los fotogramas generados son iguales: la imagen se para y luego salta. En la cámara lenta de Editar se ve como tirones (anotado en M21); en Mejorar a 60 o 120 fps pasa lo mismo.

## Objetivo

Donde la app ya genera fotogramas, las copias no cuentan como fotogramas reales: los fotogramas de ese hueco se generan entre el último fotograma real y el siguiente, en su instante correcto. Automático, sin ajuste nuevo.

Dónde se aplica (decisión del usuario: solo donde se generan fotogramas):

- Editar: los tramos lentos, por CPU (`minterpolate`) y por GPU (FRUC).
- Mejorar: fotogramas añadidos a 60 o 120 fps (FRUC), en todo el video.
- Las vistas previas también, porque usan el mismo motor: la vista previa muestra lo mismo que luego se exporta. Una vista previa que hoy interpola dentro de la app (1 carril) pasa a usar los procesos auxiliares; se mide cuánto tarda en arrancar.

## Fuera de alcance

- Las partes de Editar a velocidad normal y los videos de Mejorar sin fotogramas añadidos: conservan sus copias tal cual.
- Recolocar los fotogramas reales a su ritmo verdadero (enfoque C, abajo).
- Desentrelazado inverso de telecine (`decimate`, ciclo fijo de 5): no encaja con el patrón medido.
- Interfaz: ni casilla, ni aviso, ni texto nuevo en la app.

## Qué no debe pasar

- Que un video sin copias (`asign.mp4`) cambie de imagen. Con tramos por CPU los argumentos de ffmpeg sí cambian (lleva `mpdecimate` siempre; no hay una pasada previa para saber si hay copias); si `mpdecimate` no quita nada, los fotogramas son los de hoy. Sin tramos por CPU, los argumentos tampoco cambian. Un plano casi quieto que `mpdecimate` tome por copia da un fotograma generado entre dos casi iguales: se acepta.
- Que un plano fijo de varios segundos seguido de un corte se convierta en una transición lenta: por eso solo cuentan como copias, como mucho, **2 seguidas** (ver Detección).
- Que cambie el número de fotogramas de salida, la duración o la sincronía con el audio. Las copias se sustituyen por fotogramas generados: el número de fotogramas por tramo y por video es el mismo que hoy.
- Que Mejorar o Editar sean claramente más lentos con videos sin copias.

## Enfoques

- **A. Interpolar a través del hueco (elegido por el usuario).** Se detecta la copia, se salta, y los fotogramas del hueco se generan de una vez entre los dos fotogramas reales que lo rodean. Tiempos exactos, una sola pasada, todo sale de fotogramas reales. Coste: FRUC genera un fotograma por par e instancia, y cada instancia es un proceso aparte (un carril), así que un hueco más largo pide más carriles.
- **B. Reparar primero y luego interpolar.** Una primera etapa FRUC sustituye cada copia por un fotograma generado, y después corre el planificador de siempre. Menos carriles (5 a 4x), pero algunos fotogramas salen de fotogramas generados y los defectos se suman; el texto ya es el punto débil de FRUC. Descartado.
- **C. Recolocar al ritmo real.** Estimar el ritmo verdadero (21,4 fps aquí) y repartir los fotogramas reales de forma uniforme. Lo más fluido, pero falla con patrones irregulares y cambia las cuentas de fotogramas de las que dependen el audio y el ajuste de tramos. Descartado por riesgo.

## Diseño

### Detección

- Mismo criterio que `mpdecimate` con sus valores por defecto, para que CPU y GPU decidan igual: un fotograma es copia si, comparado con el **último fotograma conservado** (no con el anterior), ningún bloque de 8×8 de los planos Y, U y V (como hace `mpdecimate`) supera una diferencia de `64*12` y menos de un tercio de los bloques supera `64*5`.
- Como mucho 2 copias seguidas (`mpdecimate=max=2`): la tercera cuenta como real aunque sea igual. Un plano fijo largo queda como una serie de huecos cortos entre fotogramas iguales, que dan fotogramas iguales: sin transición.
- Se compara el fotograma decodificado, antes de escalar.
- Solo se detecta donde hay fotogramas que generar: dentro de los tramos FRUC de Editar, y en todo el video en Mejorar con 60 o 120 fps.

### CPU (`minterpolate`, Editar)

- En cada tramo por CPU, `mpdecimate=max=2` va justo antes de `minterpolate`. `minterpolate` trabaja con las marcas de tiempo, así que rellena el hueco en los instantes correctos. El `tpad` + `trim` que ya cierran el tramo a `Factor × longitud` fotogramas se mantienen.
- Los tramos de menos de `MinInterpolatedFrames` (hoy repiten fotogramas) no cambian.

### GPU (FRUC, Editar y Mejorar)

- La copia no se envía al interpolador: se llama a `Skip()`, que mantiene las marcas de tiempo, como hoy con los fotogramas fuera de los tramos.
- Al llegar el siguiente fotograma real, se piden de una vez todos los instantes del hueco: los de la salida cuyo `SourceIndex` cae entre el último fotograma real y este. Un fotograma de salida en la posición `k + fase` pasa a la fase `(k − a + fase) / g` entre el fotograma real `a` y el siguiente, con `g` el número de intervalos del hueco (1 a 3). La salida en la posición de la copia (fase 0) pasa a ser un fotograma generado.
- Se emite con hasta 2 fotogramas de retraso, porque hasta ver el siguiente fotograma real no se sabe si el hueco se ha cerrado.
- En los bordes de un tramo lento:
  - una copia en el primer fotograma del tramo se queda como está, porque su fotograma anterior no se envía al interpolador;
  - un hueco no pasa del final del tramo;
  - el último fotograma del video sigue como hoy: sus fotogramas extra son copias suyas.
- Un hueco que nunca se cierra (las copias llegan al final del video o del tramo) se trata como hoy: los fotogramas que faltan son copias del último real.

### Carriles

Los carriles por par crecen con el hueco: `g × (fases por intervalo + 1) − 1`. Con el límite de 2 copias (g = 3):

| Caso | Hoy | Con huecos |
|---|---|---|
| Tramo 2x, 30 → 60 | 1 | 5 |
| Tramo 4x, 30 → 120 | 3 | 11 |
| 24 → 60 (2 fases como mucho) | 2 | 8 |

- **Primero se mide** cuánto cuesta un carril (memoria de GPU, memoria del proceso, arranque) a 1080p y a 4K, en el equipo del usuario. Se mantiene el límite de 2 copias si el peor caso (4K, escalar primero, 4x, 11 carriles con la sesión de escalado abierta) termina sin quedarse sin memoria y el arranque añade como mucho 2 s. Si no, el límite baja a **1 copia** (g = 2: 3, 7 y 5 carriles). Es un solo valor para todos los tamaños, en FRUC y en CPU por igual, para que decidan lo mismo.
- Un trabajo de 1 carril hoy no necesita el proceso auxiliar (`Err_FrucHelperMissing`); con huecos sí. Se decide al medir: arrancar todos los carriles al principio, o los extra solo al encontrar el primer hueco, preparados con el último fotograma real.

### Resultado y consola

- `VideoResult` cuenta las copias sustituidas, aparte de `RepeatedFrames` (los fotogramas que FRUC repitió por baja confianza). El aviso de fluidez (más del 10 % repetidos) no cuenta las copias.
- La consola añade la cuenta a su línea de fotogramas interpolados. Texto en las tres tablas de `RtxEnhancer.Engine\Text` o en la tabla de la consola, según dónde está hoy esa línea.

## Comprobaciones

- Clips sintéticos con copias conocidas: generados con ffmpeg (`testsrc2` a 21,43 fps pasado a `fps=30`, y otro con copias sueltas e irregulares), en una carpeta temporal.
  - Dentro de los tramos lentos y en Mejorar a 60 y 120: ningún par de fotogramas de salida seguidos es igual.
  - Mismo número de fotogramas de salida y misma duración de video y audio que hoy, por CPU y por FRUC.
- `asign.mp4` y un clip sintético sin copias: argumentos de ffmpeg idénticos a los de hoy y fotogramas idénticos.
- Plano fijo de 3 s seguido de un corte: el corte sigue siendo un corte.
- El detector en C# y `mpdecimate` marcan las mismas copias en los clips sintéticos y en `ivaaaaaa.mp4`.
- Tiempo por fotograma del detector a 1080p y a 4K. Velocidad de Mejorar a 60 fps con y sin copias.
- Clips para que el usuario los mire: `ivaaaaaa.mp4` con un tramo 2x y otro 4x, por CPU y por FRUC, y en Mejorar a 60, antes y después.

## A decisión de quien lo construya

- Dónde va la comparación (en la etapa de lectura o en la de interpolación) y cómo viaja la marca de copia hasta el planificador. En CPU, porque el fotograma ya está en memoria; en GPU solo si se mide que es más rápido.
- Si con escalado, antes o después de interpolar, se salta también el escalado de las copias.
- El tamaño mínimo de tramo por CPU con el que `mpdecimate` todavía deja fotogramas suficientes a `minterpolate`.
- Cómo se reparte el cambio entre `SpeedSchedule`, `FrameSchedule` y `FfmpegPipePipeline`.
