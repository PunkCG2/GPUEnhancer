# M24 — Cierre: icono y versión 1.0.0

Fecha: 2026-12-06. Hecho por el modelo principal.

## Qué se hizo

- **Icono** elegido por el usuario entre seis propuestas: un chip de GPU verde con patillas en sus cuatro lados y un triángulo de reproducir oscuro, sobre un cuadro oscuro redondeado; desde 40 px lleva además un destello junto al triángulo. Alude al trabajo en la GPU sin usar el logotipo de NVIDIA ni su verde de marca (#76B900), para no parecer un producto oficial.
- **Generador:** `tools\icono` (WPF, fuera de la solución) dibuja el icono y escribe `assets\RtxEnhancer.ico` (16, 20, 24, 32, 40, 48, 64, 96, 128 y 256 px, fotogramas PNG) y `assets\RtxEnhancer.png` (256 px). Uso: `dotnet run --project tools\icono -- assets [carpeta para una vista por tamaño]`.
- **Tamaños pequeños:** hasta 24 px quedan dos patillas por lado y sin destello; a 16 px el chip y las patillas caen en píxeles enteros. Hasta 32 px no hay borde; desde ahí, un borde tenue para que el cuadro se vea sobre una barra de tareas oscura.
- **Dónde va:** la app (`ApplicationIcon`, que también da el icono de la barra de título), la consola `rtxenh.exe` y el lanzador (`launcher.rc`, recurso 101).

## Comprobado

- Barra de título de la app y el icono de `RtxEnhancer.exe`, `app\RtxEnhancer.exe` y el lanzador del paquete, extraídos del archivo.
- Paquete publicado: 72 MB en carpeta, 43,2 MB el ZIP, 28 archivos, sin avisos.
- Etiqueta `v1.0.0` en `main`.
