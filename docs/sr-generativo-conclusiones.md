# Prueba de riesgo: modelo generativo ligero frente a VSR

Fecha: 2026-11-21. Equipo: RTX 5070 Ti 16 GB, driver 621.14.
Código: `spikes/sr_onnx/`. Resultados: `spikes/out/sr/` (fuera de git).

## Pregunta

VSR da poco más que nitidez en parte del material. ¿Un modelo generativo ligero mejora el resultado, y a qué coste?

## Qué se probó

- **Modelo:** `realesr-general-x4v3` (Real-ESRGAN, variante compacta SRVGGNetCompact). 1,2 millones de parámetros, 4,8 MB de pesos. Escala fija 4x.
- **Origen del modelo:** conversión a ONNX de Qualcomm AI Hub (`real_esrgan_general_x4v3-onnx-float.zip`, v0.67.0, 4 541 448 bytes, SHA-256 `4f3619c8…73033b`), enlazada desde el repositorio de Qualcomm en Hugging Face. Contiene solo datos: grafo, pesos y metadatos. Está en `third_party/realesrgan_model/`, fuera de git.
- **Motor:** ONNX Runtime 1.24.4 con DirectML, paquete `Microsoft.ML.OnnxRuntime.DirectML` de NuGet (Microsoft).
- **Muestras:** cuatro imágenes de `tests/media` (286×286 a 974×415) y un fotograma de video de 640×360. Todas a 4x.
- **Comparado con:** Lanczos 4x y VSR en calidad Máxima a 4x.

El modelo de Qualcomm tiene la entrada fija en 128×128. La prueba corta la imagen en mosaicos de 128 con 8 píxeles de margen y se queda con el centro de cada resultado. No se ven costuras.

## Resultado de calidad

Mirado en las comparaciones `spikes/out/sr/cmp_*.png` (se revisaron dos de las cinco con detalle):

- **Texto y gráficos (rótulo fotografiado):** el modelo gana con claridad. Bordes limpios y rectos, sin ruido. VSR Máxima queda casi igual que Lanczos: mismo ruido, mismos bordes blandos.
- **Fotograma de video (mano y botella):** el modelo define mejor bordes y letras, pero alisa la piel y deja un aspecto de pintura. VSR conserva la textura original, con menos nitidez.
- **En general:** el modelo quita ruido y reconstruye bordes; a cambio borra textura fina. No es "más detalle real": es una imagen más limpia y más dibujada.

Confirma lo observado por el usuario: a 4x, en este material, VSR Máxima apenas se distingue de un escalado clásico.

## Tiempos medidos

| Muestra | Mosaicos | Inferencia | Total del modelo (con carga) | VSR Máxima (total, con 2,5 s de arranque) |
|---|---|---|---|---|
| 608×606 | 36 | 412 ms | 2287 ms (primera ejecución) | 3343 ms |
| 974×415 | 36 | 405 ms | 1439 ms | 3638 ms |
| 286×286 | 9 | 174 ms | 929 ms | 3078 ms |
| 656×519 | 30 | 360 ms | 1561 ms | 3413 ms |
| 640×360 (fotograma) | 24 | 316 ms | 1343 ms | 3250 ms |

- Cargar el modelo: 0,5 s (1,65 s la primera vez).
- Unos 10 ms por mosaico de 128×128.
- **Imágenes:** más rápido que VSR en el total, porque VSR paga 2,5 s de arranque de NGX.
- **Video:** unos 3 fotogramas por segundo a 640×360 con esta implementación. VSR va por encima de 100. Un video de 3 minutos a 30 fps tardaría del orden de media hora, frente a segundos con VSR.

Los tiempos de video son pesimistas: los mosaicos se procesan de uno en uno y los píxeles se copian con código lento. Una integración con el fotograma entero en una sola pasada iría más rápido. No se midió cuánto.

## Límites de la prueba

- Cinco muestras, todas pequeñas. No se probó con 1080p ni 4K de entrada.
- Dos comparaciones revisadas con detalle; las otras tres generadas y no examinadas.
- Sin prueba de estabilidad temporal en video: un modelo que trabaja fotograma a fotograma puede parpadear. No se comprobó.
- Solo 4x. Para 2x o 3x habría que reducir después.
- DirectML en una sola GPU. No se probó la variante CUDA ni TensorRT.

## Licencias, sin verificar

- Proyecto original Real-ESRGAN: BSD de 3 cláusulas según las fuentes consultadas; el texto de la licencia no se leyó.
- La conversión de Qualcomm remite a esa misma licencia.
- ONNX Runtime y DirectML: de Microsoft; sus términos de redistribución no se revisaron.

## Coste de integrarlo

- Unos 37 MB más en la carpeta de la app (ONNX Runtime y DirectML) y 5 MB del modelo.
- Un segundo camino de escalado en el motor, con mosaicos o con un modelo de tamaño libre.
- Un selector en la interfaz con aviso de impacto.
