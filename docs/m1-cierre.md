# M1 — Cierre

Fecha: 2026-11-20. Equipo: RTX 5070 Ti 16 GB, driver 621.14.

## Qué quedó hecho

- `gpuenh.dll` (C++): sesión, capacidades y VSR, con el contrato `include/gpuenh.h` versión 1.
- `GpuEnhancer.Engine` (C#): interoperabilidad con el núcleo, lectura y escritura de PNG/JPG/WebP con ffmpeg, cálculo de tamaño, proceso de imagen con conservación de transparencia.
- `gpuenh.exe` (consola): órdenes `info` e `image`.

```
gpuenh info
gpuenh image <entrada> [-o <salida>] [--scale 1|1.5|2|3|4 | --size <ancho>x<alto>]
             [--quality 1-4] [--format same|png|jpg|webp] [--compression 1-100] [--overwrite]
```

Ejecutable: `src\GpuEnhancer.Cli\bin\Release\net10.0\win-x64\gpuenh.exe`.

## Pruebas

Compilación limpia desde cero (borrados `build/`, `bin/`, `obj/`) y ejecución completa por el modelo principal:

| Conjunto | Resultado |
|---|---|
| Nativas del núcleo (`core_tests.exe`, GPU real) | 13 de 13 |
| Motor (`GpuEnhancer.Engine.Tests`, sin GPU) | 40 de 40 |
| Consola y extremo a extremo (`GpuEnhancer.Cli.Tests`, GPU real) | 31 de 31 |

0 advertencias de compilación en C++ y en C#.

## Material real del usuario

Las cinco imágenes de `tests/media` procesadas a 2x y 4x en calidad 4. Salidas en `tests/media/out/`.

| Entrada | 2x | 4x |
|---|---|---|
| `Ceiba.png` 608×606 | 1216×1212, 0,34 s | 2432×2424, 0,45 s |
| `foresttt.png` 974×415 | 1948×830, 0,43 s | 3896×1660, 0,93 s |
| `nik.png` 286×286, con transparencia | 572×572, 0,32 s | 1144×1144, 0,40 s |
| `WhatsApp Image … .jpeg` 656×519 | 1312×1038, 0,26 s | 2624×2076, 0,31 s |

Los tiempos son de la orden completa: arranque, lectura con ffmpeg, VSR y escritura. Comprobado a la vista en `nik_2x.png`: transparencia conservada y colores correctos. La calidad la juzga el usuario.

## Medición fina de VSR

Pendiente de M0, donde los tiempos salieron cuantizados a 15,6 ms. Ahora: `gpuenh_vsr_process` con fotogramas en memoria de CPU, 200 iteraciones, `timeBeginPeriod(1)`. Cada cifra incluye subida a la GPU, evaluación y lectura de vuelta.

| Caso | Calidad 1 (mediana) | Calidad 4 (mediana) | fps en calidad 4 |
|---|---|---|---|
| 1280×720 → 2560×1440 | 2,0 ms | 4,3 ms | 230 |
| 1920×1080 → 3840×2160 | 5,8 ms | 10,0 ms | 100 |
| 2560×1072 → 5120×2144 | 8,3 ms | 13,7 ms | 73 |
| 3840×2160 → 7680×4320 | 27,4 ms | 41,9 ms | 24 |

Dispersión baja: p10 y p90 quedan a menos de un 30 % de la mediana en todos los casos.

No se separó el tiempo de evaluación del de copia a CPU, como pedía el plan. Para el enfoque A la cifra conjunta es la que cuenta; la separación interesa al planificar el camino C.

Lectura para M2: VSR no es el freno. En 1080p → 4K el núcleo da 100 fps y la tubería RGBA se quedó en 13 fps en M0.

## Desviaciones aceptadas respecto al plan

1. **`gpuenh.dll` nativo en subcarpeta `native\` en la consola.** El plan fijó `gpuenh` como nombre del ejecutable; .NET genera entonces un `gpuenh.dll` administrado que choca con el nativo. La consola carga el nativo desde `native\`. Error del plan. No afecta a la app WPF, que tendrá otro nombre.
2. **Versión del driver** leída con `IDXGIDevice` en lugar de `ID3D11Device`: este último devuelve `DXGI_ERROR_UNSUPPORTED` en este driver.
3. **`ImageIo`** es pública y sus métodos aceptan `CancellationToken`.
4. **`gpuenh info`** informa `ffmpeg: no encontrado` y termina con código 0 si falta ffmpeg, en lugar de fallar.
5. El subagente del motor no ejecutó el estado "prueba en rojo" antes de implementar.

## Límites conocidos

- Destruir una sesión del núcleo antes que sus objetos VSR es comportamiento indefinido. El motor C# garantiza el orden; quien use la API C directamente debe respetarlo.
- `Ctrl+C` en la consola está implementado pero sin prueba automática.
- El mensaje de compilación cuando faltan las DLL nativas está escrito pero no se ejercitó.
- Los píxeles transparentes entran a VSR con el color que traigan; no se observó problema en `nik.png`, pero no hay prueba específica de halos en bordes.
- Solo se probó en la RTX 5070 Ti.
- 8 bits SDR únicamente.

## Proceso

Tres subagentes Haiku (núcleo y motor en paralelo, consola después). Revisión por el modelo principal. Ninguna tarea necesitó ronda de corrección.
