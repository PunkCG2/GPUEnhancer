# Escalado generativo opcional — diseño

Fecha: 2026-11-21. Estado: pendiente de aprobación.
Base: `docs/sr-generativo-conclusiones.md` (prueba de riesgo, dos rondas).

## Qué se quiere y por qué

VSR da poco más que nitidez en parte del material del usuario. La prueba mostró que un modelo generativo ligero (`realesr-general-x4v3`) limpia y redefine bordes mucho mejor, a cambio de alisar textura y de ir más lento. Se quiere ofrecerlo como **método alternativo opcional**, para imágenes y para video, con un aviso visible de su impacto. VSR sigue siendo el método por defecto.

## Decisiones del usuario

- Integrarlo para imágenes y video.
- Selector opcional, con un icono de aviso que indique el impacto.
- Modelo: `realesr-general-x4v3` en ONNX, de Qualcomm AI Hub. Motor: ONNX Runtime con DirectML, de NuGet (Microsoft).

## Alternativas consideradas

| Alternativa | Por qué no |
|---|---|
| Sustituir VSR | VSR es entre 7 y 30 veces más rápido y conserva la textura. Deben convivir. |
| Solo imágenes | Descartado por el usuario; la segunda ronda mostró video viable hasta 640×360 de entrada. |
| Programa externo por archivo (ncnn-vulkan) | Obliga a escribir cada fotograma a disco. Lento y otra dependencia. |
| Modelos de tiempo real (XLSR, QuickSRNet) | No son generativos; lo esperable es un resultado como el de VSR. |
| Dentro del motor, detrás de la interfaz que ya usa VSR (elegida) | El resto del motor (tuberías, FRUC, vista previa, cola) no cambia. |

## Diseño

### Motor

- La interfaz `IVsr` ya describe lo que hace falta: un fotograma de entrada de un tamaño, un fotograma de salida de otro, en NV12 o RGBA. Se añade una segunda implementación, `GenerativeUpscaler`, y los trabajos llevan un campo nuevo `Method` (`Vsr` por defecto, `Generative`).
- `ImageProcessor` y `FfmpegPipePipeline` piden el escalador a una pequeña fábrica según `Method`. Nada más cambia en ellos.
- `GenerativeUpscaler` hace, por fotograma: convertir a RGB en coma flotante, una pasada del modelo con el fotograma entero (siempre 4x), reducir al tamaño pedido y convertir de vuelta. Las conversiones y la reducción son código propio en C#.
- **Reducción:** el modelo solo sabe 4x. Para 1x, 1,5x, 2x, 3x o tamaño exacto se calcula 4x y se reduce con un filtro de área (promedio ponderado de los píxeles cubiertos). Cuesta lo mismo que 4x.
- **Calidad** (los cuatro niveles de VSR) no aplica al método generativo: el modelo tiene un único comportamiento.
- **Canal alfa** de las imágenes: se conserva como hoy (se escala aparte); no pasa por el modelo.
- **Sesión del núcleo sin NGX:** un trabajo generativo no usa VSR, así que el núcleo se crea sin NGX (26 ms en vez de 2,5 s), como ya se hace en los trabajos sin escalado.

### Disponibilidad y límites

- Disponible cuando existen los archivos del modelo junto a la app (`models\realesr-general-x4v3.onnx` y `.data`) y DirectML puede abrirlo. Si falta algo, la opción aparece deshabilitada con el motivo, igual que FRUC.
- **Límite de entrada:** el 4x intermedio no puede pasar de 8192 píxeles por lado. Eso deja fuera entradas de más de 2048 píxeles por lado (por ejemplo, 4K). En ese caso la opción se deshabilita para esa fila con su motivo.
- "Limpiar imagen" (1x sin limpiar) sigue significando "no escalar": no usa ningún método.

### Empaquetado

- El paquete `Microsoft.ML.OnnxRuntime.DirectML` entra en el proyecto del motor. La app copia `onnxruntime.dll`, `onnxruntime_providers_shared.dll` y `DirectML.dll`. No se copian `DirectML.Debug.dll` ni los `.pdb` y `.lib`.
- La carpeta `worker\` (auxiliar de FRUC) no lleva nada de esto: no escala.
- El modelo se copia desde `third_party\realesrgan_model\` a `models\` al compilar. `third_party` sigue fuera de git: quien compile sin el modelo obtiene la app sin la opción generativa, no un error.
- Aumento medido en la prueba: unos 17 MB de bibliotecas sin las de depuración, más 5 MB del modelo.

### Consola

- `rtxenh image` y `rtxenh video` aceptan `--method vsr|generative` (por defecto `vsr`). Sirve para pruebas y para automatizar.
- `rtxenh info` informa de si el método generativo está disponible.

### Interfaz

- En el panel de ajustes, sobre "Escala": **Método**, con dos opciones tipo botón: `RTX VSR` y `Generativo`.
- Al elegir `Generativo` aparece un **icono de aviso** junto al selector. Su tooltip dice el impacto: más lento que VSR; alisa texturas finas y puede cambiar detalles; en video va mejor con entradas pequeñas. Texto en los tres idiomas.
- Con `Generativo`, "Calidad" se deshabilita (no aplica).
- El resumen de la fila en la cola lo indica (por ejemplo "2x · Generativo").
- "Aplicar a todos" copia también el método.
- El nombre de salida sugerido no cambia.

## Fuera de alcance

- Otros modelos y un selector de modelos.
- Media precisión, datos residentes en la GPU, CUDA o TensorRT. Son optimizaciones posteriores.
- Corrección de parpadeo entre fotogramas.
- Revisión legal de las licencias del modelo y de ONNX Runtime; se listarán en `LICENCIAS.txt` cuando se haga la distribución portable.

## Riesgos conocidos

- **Parpadeo en video:** el modelo trabaja fotograma a fotograma. Solo se ha juzgado a ojo sobre un clip.
- **Memoria de GPU con entradas grandes:** 1080p de entrada funciona en la prueba (16 GB). No se ha medido en tarjetas con menos memoria. Un fallo por memoria debe dar un mensaje claro, no un cierre.
- **VSR y DirectML en el mismo proceso:** la prueba los usó en procesos distintos. Hay que comprobar que conviven en la app (ya hubo un conflicto de NGX con otro componente).
- **Velocidad de las conversiones en C#:** en la prueba, 21 ms de los 52 ms por fotograma eran conversión sin optimizar.

## Comprobación

- Pruebas del motor: tamaños de salida para cada escala, conservación de alfa, igualdad con la salida de la prueba de riesgo en una imagen de referencia (margen pequeño), modelo ausente da "no disponible".
- Pruebas de consola y de app con GPU real: una imagen y un video corto por cada método.
- En la app: selector, aviso, calidad deshabilitada, vista previa con el método generativo, y un trabajo de VSR seguido de uno generativo en la misma sesión.
- Medir: imagen 656×519 y video 640×360 con ambos métodos, de punta a punta.
