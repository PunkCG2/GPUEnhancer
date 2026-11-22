# Aspecto "pastel" del generativo: prueba de dos caminos — conclusiones

Fecha: 2026-11-22. RTX 5070 Ti, driver 621.14. Scripts: `spikes\limpieza\` y `spikes\opt2\Blend.cs`.

## La pregunta

El generativo deja un aspecto alisado ("pastel"); VSR corrige poco. ¿Cómo dar un punto intermedio?

- **A. Mezcla de pesos:** combinar el modelo actual con su hermano oficial de limpieza suave (`realesr-general-wdn-x4v3`). Limpieza 100 = lo de hoy; 0 = solo el suave.
- **B. Mezcla de resultados:** fundir el fotograma generativo con el de VSR.

## Cómo se midió

Tres clips (2560×1072, 720×1280 y 576×1024), 5 s a 30 fps. Cada uno se reduce 4x de dos formas: "limpio" (media por áreas, guardado sin pérdida) y "viejo" (lo mismo con ruido y compresión H.264 fuerte). Se amplía 4x con cada variante y se compara con el original. VMAF mide parecido percibido; PSNR mide fidelidad píxel a píxel. Medias de los tres clips.

| Variante | Limpio VMAF | Limpio PSNR | Viejo VMAF | Viejo PSNR |
|---|---|---|---|---|
| Ampliación simple (Lanczos) | 50,7 | 31,1 | 20,4 | 28,7 |
| VSR | 64,2 | 31,8 | 31,2 | 29,2 |
| A limpieza 0 | 72,4 | 30,1 | 44,0 | 28,6 |
| A limpieza 50 | 77,4 | 29,7 | 49,5 | 28,3 |
| Generativo de hoy | 78,4 | 29,4 | 52,3 | 28,0 |
| B 75 % generativo | 78,4 | 30,6 | 48,5 | 28,7 |
| B 50 % generativo | 76,7 | 31,6 | 43,7 | 29,2 |
| B 25 % generativo | 72,4 | 32,1 | 37,9 | 29,4 |

## Lo que se ve

- **El generativo de hoy es el que más parecido percibido recupera** (VMAF), en limpio y en viejo. Su precio es la fidelidad: tiene el PSNR más bajo de todos, por debajo incluso de la ampliación simple. Cambia la imagen; eso es el aspecto pastel visto en números.
- **A no recupera más detalle.** Al bajar la limpieza baja el VMAF y la fidelidad apenas sube (0,3 a 0,7 dB). Deja pasar ruido, no detalle.
- **B sí mueve la fidelidad.** Con 75 % de generativo, en material limpio iguala el VMAF de hoy y gana 1,2 dB; en material viejo pierde 3,8 puntos de VMAF y gana 0,7 dB. Con 50 % la fidelidad iguala a la de VSR con mucho más VMAF que VSR.
- **En material viejo, cuanto más VSR, peor VMAF:** VSR deja pasar el ruido y los bloques de la compresión.
- **Ninguna variante se acerca al original** en material viejo a 4x (VMAF 52 como mucho). El detalle que no está grabado no vuelve.

## Velocidad

- **A:** igual que hoy en los tres puntos (41,9 / 41,6 / 41,8 fps a 640×360 → 4x; 13,2 / 13,1 / 13,0 a 720×1280 → 2x, por consola).
- **B**, solo el escalado, sin ffmpeg:

| Caso | Generativo solo | Generativo + VSR + mezcla, uno tras otro | Los dos a la vez + mezcla |
|---|---|---|---|
| 640×360 → 4x | 50,5 fps | 44,4 fps (0,88x) | 49,6 fps (0,98x) |
| 720×1280 → 2x | 14,0 fps | 13,4 fps (0,95x) | 14,0 fps (1,00x) |

La mezcla en CPU (vectorizada) cuesta 0,6 ms por fotograma.

## Límites

- VMAF premia el realce y no mide el aspecto "pastel" como tal: la elección final es a ojo.
- El material "viejo" es simulado (ruido uniforme y H.264), no una película antigua real.
- Los valores intermedios de B se midieron mezclando con ffmpeg los clips ya codificados, no dentro de la app.
- Un error de etiqueta en la primera entrega: los clips llamados "B 0.75" eran 75 % VSR. Corregido; los nombres actuales dicen el porcentaje de generativo.

## Descarga hecha para la prueba

`realesr-general-wdn-x4v3.pth`, 4 885 111 bytes, SHA-256 `1641f8c4464b9f097c9fdda5589273713f67cf59f3d909e0bd688f0cee269dca`, de las publicaciones de `xinntao/Real-ESRGAN` (v0.2.5.0). Guardado en `third_party\realesrgan_model\wdn\` (fuera de git). Leído con `spikes\limpieza\read_pth.py`, que no ejecuta nada del archivo. Con limpieza 100 el modelo generado es idéntico byte a byte al actual.
