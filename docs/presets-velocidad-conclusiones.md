# Velocidad de cada opción, para los preajustes — conclusiones

Fecha: 2026-12-03. RTX 5070 Ti, compilación de `main` tras M22. Script: `spikes\presets\bench.py`; datos en `spikes\out\presets\full\results.csv` (fuera de git).

## Qué se midió

Una sola pasada, con la misma compilación, de todas las opciones que podían cambiar la velocidad. Antes las cifras venían de hitos distintos (M1 a M22), con clips distintos y antes de cambios que las movieron.

- **Clips:** `asco.mp4` (640×360), `asign.mp4` (576×1024), `ivaaaaaa.mp4` (720×1280, repite 2 de cada 7 fotogramas), `asco.mp4` llevado a 1920×1080 con Lanczos, y `Fortnite.mp4` (2560×1072, solo 5 s). 20 s de cada uno (`--duration 20`).
- **Por consola**, un proceso por caso, tras un calentamiento (el primer arranque de NGX en la sesión tardó 12 s frente a 1,8 s).
- Una ejecución por caso. Por lo visto en hitos anteriores, la dispersión es de un 5 % aproximadamente.

## Resultado

Cada celda: veces tiempo real según el tiempo de proceso que da la consola (segundos de video de entrada por segundo de proceso), y entre paréntesis el tiempo total del proceso, con arranque. El arranque suma unos 3 s fijos por video. Por defecto: calidad 4, HEVC, interpolar primero.

| Caso | 640×360 | 576×1024 | 720×1280 | 1920×1080 | 2560×1072 |
|---|---|---|---|---|---|
| VSR 2x | 14,2x (4,5 s) | 9,2x (5,2 s) | 6,7x (5,8 s) | 3,4x (9,1 s) | 2,2x (5,4 s) |
| VSR 2x, calidad 1 | 16,0x (4,4 s) | 10,5x (5,0 s) | 6,8x (5,9 s) | 3,4x (8,9 s) | 2,2x (5,5 s) |
| VSR 1x | 14,3x (4,6 s) | 10,8x (5,0 s) | 8,2x (5,4 s) | 4,6x (7,5 s) | 2,9x (5,0 s) |
| VSR 1,5x | 14,4x (4,7 s) | 10,0x (5,1 s) | 7,3x (5,6 s) | 4,1x (8,1 s) | 2,5x (5,2 s) |
| VSR 3x | 10,7x (5,0 s) | 5,4x (6,8 s) | 3,4x (8,5 s) | 1,5x (16,1 s) | 1,1x (7,7 s) |
| VSR 4x | 6,8x (6,1 s) | 3,1x (9,5 s) | 1,9x (12,5 s) | 0,9x (25,0 s) | no cabe en HEVC |
| Solo 60 fps | 6,0x (4,0 s) | 6,5x (3,6 s) | 3,9x (5,3 s) | 2,6x (8,3 s) | 2,0x (3,3 s) |
| Solo 120 fps | 2,7x (8,1 s) | 3,1x (7,3 s) | 1,7x (11,2 s) | 1,1x (18,3 s) | 1,1x (5,8 s) |
| VSR 2x + 60 fps | 3,7x (8,8 s) | 3,1x (9,7 s) | 1,9x (12,7 s) | 1,2x (20,7 s) | 0,9x (9,1 s) |
| VSR 2x + 60 fps, escalar primero | 3,5x (9,1 s) | 2,8x (10,3 s) | 1,4x (16,4 s) | 0,7x (30,9 s) | 0,6x (11,6 s) |
| VSR 2x + 120 fps | 1,8x (14,7 s) | 1,5x (16,4 s) | 1,0x (20,8 s) | 0,6x (38,8 s) | 0,5x (14,5 s) |
| VSR 4x + 60 fps | 3,0x (9,9 s) | 1,7x (14,9 s) | 1,0x (21,0 s) | 0,5x (45,5 s) | no cabe en HEVC |
| Solo HDR | 11,2x (4,8 s) | 8,1x (5,6 s) | 6,2x (6,1 s) | 3,5x (8,9 s) | 2,3x (5,5 s) |
| VSR 2x + HDR | 9,2x (5,3 s) | 5,8x (6,6 s) | 4,1x (7,6 s) | 2,1x (12,8 s) | 1,4x (7,0 s) |
| VSR 2x + 60 fps + HDR | 3,0x (9,9 s) | 2,1x (12,8 s) | 1,5x (15,4 s) | 0,8x (27,3 s) | 0,6x (12,3 s) |
| VSR 2x, AV1 | 13,8x (4,5 s) | 9,0x (5,2 s) | 6,7x (5,8 s) | 3,6x (8,5 s) | 2,2x (5,5 s) |
| VSR 2x, H.264 | 13,9x (4,5 s) | 7,4x (5,8 s) | 5,0x (6,9 s) | 2,4x (11,3 s) | no cabe en H.264 |
| Mixto 2x | 1,9x (13,4 s) | 0,8x (29,8 s) | 0,5x (38,0 s) | 0,2x (88,6 s) | entrada > 2048 |
| Mixto 2x + 60 fps | 1,4x (17,6 s) | 0,7x (32,7 s) | 0,4x (45,0 s) | 0,2x (99,0 s) | entrada > 2048 |
| Generativo 2x | 1,8x (11,5 s) | 0,8x (26,0 s) | 0,5x (34,3 s) | 0,2x (84,8 s) | entrada > 2048 |
| Generativo 2x + 60 fps | 1,4x (14,8 s) | 0,7x (29,3 s) | 0,4x (40,8 s) | 0,2x (94,3 s) | entrada > 2048 |
| Generativo 2x + 120 fps | 1,0x (21,7 s) | 0,6x (36,2 s) | 0,4x (51,4 s) | 0,2x (112,5 s) | entrada > 2048 |
| Generativo 2x + HDR | 1,9x (13,8 s) | 0,8x (29,6 s) | 0,5x (37,5 s) | 0,2x (86,9 s) | entrada > 2048 |
| Generativo 3x | 1,8x (11,4 s) | 0,7x (28,5 s) | 0,5x (38,9 s) | 0,2x (88,2 s) | entrada > 2048 |
| Generativo 4x | 1,7x (12,2 s) | 0,7x (30,1 s) | 0,4x (40,7 s) | 0,2x (94,4 s) | entrada > 2048 |
| Generativo 2x, AV1 | 2,0x (10,5 s) | 0,8x (27,1 s) | 0,5x (35,3 s) | 0,2x (84,3 s) | entrada > 2048 |

Imágenes (tiempo total por consola, una por proceso):

| Imagen | VSR 2x | VSR 4x | Mixto 2x | Generativo 2x | Generativo 4x |
|---|---|---|---|---|---|
| `Ceiba.png` 608×606 | 3,36 s | 3,38 s | 3,95 s | 1,11 s | 1,18 s |
| `foresttt.png` 974×415 | 3,36 s | 3,64 s | 3,96 s | 1,21 s | 1,46 s |
| `ombliguera.jpg` | 3,30 s | 3,34 s | 3,80 s | 1,03 s | 1,04 s |

## Lectura

**Opciones que cambian la velocidad:**

- **Método:** generativo y mixto son de 8 a 14 veces más lentos que VSR (14x en 1080p). Mixto va igual que generativo (−3 a +5 %). Elegir entre los dos es cuestión de aspecto, no de velocidad.
- **Escala con VSR:** de 1x a 2x cuesta poco; 3x y 4x cuestan mucho a partir de 720p (1080p a 4x: 0,9x tiempo real; frena el codificador a 8K). Con generativo, la escala casi no cambia la velocidad: el modelo siempre calcula 4x.
- **60 fps:** con VSR 2x, de 2,4 a 3,8 veces más lento según el tamaño. **120 fps** cuesta casi el doble que 60.
- **HDR:** con VSR 2x, entre 1,5 y 1,6 veces más lento. Con generativo no se nota.
- **H.264:** a partir de 576×1024, entre un 20 y un 40 % más lento que HEVC, y no admite más de 4096 píxeles por lado.
- **Escalar primero:** siempre más lento que interpolar primero (hasta 1,7x en 1080p). El valor por defecto es el correcto.

**Opciones que no cambian la velocidad** (todos los preajustes pueden usar el mejor valor):

- **Calidad de VSR 1 a 4:** 13 % de diferencia en 640×360 y menos de un 2 % desde 720×1280. Siempre 4.
- **AV1 frente a HEVC:** misma velocidad (±5 %). Con la tabla de exportación, AV1 da la misma nota con archivos un 25 % menores.
- **Calidad de exportación, intensidad del mixto:** sin efecto (M17, M18).

## Propuesta de preajustes

Decisión del usuario (2026-12-03): los preajustes tratan solo de la calidad de imagen. FPS, HDR, escala, códec y audio quedan fuera y los elige el usuario aparte.

De las opciones de imagen, solo el método cambia la velocidad. La calidad de VSR (1 a 4), la intensidad del mixto y la calidad de exportación no la cambian. Por eso hay solo dos escalones de velocidad: VSR, y mixto o generativo. El preajuste del medio es un escalón de aspecto, no de velocidad.

Calidad de imagen según la prueba de `limpieza-conclusiones.md` (4x, media de tres clips; VMAF es el parecido percibido y PSNR la fidelidad):

| Preajuste | Ajustes | VMAF limpio / viejo | PSNR limpio | 720×1280 a 2x | 1920×1080 a 2x |
|---|---|---|---|---|---|
| **Rápido** | VSR, calidad 4 | 64,2 / 31,2 | 31,8 | 6,7x | 3,4x |
| **Equilibrado** | Mixto, intensidad 50, calidad 4 | 76,7 / 43,7 | 31,6 | 0,5x | 0,2x |
| **Calidad** | Generativo | 78,4 / 52,3 | 29,4 | 0,5x | 0,2x |

- **Equilibrado** recupera casi todo el parecido del generativo con la fidelidad de VSR: menos aspecto "pastel". **Calidad** limpia más el material viejo y cambia más la imagen.
- Los tres usan calidad de exportación 80: subir a 90 da +0,2 de VMAF y archivos mayores, a la misma velocidad.
- Equilibrado y Calidad con entrada de más de 2048 píxeles por lado: el generativo no está disponible, así que caen a **Rápido**.

## Hallazgos laterales

1. **Una imagen sola con VSR tarda 3,3 s; con generativo, 1,1 s.** Casi todo es el arranque de NGX en cada proceso (unos 3 s fijos, también en los videos). En la app pasa lo mismo con la primera imagen (M15: 3,81 s una imagen pequeña). Arrancar NGX una vez y reutilizarlo, o hacerlo en segundo plano al abrir la app, quitaría ese tiempo.
2. **Mixto, y generativo con HDR, rechazan una entrada de más de 2048 píxeles solo después de unos 3 s.** El resto de casos generativos la rechazan en 0,5 s. Parece que esos dos casos arrancan NGX antes de comprobar el tamaño. Sin investigar.
3. **El primer proceso de la sesión** tardó 12 s en un video que después tarda 1,8 s. Es el calentamiento del controlador; lo nota cualquier usuario la primera vez.

## Límites de la medición

- Una ejecución por caso, sin repetir. Las diferencias de menos de un 5 % no son significativas.
- Clips de 20 s: en videos largos VSR rinde algo más (M15: 141 fps con un clip de 10 s frente a 208 con uno de 107 s).
- El clip de 1080p es 360p ampliado: tiene menos detalle real que un 1080p nativo. El tiempo de VSR y del generativo no depende del contenido; el del codificador y el de FRUC sí, un poco.
- No hay clip 4K de entrada.
- No se midió la calidad, solo la velocidad. Que Calidad se vea mejor que Equilibrado se juzga a ojo.
