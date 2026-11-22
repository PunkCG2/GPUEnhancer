# Calidad de exportación: tabla por códec — conclusiones

Fecha: 2026-11-21. RTX 5070 Ti, driver 621.14, ffmpeg 9.0.2. Script: `spikes\export\quality_table.py`.

## Qué se midió

Tres clips (640×360, 576×1024 y 2560×1072), 5 s cada uno a 30 fps. De cada uno, una referencia sin pérdida; luego una codificación por códec y por valor de `-cq`, con los argumentos de la app (`-preset p5 -rc vbr -b:v 0 -pix_fmt nv12`), y su nota frente a la referencia con VMAF y SSIM. Media de los tres clips.

| `-cq` | H.264 VMAF | H.264 MB | HEVC VMAF | HEVC MB | AV1 VMAF | AV1 MB |
|---|---|---|---|---|---|---|
| 14 | 98,7 | 8,90 | 98,5 | 6,20 | 98,7 | 8,66 |
| 20 | 98,4 | 4,55 | 98,1 | 4,13 | 98,5 | 5,19 |
| 26 | 97,0 | 2,11 | 96,8 | 1,90 | 97,9 | 2,84 |
| 32 | 91,4 | 0,96 | 92,2 | 0,87 | 96,8 | 1,59 |
| 38 | 78,0 | 0,47 | 81,3 | 0,40 | 93,9 | 0,90 |
| 44 | 56,7 | 0,25 | 63,2 | 0,20 | 88,5 | 0,54 |
| 50 | — | — | — | — | 79,8 | 0,32 |
| 56 | — | — | — | — | 67,8 | 0,20 |

Barrido completo (cada 2 puntos) en el CSV que escribe el script.

## Lo que se ve

- H.264 y HEVC dan casi la misma nota al mismo `-cq` hasta 30; por debajo de esa calidad H.264 cae antes.
- La escala de AV1 es otra: su `-cq 32` equivale al 26 de HEVC, y su 49 al 38.
- A la calidad de hoy (HEVC `-cq 20`, VMAF 98,1), AV1 con `-cq 25` da la misma nota con un archivo un 25 % menor (interpolado entre 24 y 26).
- Por debajo de `-cq 14` HEVC ya no mejora ni crece: es el techo útil.

## Tabla elegida

HEVC baja 3 puntos de `-cq` por paso, con 80 = `-cq 20` (lo de hoy). H.264 y AV1 usan el `-cq` cuya nota VMAF queda más cerca de la de HEVC en ese paso.

| Calidad | HEVC | H.264 | AV1 | VMAF aprox. |
|---|---|---|---|---|
| 100 | 14 | 14 | 19 | 98,5 |
| 90 | 17 | 17 | 22 | 98,3 |
| 80 | 20 | 20 | 25 | 98,1 |
| 70 | 23 | 23 | 28 | 97,6 |
| 60 | 26 | 26 | 32 | 96,8 |
| 50 | 29 | 29 | 36 | 95,2 |
| 40 | 32 | 31 | 40 | 92,2 |
| 30 | 35 | 34 | 45 | 87,5 |
| 20 | 38 | 37 | 49 | 81,3 |
| 10 | 41 | 40 | 53 | 73 |

## Límites

- Los valores impares de `-cq` no se midieron: salen de interpolar entre los pares vecinos.
- Tres clips, 5 s cada uno, todos a 30 fps. VMAF usa su modelo por defecto, pensado para 1080p.
- Una primera pasada salió mal: emparejados por marca de tiempo, los fotogramas quedaban desfasados uno y toda nota tenía un techo falso (SSIM 0,97 donde lo real es 0,997). Se emparejan por número de fotograma.
- Velocidad de los tres códecs: se mide al cierre del hito, con la app.
