# M0 — Conclusiones de las pruebas de riesgo

Fecha: 2026-11-20. Equipo: RTX 5070 Ti 16 GB, driver 621.14, Windows 11.
Datos crudos: `spikes/out/vsr_matrix.csv`, `spikes/out/fruc_sizes.csv` (fuera de git; se regeneran con los scripts de `spikes/`).

## Resumen

Los tres riesgos quedan despejados a favor: VSR y FRUC funcionan en la RTX 5070 Ti y no se encontró ningún límite de resolución dentro de lo que la app necesita. El cuello de botella del enfoque A es la tubería con ffmpeg en 4K, no la GPU.

## 1. ¿Funciona FRUC en la RTX 5070 Ti con el driver 621.14?

**Sí.** Todas las llamadas devuelven `NvOFFRUC_SUCCESS` y el fotograma intermedio es coherente a la vista (`spikes/out/fruc_real_abm.png`).

Dos cosas a tener en cuenta:

- **Repetición de fotograma.** Cuando la biblioteca juzga que la interpolación no alcanza su umbral de calidad, devuelve el fotograma anterior y activa `bHasFrameRepetitionOccurred`. Es comportamiento documentado (`NVOFA_FRUC.pdf`). Ocurrió en el 100 % de los casos con la carta `testsrc2`, que contiene ruido aleatorio, y en el 0 % con movimiento suave. La app debe contar estas repeticiones e informar al usuario cuando sean muchas; en ese material el video de salida tendrá más fps pero no más fluidez.
- **Futuro del hardware.** `Deprecation_Notices.pdf` (enero de 2026) avisa de que las GPU posteriores a Blackwell (serie 50) no incluirán hardware de Optical Flow, y que el SDK no funcionará en ellas. En las series 20 a 50 el soporte continúa. Para la app: la función de 60/120 fps debe poder desactivarse sola si `Create` devuelve `NvOFFRUC_ERR_NvOFFRUC_NOT_SUPPORTED`, y el motor de interpolación debe quedar detrás de una interfaz para poder sustituirlo más adelante.

Detalles de integración comprobados:
- Carga dinámica de `NvOFFRUC.dll` (necesita `cudart64_110.dll` al lado).
- Recursos Direct3D 11, formato `ARGBSurface` sobre texturas `DXGI_FORMAT_R8G8B8A8_UNORM` con `D3D11_RESOURCE_MISC_SHARED | D3D11_RESOURCE_MISC_SHARED_NTHANDLE`.
- Tres recursos registrados (dos de entrada, uno de salida). Sincronización con `ID3D11Fence` compartido; requiere `ID3D11Device5`.
- Marcas de tiempo en la unidad que elija el cliente (la muestra usa milisegundos). Admite cualquier instante intermedio, no solo el punto medio: sirve para razones no enteras (24→60).
- La primera llamada devuelve el propio fotograma de entrada: no hay con qué interpolar todavía.
- La tabla `NvOFFRUCErrorString` de `NvOFFRUC.h` está mal formada (faltan comas); no usarla para mensajes.

## 2. Límites de VSR

**No se encontró límite.** Las 60 combinaciones probadas funcionaron.

- Entrada probada: 1280×720, 1920×1080, 3840×2160.
- Salida probada: hasta 15360×8640 (4x sobre 4K). El límite práctico es el de Direct3D 11: 16384 píxeles por lado.
- Factores: 1x, 1.5x, 2x, 3x, 4x. **No tienen que ser enteros**: VSR recibe un rectángulo de entrada y otro de salida de tamaño libre. Esto simplifica el "tamaño exacto" del diseño (ver sección 7).
- Factor 1x funciona: mejora sin agrandar.
- Calidad: niveles 1 a 4 (`NVSDK_NGX_VSR_QualityLevel`: Low, Medium, High, Ultra). El nivel 0 es bicúbico, sin IA.
- Comprobado que la salida no es bicúbico disfrazado: PSNR frente al nivel 0 entre 39,7 y 43,3 dB en 720p→1440p, 1080p→8K, 4K→8K y 4K→16K.

Tiempos por fotograma:

| Entrada | Calidad 1–3 | Calidad 4 |
|---|---|---|
| 1280×720 | 0,7 a 15,7 ms | ≈ 15 ms |
| 1920×1080 | 1,2 a 15,9 ms | ≈ 15,5 ms |
| 3840×2160 | ≈ 15,5 ms | ≈ 31 ms |

**Advertencia sobre estos tiempos.** Los valores se agrupan en ≈ 15,6 ms y ≈ 31 ms, que son múltiplos exactos del tic del temporizador de Windows. Eso indica que la espera de sincronización de la prueba está cuantizada, no que VSR tarde eso. Lectura segura: son cotas superiores. VSR va a 64 fps o más en todos los casos salvo 4K con calidad 4, donde va a 32 fps o más. Una medición fina queda para M1, con otro método de sincronización.

Otros datos de integración:
- Texturas `DXGI_FORMAT_R8G8B8A8_UNORM`. La de salida necesita `D3D11_BIND_UNORDERED_ACCESS`.
- El código de ejemplo del SDK fuerza la biblioteca estática `nvsdk_ngx_s.lib`, que exige compilar con `/MT`. El plan decía `/MD` con `nvsdk_ngx_d.lib`; era un error del plan.
- `nvngx_vsr.dll` debe estar junto al ejecutable. La envoltura de ejemplo inicializa NGX con ruta `"."`, es decir, depende del directorio de trabajo; en M1 hay que pasar la ruta real.
- La envoltura de ejemplo (`rtx_video_api_dx11_*`) no expone el código de error de NGX. En M1 conviene integrar NGX directamente para poder dar mensajes útiles (`VSR.Available`, `VSR.NeedsUpdatedDriver`, `VSR.MinDriverVersionMajor`).
- Usar los binarios de `bin\Windows\x64\rel`; los de `dev` llevan marca de agua.

## 3. Resolución máxima de FRUC y orden VSR / FRUC

**FRUC funciona hasta 7680×4320, pero su coste crece con la resolución; VSR casi no.**

| Tamaño | ms por fotograma | Repeticiones |
|---|---|---|
| 1280×720 | 4,5 | 0 |
| 1920×1080 | 7,7 | 0 |
| 2560×1440 | 10,8 | 0 |
| 3840×2160 | 22,9 | 0 |
| 7680×4320 | 122,2 | 0 |

Los tiempos incluyen subida y lectura de la textura desde CPU.

Consecuencia para el orden:
- **VSR → FRUC** (el del diseño): FRUC trabaja a la resolución final. Cada fotograma interpolado cuesta 23 ms en 4K y 122 ms en 8K.
- **FRUC → VSR**: FRUC trabaja a la resolución de origen (4,5 a 7,7 ms), y VSR procesa todos los fotogramas, reales e interpolados.

Para una salida 4K desde 1080p a 60 fps partiendo de 30, FRUC → VSR es más rápido. Pero el orden también cambia la calidad: interpolar antes significa que VSR tiene que mejorar fotogramas inventados; interpolar después significa que el flujo óptico trabaja con imagen ya limpia. **Las cifras no deciden esto.** Propuesta: el motor admite ambos órdenes desde M3, con FRUC → VSR por defecto por velocidad, y el usuario compara calidad en la revisión de M3.

## 4. Rendimiento de la tubería con ffmpeg

**1080p va sobrada; 4K se queda en 13 fps y el límite es la tubería, no la GPU.**

| Caso (300 fotogramas, sin procesar) | fps |
|---|---|
| 1080p, decodificación por CPU | 126 |
| 1080p, `-hwaccel cuda` | 99 |
| 4K, decodificación por CPU | 13,4 |
| 4K, `-hwaccel cuda` | 13,4 |

Referencias en 4K: decodificar a BGRA sin escribir en tubería, 102 fps; transcodificar entero dentro de la GPU, 117 fps.

Lectura:
- En 4K cada fotograma BGRA pesa 33 MB. Con salida 4K el techo del enfoque A es ≈ 13 fps, casi diez veces por debajo de lo que la GPU puede dar. Un video 4K de 10 minutos a 60 fps tardaría unos 46 minutos solo en transporte.
- `-hwaccel cuda` no ayuda en este esquema: el fotograma baja igual a memoria de CPU.
- El lado lento es el codificador: recibe BGRA por la tubería y lo convierte a YUV 4:2:0 en CPU.
- Mejora barata dentro de A, a evaluar en M2: transportar NV12 en lugar de BGRA (1,5 bytes por píxel frente a 4, y sin conversión de color en el codificador).
- Integridad: fotogramas, resolución, fps, duración (diferencia < 0,05 s) y audio se conservan en todos los casos.

Confirma lo que el usuario ya declaró: **el paso al camino C es crucial** para trabajar en 4K.

## 5. Formato de píxel que debe fijar `rtxenh.h`

**RGBA de 8 bits (`DXGI_FORMAT_R8G8B8A8_UNORM`, `-pix_fmt rgba` en ffmpeg), no BGRA.**

Es el formato que usan tanto VSR como FRUC en sus ejemplos y el que funcionó en ambas pruebas. El diseño proponía BGRA; se cambia.

## 6. Requisitos mínimos para el mensaje de arranque

- GPU: NVIDIA RTX serie 20 (Turing) o posterior, para VSR y para FRUC.
- Driver: 550.58 o posterior para VSR (según la guía; el `ReadMe.md` de los ejemplos dice 550.50). 511.65 o posterior para FRUC. Requisito efectivo de la app: 550.58.
- FRUC: no disponible en generaciones posteriores a la serie 50.
- Windows 10 versión 1703 o posterior (por `ID3D11Fence`).

## 7. Cambios que esto obliga a hacer en el documento de diseño

1. Formato de píxel: RGBA en lugar de BGRA (5.2, 5.3, 5.4).
2. Tamaño exacto (5.5): VSR acepta cualquier tamaño de salida, así que escala directamente al tamaño pedido. Sobra el paso "escalar al factor superior y reducir con Lanczos", salvo cuando lo pedido supere 4x.
3. Factores de escala (5.5): se puede ofrecer 1.5x además de 1x–4x.
4. Orden VSR / FRUC (5.4): pasa de "VSR → FRUC por defecto" a "configurable, FRUC → VSR por defecto, decisión final por calidad en M3".
5. Interfaz (5.5) y errores (5.6): aviso cuando FRUC repite muchos fotogramas; 60/120 fps desactivado si la GPU no tiene Optical Flow.
6. Arquitectura (5): la interpolación queda detrás de una interfaz sustituible, por la retirada del hardware de Optical Flow.
7. Compilación (5.1): núcleo C++ con `/MT`; integración directa de NGX en lugar de la envoltura de ejemplo.
8. Flujo de video (5.4): evaluar transporte en NV12 en M2.

## Lo que M0 no comprobó

- Calidad visual de VSR sobre fotos y video reales: solo se usó material sintético. La juzga el usuario.
- Tiempos finos de VSR (ver advertencia de la sección 2).
- Consumo de memoria de GPU.
- Entradas de 10 bits o HDR (fuera del MVP).
- Comportamiento en otra GPU que no sea la RTX 5070 Ti.
