# M11 — Cierre: escalado generativo opcional

Fecha: 2026-11-21. Equipo: RTX 5070 Ti 16 GB, driver 621.14.
Diseño: `docs/superpowers/specs/2026-11-21-escalado-generativo-design.md`. Plan: `docs/superpowers/plans/2026-11-21-m11-escalado-generativo.md`. Prueba de riesgo previa: `docs/sr-generativo-conclusiones.md`.

## Qué se hizo

La app ofrece un segundo método de escalado, **Generativo** (`realesr-general-x4v3` sobre ONNX Runtime con DirectML), junto a RTX VSR, para imágenes y video. VSR sigue siendo el método por defecto.

- **Motor:** `GenerativeUpscaler`, segunda implementación de la interfaz `IVsr`. Por fotograma: convertir a RGB en coma flotante, una pasada del modelo con el fotograma entero (siempre 4x), reducir con un filtro de área al tamaño pedido y convertir de vuelta. Los trabajos llevan `Method`. Tuberías de video, FRUC, vista previa y cola no cambiaron.
- **Consola:** `--method vsr|generative` en `image` y `video`; `gpuenh info` dice si el método está disponible.
- **App:** selector **Método** sobre "Escala" (`RTX VSR` | `Generativo`) con un icono de aviso cuyo tooltip explica el impacto. Con Generativo, "Calidad" se deshabilita, la fila de la cola lo indica ("2x · Generativo") y "Aplicar a todos" copia el método.
- **Límites:** entrada de hasta 2048 píxeles por lado. Sin los archivos del modelo, la opción aparece deshabilitada con su motivo.
- **Empaquetado:** modelo en `models\`; la carpeta `worker\` no lleva ni el modelo ni las bibliotecas nuevas.

## Mediciones

De punta a punta, por la consola:

| Trabajo | Generativo | VSR Máxima |
|---|---|---|
| Imagen 656×519 a 4x | 1,24 s | 3,28 s |
| Imagen 656×519 a 2x | 1,10 s | — |
| Video 640×360, 5 s, a 4x | 7,2 s (22 fps) | 4,1 s (128 fps) |
| Video 640×360, 5 s, a 2x | 7,3 s (22 fps) | — |
| Video 5 s a 2x más 60 fps | 14,2 s | — |

- En imágenes el método generativo es más rápido en total: no carga NGX (2,5 s).
- En video procesa unas 6 veces más lento que VSR.
- 2x cuesta lo mismo que 4x: el modelo siempre calcula 4x.

Tamaño de la carpeta de la app: de 23 MB a 64 MB. `DirectML.dll` 17,7 MB, `onnxruntime.dll` 16,5 MB, modelo 4,7 MB. **El diseño estimaba unos 22 MB más; son 41.**

## Comprobado en la app real

- Selector, icono de aviso, calidad deshabilitada y texto de la fila.
- Vista previa de imagen con Generativo, vuelta a VSR, y vista previa de video con Generativo: las tres correctas en la misma sesión.
- Sin informes de error nuevos en la carpeta de registros.

## Hallazgos durante el hito

1. **El modelo no admite llamadas simultáneas.** Dos hilos llamando a la misma sesión de DirectML tumbaban el proceso (violación de acceso dentro de ONNX Runtime). Las llamadas van ahora en serie por modelo. El plan decía que eran seguras; no lo eran.
2. **Conversiones lentas en la primera versión.** 112 ms por fotograma en 640×360, de los que unos 80 eran conversión de color en precisión doble, en un solo hilo, más una copia de 44 MB. Reescritas con precisión simple, punteros y una fila por tarea: unos 4 ms por fotograma de 2560×1440.
3. **Reducción de un solo canal.** La primera versión reducía desde 4x solo el canal rojo. Lo detectó una prueba del propio subagente y lo corrigió.
4. **VSR y DirectML conviven.** Una prueba ejecuta VSR, generativo y VSR en el mismo proceso: pasa. Era el riesgo principal del diseño.

## Pruebas

| Conjunto | Resultado |
|---|---|
| Nativas del núcleo (GPU real) | 48 de 48 |
| Lógica pura de la app | 119 de 119 |
| Motor | 289 de 289 |
| App (GPU real) | 193 de 193 |
| Consola (GPU real) | 93 de 93 |

Total: 742. Nuevas en este hito: 33 del motor, 6 de consola, 12 de app.

## Sin resolver o sin comprobar

- **Variación del tiempo de inferencia:** la misma llamada al modelo tardó entre 30 y 55 ms según el momento. Se probaron dos hipótesis (hilos de ONNX Runtime en espera activa; tic de 15,6 ms del temporizador de Windows) y ninguna quedó demostrada. No se dejó ningún cambio por ellas.
- **Parpadeo en video:** sin evaluar más allá de los clips de la prueba de riesgo.
- **Memoria de GPU:** solo probado en 16 GB. Un fallo por memoria llega como error del trabajo; no se provocó para ver el mensaje.
- **Mensaje de error en video:** un fallo del modelo en mitad de un video sale envuelto como "Error del núcleo al procesar el fotograma N: …". El texto confunde (no es el núcleo). No se cambió porque ese mismo punto envuelve los errores de VSR.
- **Imagen no idéntica a la de la prueba de riesgo:** PSNR de 40,9 dB entre ambas salidas del mismo JPG. Visualmente iguales. No se investigó; se atribuye, sin comprobarlo, a que cada programa decodifica el JPG por un camino distinto.
- **Aspecto del tooltip del aviso y de la opción deshabilitada** (archivo de más de 2048 píxeles, o modelo ausente): cubierto por pruebas, no visto en pantalla.
- **`--selftest --method generative`:** implementado, sin prueba de punta a punta.
- **Pruebas en rojo primero:** tarea 1 y 2, sí. Tarea 3, no: el subagente escribió las pruebas antes pero no las ejecutó hasta implementar.
- **Licencias** del modelo y de ONNX Runtime: sin revisar. Van a `LICENCIAS.txt` con la distribución portable.

## Efecto sobre la distribución portable (pendiente)

El diseño de la distribución portable medía 160 MB con .NET incluido y sin ffmpeg. Con este hito suma unos 41 MB más.

## Proceso

Tres tareas en serie, cada una con un subagente Haiku (motor, consola, app): compartían compilación y la única GPU, así que no pudieron ir en paralelo. Revisión de cada diff, optimización de las conversiones, mediciones, comprobación en la app e informe, por el modelo principal.
