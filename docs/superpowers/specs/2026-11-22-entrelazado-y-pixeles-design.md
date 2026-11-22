# Entrelazado y píxeles no cuadrados — diseño corto

Fecha: 2026-11-22. Arreglo de dos defectos encontrados al estudiar la limpieza de video viejo. Aprobado por el usuario en conversación (tasa original elegida).

## Defectos, reproducidos

Con dos videos de prueba de 720×480 (uno entrelazado tipo DVD 4:3, otro anamórfico 16:9):

- **Entrelazado:** la app no lo detecta. La salida queda marcada como progresiva con las líneas de peine dentro, ampliadas.
- **Píxeles no cuadrados:** la app ignora la proporción de píxel. Los dos videos salen a 1440×960 con proporción 3:2; debían verse a 4:3 y a 16:9.

## Qué se hace

1. **Desentrelazado automático** cuando el archivo se declara entrelazado: filtro `bwdif` de ffmpeg en CPU, en el decodificador, antes de cualquier otro filtro. Un fotograma por cada par de campos: la tasa del video no cambia.
2. **Píxeles cuadrados:** el tamaño que la app conoce de un video pasa a ser su tamaño de pantalla, y el decodificador entrega los fotogramas ya a ese tamaño. Regla para no perder resolución: nunca se reduce un lado. Proporción de píxel mayor que 1: se ensancha. Menor que 1: se alarga. Los lados se redondean al par más cercano. Ejemplos: 720×480 a 4:3 pasa a 720×540; 720×480 a 16:9 pasa a 854×480.
3. Se aplica en los tres caminos que leen video: proceso, vista previa (incluida la mitad "original") y miniatura.
4. La línea de información del archivo dice "entrelazado" cuando lo es; la consola (`probe`) también.

Sin controles nuevos. Las imágenes no cambian.

## Por qué en CPU

Medido, solo decodificación (fps): 720×480: sin filtro 6331, `bwdif` en CPU 3677, `bwdif_cuda` 1441. 1920×1080: 791, 762 y 659. La CPU gana en los dos tamaños (subir y bajar el fotograma de la GPU cuesta más que el filtro) y cualquiera va muy por encima del escalador. Regla del proyecto: GPU salvo que sea más lenta.

## Enfoques para los píxeles cuadrados

- **A. Reescalar en el decodificador (elegido).** Todo lo demás (tamaños mostrados, preajustes, límites, vista previa) ve píxeles cuadrados y no cambia. Coste: un reescalado en CPU de fotogramas de tamaño DVD; se mide al construir.
- B. Conservar los píxeles guardados y marcar la proporción en la salida. Sin coste, pero los tamaños que muestra la app no serían los que se ven, y algunos reproductores ignoran la marca.
- C. Que el escalador estire al tamaño final. Sin reescalado previo, pero obliga a tocar las reglas de escala de los dos métodos.

## Límites aceptados

- Se confía en lo que declara el archivo. Un entrelazado mal etiquetado como progresivo sale como hoy. Sin interruptor manual.
- Doble tasa (un fotograma por campo) descartada por ahora.

## Comprobaciones

- Un video progresivo de píxeles cuadrados da los mismos argumentos de ffmpeg que antes, en los tres caminos.
- El video anamórfico 16:9 de 720×480 a 2x sale a 1708×960, con píxel 1:1.
- El entrelazado sale con el mismo número de fotogramas y con menos diferencia entre líneas vecinas que sin el filtro.
- Velocidad de VSR 2x sobre un video de DVD entrelazado y anamórfico, antes y después.
