# M6 — Cierre: FRUC con arranque rápido y carril interno

Fecha: 2026-11-20. Equipo: RTX 5070 Ti 16 GB, driver 621.14.
Plan: `docs/superpowers/plans/2026-11-20-m6-fruc-arranque-y-carril-interno.md`.

## Diagnóstico previo

Antes de cambiar nada se midió dónde se iba el tiempo. El resultado corrigió lo que se había afirmado al cerrar M3 y el camino C ("34 fps en video de alta resolución sin escalar"): esa cifra venía de un clip de 5 s en el que 6 de sus 9 s eran arranque. El problema principal era el arranque, no el régimen.

| Medida | Valor |
|---|---|
| Crear sesión del núcleo (Direct3D 11 + NGX/VSR) | 2686 ms |
| Crear FRUC | 119 ms |
| Arranque de .NET | 140 ms |

Cada proceso auxiliar de FRUC inicializaba VSR sin usarlo, y antes de cada trabajo se lanzaba un proceso solo para comprobar que FRUC existía.

## Qué se hizo

1. **Sesión del núcleo sin VSR** (`gpuenh_session_create_ex` con `GPUENH_SESSION_NO_VSR`). Crear una sesión así tarda 26 a 28 ms, frente a 2,2 a 3,3 s.
2. **Los auxiliares de FRUC usan esa sesión.**
3. **Carril interno:** cuando basta un fotograma interpolado por par (30 → 60, 60 → 120, 29,97 → 59,94), la interpolación se hace dentro del proceso principal. Sin auxiliar y sin tubería.
4. **Auxiliares en paralelo** cuando hacen falta varios (120 fps desde 30, razones no enteras).
5. **Sin proceso de comprobación por trabajo.** Si FRUC no se puede crear, el error llega igual, sin lanzar nada antes.
6. **El programa principal no inicializa VSR en trabajos sin escalado** (`--no-upscale`). Detectado al medir: el tiempo total superaba al de proceso en unos 3 s.

## Antes y después

Arranque:

| Medida | Antes | Después |
|---|---|---|
| Arranque de un auxiliar (`fruc-worker --probe`) | 2,9 a 3,5 s | 0,42 a 0,61 s |
| Clip de 2 s, 720p, a 60 fps sin escalar (tiempo total) | 3,8 s tras los cambios 1–5 | 1,4 s |
| Clip de 2 s a 120 fps sin escalar (tiempo total) | 13 s (M3) | 2,2 s |
| Clip de 2 s a 2x + 60 fps (tiempo total) | — | 4,5 s |

Clips de 30 s sin escalar, tiempo de proceso informado por la consola:

| Tamaño | a 60 fps antes | a 60 fps después | a 120 fps antes | a 120 fps después |
|---|---|---|---|---|
| 1920×1080 | 15,1 s | 8,5 s (−44 %) | 34,0 s | 23,4 s (−31 %) |
| 2560×1440 | 21,8 s | 13,3 s (−39 %) | 45,0 s | 38,9 s (−14 %) |
| 3840×2160 | 40,3 s | 28,2 s (−30 %) | 87,2 s | 81,7 s (−6 %) |

Las mediciones de 30 s se tomaron antes del cambio 6; con él cada trabajo sin escalado ahorra además unos 3 s de tiempo total.

`asco.mp4` (640×360, 215 s), tiempo total:

| Trabajo | M3 | Ahora |
|---|---|---|
| a 60 fps | 36,3 s | 24,8 s |
| a 120 fps | 71,0 s | 56,4 s |
| 2x + 60 fps | 61,5 s | 49,1 s |

Lectura:
- A 60 fps la mejora es de 30 a 44 %: desaparecen el auxiliar y el viaje de cada fotograma por tubería.
- A 120 fps mejora menos, y en 4K apenas: ahí el límite es el propio FRUC, tres interpolaciones por par sobre una sola GPU.
- En clips cortos la mejora es la mayor: de 13 s a 2,2 s en el caso de 120 fps. Es lo que paga cada vista previa de video con FPS en la ventana.

## El resultado de video no cambió

Comprobado con `ffprobe`:

| Salida | Tamaño | Tasa | Fotogramas | Duración |
|---|---|---|---|---|
| `asco` a 60 fps | 640×360 | 60000/1001 | 12 886 | 215,063 s |
| `asco` a 120 fps | 640×360 | 120000/1001 | 25 772 | 215,063 s |
| `asco` 2x + 60 fps | 1280×720 | 60000/1001 | 12 886 | 215,063 s |
| 4K a 60 fps | 3840×2160 | 60/1 | 1800 | 30,000 s |
| 4K a 120 fps | 3840×2160 | 120/1 | 3600 | 30,000 s |

Mismos valores que en M3. Los fotogramas que FRUC repitió también coinciden: 137 de 6442 a 60 fps y 411 de 19 326 a 120 fps. Además, una prueba del motor comprueba que el carril interno y un auxiliar dan píxeles idénticos.

## Pruebas

Ejecutadas por el modelo principal tras el último cambio:

| Conjunto | Resultado |
|---|---|
| Nativas del núcleo (GPU real) | 48 de 48 |
| Motor | 226 de 226 |
| Consola (GPU real) | 87 de 87 |
| Lógica pura de la app | 54 de 54 |
| App (GPU real) | 127 de 127 |

Total: 542. Sin procesos sueltos.

Efecto colateral: las pruebas de consola y de app con GPU tardan ahora 1 min 20 s y 56 s, frente a 2 min 37 s y 2 min 2 s.

## Correcciones durante el hito

1. **Cancelar durante el arranque seguía lanzando carriles.** Detectado y corregido por el subagente del motor: una vez cancelado, deja de lanzar.
2. **Prueba `Cancel_during_startup` mal planteada.** Falló una vez con las cuatro baterías corriendo a la vez. Exigía tres procesos lanzados, cosa que la corrección anterior ya no garantiza, y un margen de 1,5 s demasiado justo bajo carga. Reescrita por el modelo principal: retraso de 10 s, cancelación a los 300 ms, vuelta en menos de 5 s, entre uno y tres procesos, todos terminados. Tres pasadas en verde solas y una con todo a la vez.

## Desviaciones aceptadas

- Cuatro pruebas del motor que comprobaban el uso de un auxiliar a 60 fps pasaron al caso de 120 fps, porque a 60 fps ya no se usa auxiliar.
- La comparación "carril interno frente a auxiliar" se hace a nivel de interpolador (píxeles idénticos), no de tubería completa.
- El subagente del núcleo informó de una doble liberación en una prueba existente; revisado el código, esa función libera una sola vez. No se cambió nada.

## Límites que siguen

- **120 fps en 4K:** 81,7 s para 30 s de video. Tres interpolaciones por par sobre una GPU; solo bajaría con un FRUC más rápido o con otra GPU.
- **Varios carriles** siguen siendo procesos auxiliares con tubería: FRUC admite una sola instancia por proceso.
- **La app** crea su núcleo con VSR al arrancar, así que su primer arranque no cambia; sí mejoran sus vistas previas y trabajos con FPS.
- Solo se midió en la RTX 5070 Ti, con contenido sintético para los clips de 30 s.

## Proceso

Dos subagentes Haiku en paralelo (núcleo y motor). Integración en la consola, mediciones y una prueba reescrita, por el modelo principal.
