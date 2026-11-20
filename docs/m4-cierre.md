# M4 — Cierre. MVP completo

Fecha: 2026-11-20. Equipo: RTX 5070 Ti 16 GB, driver 621.14, Windows 11 en tema oscuro.

## Qué quedó hecho

`RtxEnhancer.exe`: una ventana WPF con tema Fluent desde la que se usan las tres funciones del proyecto.

- Abrir por arrastre, por botón, o pasando el archivo como argumento ("Abrir con").
- Detecta si es imagen o video y muestra solo las opciones que aplican.
- Escala 1x, 1,5x, 2x, 3x, 4x, tamaño exacto con proporción enlazada y atajos 1080p / 1440p / 4K, y "Sin escalar" para solo añadir fotogramas.
- Calidad, FPS (Original, 60, 120), códec, formato de imagen y compresión.
- Vista previa antes/después con divisor. Imagen: se regenera sola. Video: un tramo desde el cursor, de `min(5 s, 15 % de la duración)`.
- Ruta de salida sugerida que respeta lo editado a mano; casilla para reemplazar un archivo existente.
- Progreso con porcentaje, contadores y tiempo restante; cancelación.
- Opciones no disponibles desactivadas con su motivo.

Ejecutable: `src\RtxEnhancer.App\bin\Release\net10.0-windows\win-x64\RtxEnhancer.exe`.

## Arquitectura

- `MainViewModel` contiene toda la lógica de la ventana, sin depender de WPF ni del motor. Habla con `IEnhancerService`.
- `EnhancerService` es la única clase que usa `RtxEnhancer.Engine`.
- El proceso auxiliar de FRUC es el `rtxenh.exe` de la consola, copiado en `worker\`.
- `RtxEnhancer.exe --selftest` recorre abrir, opciones, vista previa y proceso contra motor y GPU reales sin mostrar ventana.

## Pruebas

Ejecutadas por el modelo principal tras los últimos cambios:

| Conjunto | Resultado |
|---|---|
| Nativas del núcleo (GPU real) | 41 de 41 |
| Motor | 207 de 207 |
| Consola, extremo a extremo (GPU real) | 87 de 87 |
| App: modelos de vista, servicio real y autoprueba (GPU real) | 72 de 72 |

Total: 407. Sin procesos `rtxenh`, `ffmpeg`, `RtxEnhancer` ni `testhost` vivos al terminar.

## Verificación visual

Con capturas de la ventana real, automatizando pulsaciones por UI Automation. Capturas en `spikes/out/ui/` (fuera de git).

| Estado | Visto |
|---|---|
| Vacía | Zona de arrastre, botón Abrir, GPU y funciones detectadas |
| Imagen cargada | Divisor antes/después con etiquetas, zoom, formato, tamaño de salida, ruta sugerida |
| Video cargado | Fotograma de fondo, línea de tiempo, texto del límite de vista previa |
| Vista previa de video | Se genera y se reproduce con el divisor |
| Procesando | Barra de progreso, "79 % · 5.138 / 6.443 · quedan 00:02", Cancelar visible, vista previa desactivada |
| 60 fps con tamaño exacto | Recuadro ancho × alto, atajos, "Sin escalar" activable |
| Archivo no válido | Mensaje en el color de error del tema; la app sigue usable |

Recorrido de los puntos de revisión:
- **Archivo no válido:** mensaje claro, sin excepción. La conservación del medio anterior está cubierta por prueba del modelo de vista.
- **Cerrar durante un proceso:** probado dos veces, con 3 y 4 procesos hijos vivos. Código de salida 0; cero procesos `ffmpeg` o `rtxenh` a los 3 s; ningún archivo parcial ni temporal; carpeta de vistas previas borrada.
- **Cambiar opciones durante la vista previa** y **ruta de salida editada o existente:** cubiertos por pruebas del modelo de vista, no por la pasada visual.

## Correcciones durante el hito

1. **Avisos a los botones desde un hilo de fondo.** `MainViewModel` emitía `CanExecuteChanged` directamente desde continuaciones en segundo plano; WPF lanzaba excepción de acceso entre hilos y la app la mostraba como error de arranque. Lo encontró el subagente de la tarea 3, que dejó una prueba en rojo y un rodeo en la capa de la ventana en lugar de tocar el modelo de vista. Corregido en el modelo de vista por el modelo principal. La prueba pasaba a depender de un contexto de sincronización de prueba poco fiel (no se ponía como contexto actual al ejecutar); se corrigió también.
2. **Color de énfasis.** Los botones de opción usaban el azul clásico de selección. Ahora usan los pinceles de énfasis del tema Fluent y siguen el color de Windows.
3. **Botón "Abrir otro…"** con un archivo ya cargado; antes solo se podía arrastrar.
4. **Barra y texto de progreso** recolocados; el texto quedaba pegado a Cancelar.
5. **Nombres de accesibilidad** en los botones de opción.
6. **Abrir un archivo pasado como argumento.**

Las correcciones 2 a 6 salieron de la pasada visual y las hizo el modelo principal.

## Desviaciones aceptadas respecto al plan

1. La vista previa de video procesada se remultiplexa sin audio (`VideoJob` no permite desactivar el audio).
2. `EnhancerService` lanza ffmpeg por su cuenta para esos pasos, porque `FfmpegRunner` es interno del motor.
3. El fotograma de fondo del video llega a la ventana por un método de `EnhancerService` que no está en `IEnhancerService`.
4. Las pruebas con GPU de la app comparten un servicio, y la liberación de recursos se comprueba en un proceso aparte.
5. El modelo de vista notifica "todo cambió" tras cada cambio de estado, en lugar de propiedad por propiedad.
6. El subagente de la tarea 3 escribió el servicio antes que sus pruebas.
7. El plan pedía "Exact(1000,1000) → 1000×562" sin decir sobre qué tamaño de origen; es correcto para 640×360. Error del plan.

## No comprobado

- **Tema claro.** Verlo exige cambiar un ajuste de Windows; no se modificó. Solo se vio el tema oscuro.
- Arrastrar y soltar con el ratón (el código existe; se probó la apertura por argumento y por botón).
- Arrastrar el divisor; zoom y desplazamiento en imágenes; sincronía fina de los dos videos de la vista previa.
- Diálogo de Guardar, casilla de reemplazar archivo, botón de volver al nombre sugerido, compresión y aviso de transparencia en JPG: cubiertos por pruebas del modelo de vista, no vistos en pantalla.
- Mensaje de arranque sin GPU RTX o sin ffmpeg: cubierto por prueba, no visto.
- Navegación por teclado en los botones de opción.
- Tamaño mínimo de ventana (960×620).

## Deuda conocida

- `UiCommands.cs`: rodeo de la capa de ventana para el defecto 1. Ya no hace falta; se puede retirar.
- En la carpeta de la app quedan copias sueltas de `rtxenh.exe` y sus archivos de configuración, además de las de `worker\`. Inofensivas.
- La lógica de nombres de salida está duplicada entre la consola (`CliOptions`) y el motor (`OutputNaming`).
- Una sola instancia de la app a la vez: una segunda vaciaría la carpeta de vistas previas de la primera.
- Arranque de los procesos auxiliares de FRUC: unos 3 s cada uno, en serie (ver `docs/m3-cierre.md`).
- El video HDR no se rechaza al abrir, sino al procesar.
- Un subagente informó de un archivo temporal que quedaba tras una prueba de cancelación del motor. No se reprodujo en tres intentos ni en los dos cierres a mitad de proceso de este hito.

## Estado del proyecto

MVP completo: las tres funciones del encargo, desde ventana y desde consola.

Siguiente etapa acordada: camino C, todo en GPU sin copias (`NativeGpuPipeline` detrás de `IVideoPipeline`, y `RTXENH_MEM_D3D11` en el núcleo). Es donde más se gana: 4K → 8K va hoy a 29 fps, y el video de alta resolución sin escalar a 34 fps.

## Proceso

Tres subagentes Haiku: motor y modelos de vista en paralelo, ventana después. Una ronda de corrección y la pasada visual, hechas por el modelo principal.
