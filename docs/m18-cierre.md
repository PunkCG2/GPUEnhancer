# M18 — Cierre: método Mixto

Fecha: 2026-11-22. Equipo: RTX 5070 Ti 16 GB, driver 621.14, Windows 11.
Diseño: `docs\superpowers\specs\2026-11-22-metodo-mixto-design.md`. Plan: `docs\superpowers\plans\2026-11-22-m18-metodo-mixto.md`. Prueba previa: `docs\limpieza-conclusiones.md`.
Implementado por subagentes Haiku, tarea a tarea; el modelo principal midió y revisó cada cambio.

## Qué se hizo

Un tercer método de escalado, **Mixto**: cada fotograma pasa por RTX VSR y por el generativo, y los dos resultados se mezclan según la **Intensidad** (la parte del generativo), de 10 a 90 en pasos de 10, inicial 50.

| Pieza | Dónde |
|---|---|
| Escalador mixto: VSR en un hilo propio, generativo en el hilo que llama, mezcla vectorizada en CPU | `MixedUpscaler` |
| Método y límites (los menores de los dos), orden "escalar primero" con fotogramas añadidos | `UpscaleMethod.Mixed`, `Upscalers` |
| Consola | `--method mixed`, `--intensity` |
| Servicio y vista previa con el método y la intensidad de la fila | `EnhancerService` |
| Opción Mixto, deslizador Intensidad y reglas en la fila y el panel | `QueueItemViewModel`, `SettingsPanel` |
| Autoprueba de la app | `--method mixed`, `--intensity` |

Reglas:

- Mixto solo donde caben los dos métodos: VSR disponible, modelo disponible, entrada de hasta 2048 por lado. Si no, deshabilitado con el motivo del generativo o, si ese no bloquea, el de VSR.
- "Calidad" (nivel de VSR) sigue activa en Mixto; en Generativo sigue desactivada.
- Cambiar el método o la intensidad invalida la vista previa.
- Una fila en Mixto que deja de poder usarlo vuelve a VSR con el aviso de siempre.
- VSR y Generativo no cambian.

## Medido

15 s de video, por consola.

| Caso | VSR | Generativo | Mixto 50 | Mixto 90 |
|---|---|---|---|---|
| 640×360 a 4x | 189,0 fps | 45,7 fps | 42,7 fps (0,93x) | 42,6 fps |
| 640×360 a 4x + 60 fps | 181,9 fps | 69,6 fps | 64,1 fps (0,92x) | 62,9 fps |
| 720×1280 a 2x | 164,8 fps | 13,6 fps | 13,2 fps (0,97x) | 13,3 fps |
| 720×1280 a 2x + 60 fps | 127,5 fps | 25,4 fps | 23,9 fps (0,94x) | 23,9 fps |

Mixto va entre un 3 y un 8 % por debajo de Generativo. La prueba suelta daba 0 a 2 %: en la tubería real se añaden la copia del fotograma para el hilo de VSR y que el generativo ya no escribe directo en el búfer de salida. La intensidad no cambia la velocidad.

## Pruebas

| Conjunto | Resultado |
|---|---|
| Motor | 445 de 445 |
| Lógica pura de la app | 129 de 129 |
| Consola (GPU real) | 147 de 147 |
| App (GPU real) | 267 de 267 |

Una corrida completa de cada una con el código final. En una corrida anterior del motor, durante la tarea 1, falló `FrucLaneInterpolatorTests.Lanes_start_in_parallel` (prueba de tiempos; sola pasó). Es la misma que falló una vez en M16; sigue sin causa confirmada.

Paquete republicado: 67,9 MB en carpeta, 41,0 MB el ZIP, 27 archivos (sin cambio). La app publicada procesó un video y una imagen con `--method mixed --intensity 70`.

## Visto

La ventana renderizada a imagen con una fila en Mixto: tercera opción del método, deslizador "Intensidad" debajo con su valor, "Calidad" activa, y la fila de la cola muestra "2x · Mixto".

## Sin comprobar

- La app real a mano: arrastrar la intensidad y ver cambiar la vista previa.
- Aspecto del resultado dentro de la app; las comparaciones a ojo se hicieron con clips mezclados fuera (`limpieza-conclusiones.md`).
- La mezcla contra el VSR real byte a byte: la prueba exacta del motor usa un VSR simulado; con el VSR real se comprueba que el trabajo termina y da el tamaño esperado.
- El texto del aviso junto al método (el triángulo) describe solo al generativo, y ahora sale también con Mixto.
- Otras GPU, y tarjetas con menos memoria: Mixto tiene los dos escaladores cargados a la vez.

## Pendiente de Mejorar

- Arreglo de entrelazado y de píxeles no cuadrados (defectos encontrados de paso).
- HDR.
- Aparcado: generativo por baldosas.
