# M19 — Cierre: entrelazado y píxeles no cuadrados

Fecha: 2026-11-22. Equipo: RTX 5070 Ti 16 GB, driver 621.14, Windows 11.
Diseño: `docs\superpowers\specs\2026-11-22-entrelazado-y-pixeles-design.md`. Plan: `docs\superpowers\plans\2026-11-22-m19-entrelazado-y-pixeles.md`.
Implementado por un subagente Haiku; el modelo principal reprodujo los defectos, midió, revisó y corrigió.

## Qué se arregló

| Defecto | Antes | Ahora |
|---|---|---|
| Video entrelazado | Se escalaba con las líneas de peine dentro | Se desentrelaza solo (`bwdif`, CPU) antes de todo lo demás; misma tasa y mismo número de fotogramas |
| Píxeles no cuadrados | Salía deformado (un DVD 4:3 o 16:9 salía a 3:2) | La app trabaja con el tamaño de pantalla; la salida lleva píxeles cuadrados |

- Automático, sin controles. Se aplica en proceso, vista previa (las dos mitades) y miniatura.
- La línea de información del archivo y `probe` dicen si el video es entrelazado.
- Regla de tamaño: nunca se reduce un lado. 720×480 a 4:3 pasa a 720×540; 720×480 a 16:9 pasa a 854×480.
- Un video progresivo de píxeles cuadrados usa exactamente los mismos argumentos de ffmpeg que antes (prueba con la lista escrita).

## Comprobado con videos de prueba

| Fuente (720×480) | Salida a 2x antes | Salida a 2x ahora |
|---|---|---|
| Entrelazado, 4:3 | 1440×960, proporción 3:2, con peine | 1440×1080, proporción 4:3, sin peine (visto en un fotograma) |
| Progresivo, 16:9 | 1440×960, proporción 3:2 | 1708×960, proporción 16:9 |

El entrelazado conserva sus 1798 fotogramas.

## Velocidad

VSR 2x por consola.

| Fuente | Antes | Ahora |
|---|---|---|
| DVD entrelazado y anamórfico, 60 s | 374 fps (a 1440×960) | 351 fps (a 1440×1080) |
| Progresivo 640×360, 60 s | 450,7 fps | 453,6 fps |

El video tipo DVD va un 6 % más lento, y ahora procesa un 12,5 % más de píxeles por fotograma además de los dos filtros. El progresivo no cambia.

## Corrección del modelo principal

El plan pedía usar la altura guardada para adivinar la matriz de color de un video sin etiqueta. Eso cambiaba el color elegido en videos girados cuya altura queda a un lado de 720 guardada y al otro mostrada. Se dejó como estaba antes: altura girada, sin estirar.

## Pruebas

| Conjunto | Resultado |
|---|---|
| Motor | 475 de 475 |
| Lógica pura de la app | 129 de 129 |
| Consola (GPU real) | 147 de 147 |
| App (GPU real) | 270 de 270 |

## Sin comprobar

- Archivos reales (un DVD, una captura de TV): las pruebas usan videos generados.
- Un entrelazado mal etiquetado como progresivo sigue saliendo con peine: se confía en lo que declara el archivo.
- Telecine (cine pasado a video con campos repetidos): `bwdif` lo desentrelaza, pero no reconstruye los fotogramas originales de cine.
- La mitad "original" de la vista previa de un video anamórfico queda con píxeles casi cuadrados (0,999), no exactos; no afecta al montaje.
- Nada visto dentro de la app a mano.
