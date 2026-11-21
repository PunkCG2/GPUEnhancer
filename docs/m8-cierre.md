# M8 — Cierre: seguridad y ganancias rápidas

Fecha: 2026-11-20. Equipo: RTX 5070 Ti 16 GB, driver 621.14.
Origen: bloque 1 del análisis general de optimización. Sin plan aparte: cambios pequeños, hechos por el modelo principal.

## Qué se hizo

| # | Cambio | Efecto |
|---|---|---|
| S2 | `FfmpegLocator` ignora las entradas de `PATH` que no son rutas absolutas (`.` o carpetas relativas). | Un `ffmpeg.exe` puesto junto a un archivo de medios ya no puede ejecutarse por estar en la carpeta actual. |
| P5 | `FfmpegLocator` guarda la ruta encontrada en `PATH`. La copia propia en `ffmpeg\` se comprueba siempre primero. | Un trabajo ya no recorre `PATH` varias veces. |
| S3 | Vistas previas en `%TEMP%\RtxEnhancer\preview\<id de proceso>`. Al arrancar se borran las carpetas de procesos que ya no existen. | Dos apps abiertas a la vez ya no se borran las vistas previas entre sí. |
| S4 | Núcleo nativo con Control Flow Guard. La biblioteca nativa se carga solo desde la carpeta del ensamblado. | Endurecimiento. |
| P1 | Al arrancar, el núcleo y la comprobación de FRUC se crean a la vez, no uno tras otro. | Estimado: unos 0,4 s menos hasta "lista". No medido. |
| C1 | La carpeta `worker\` ya no lleva `nvngx_vsr.dll`. | Carpeta de la app: de 41 MB a 23 MB. |
| C4 | Núcleo nativo con optimización de programa completo (`/GL`, `/LTCG`). | Sin medir; no se espera cambio visible, el tiempo se va en la GPU. |

## Hallazgo retirado

**S1 (lista blanca de protocolos de ffmpeg): no se implementó.** El análisis lo daba como riesgo medio. Al probarlo, ffmpeg ya aplica por defecto la lista `file,crypto,data` a los archivos locales y rechazó una lista de reproducción con un segmento de red sin añadir nada. El hallazgo estaba sobrevalorado.

## Fallo encontrado de paso y corregido

**Imagen añadida antes de detectar la GPU: sin vista previa.** Al abrir la app con una imagen en la línea de comandos, la vista previa automática quedaba bloqueada ("Detectando la GPU…") y nada la relanzaba al terminar la detección. La ventana mostraba el original en los dos lados hasta que se cambiaba un ajuste. Existía desde M5. Ahora la vista previa se lanza al terminar el arranque. Prueba: `Image_added_before_startup_gets_its_preview_when_startup_ends`.

Consecuencia para un informe anterior: en el diagnóstico de M7 se dio por comprobada "una vista previa con VSR en la app real" a partir de una captura. Esa captura mostraba el original en ambos lados; no probaba nada. La conclusión de M7 no cambia (la causa se demostró por otra vía), y en este hito sí se comprobó: la app generó la vista previa en su carpeta (5,1 MB a 2x, 11,2 MB a 3x).

## Comprobado en la app real

- Abrir con una imagen: la vista previa se genera sola en `preview\<pid>`.
- Al cerrar: la carpeta del proceso y la carpeta `preview` vacía desaparecen. Sin procesos sueltos.
- VSR y FRUC detectados con la carpeta `worker\` sin `nvngx_vsr.dll`.

## Pruebas

| Conjunto | Resultado |
|---|---|
| Nativas del núcleo (GPU real) | 48 de 48 |
| Lógica pura de la app | 104 de 104 |
| Motor | 254 de 254 |
| App (GPU real) | 153 de 153 |
| Consola (GPU real) | 87 de 87 |

Total: 646. Nueve pruebas nuevas: tres del localizador, cinco de carpetas de vista previa, una de la vista previa tras el arranque.

## Sin hacer o sin medir

- Tiempo de arranque de la app antes y después de P1: no medido.
- Dos apps abiertas a la vez con vistas previas en ambas: comprobado con pruebas de `PreviewFolders`, no en la app real con las dos mostrando vista previa.
- Aviso al usuario cuando ffmpeg viene de `PATH` y no de la carpeta propia: no se hizo.
- Tras terminar un lote, una imagen seleccionada sin vista previa tampoco la relanza sola: mismo patrón que el fallo corregido, no revisado.
- Binarios sin firma.

## Pendiente del análisis

Bloque 2 (vistas previas más rápidas, `ReadyToRun`), bloque 3 (prueba de riesgo del arranque de NGX, unos 3 s por proceso) y bloque 4 (limpieza de código).
