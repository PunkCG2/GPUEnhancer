# Pestaña Editar — notas para retomarla

Fecha: 2026-11-22. Estado: **sin diseñar**. Este documento recoge lo ya decidido, lo encontrado en el código y lo que falta por preguntar, para empezar el diseño en otra sesión sin repetir la conversación.

## De dónde viene

La app se reorganizó en dos pestañas que no se comunican entre sí:

- **Mejorar:** completa. Cola de varios archivos; escalado (RTX VSR, Generativo, Mixto), fotogramas añadidos, controles de exportación, desentrelazado y píxeles cuadrados automáticos, HDR. Informes: `m17-cierre.md` a `m20-cierre.md`.
- **Editar:** existe la pestaña, vacía (`EditPanel`, texto "Aquí irá el editor"). En ella, soltar archivos sobre la ventana no hace nada y la cola de Mejorar sigue procesando.

## Decidido por el usuario

- Editar maneja **un solo archivo a la vez** (Mejorar maneja varios).
- Contiene **recortar un tramo** y **cámara lenta**.
- Tiene sus propios controles de exportación: códec, calidad de exportación y audio; y formato y calidad de imagen. Son los mismos que en Mejorar: una sola implementación, usada desde las dos pestañas, cada una con sus controles.
- Un **deslizador de volumen general**, solo en Editar.
- **Exporta por su cuenta.** No hay "pasar a Mejorar": se descartó de forma expresa.
- Prioridad de siempre: todo lo posible en GPU, salvo donde se mida que la CPU es más rápida.

## Lo que ya existe y se puede reutilizar

| Necesidad | Qué hay |
|---|---|
| Procesar solo un tramo | `VideoJob.Start` y `VideoJob.Duration`; la consola tiene `--start` y `--duration` |
| Fotogramas intermedios para cámara lenta | FRUC, con su planificador (`FrameSchedule`) y los carriles en procesos aparte |
| Exportación de video | Calidad 10 a 100 (`EncoderQuality`), HEVC / H.264 / AV1, audio Original / AAC / sin audio (`AudioMode`) |
| Exportación de imagen | PNG, JPG, WebP, WebP sin pérdida, calidad 10 a 100 |
| Línea de tiempo con cursor y reproductor | `PreviewPanel` de Mejorar. No tiene marcas de inicio y fin |
| Miniatura de un instante | `VideoFrameExtractor` |
| Lectura de las propiedades del archivo | `MediaProbe.Inspect` |

## Lo que no existe

- **Corte sin recodificar** (copia de flujo): instantáneo y sin pérdida, pero solo corta en fotogramas clave. El corte exacto recodifica con NVENC. Con la regla del proyecto, copiar gana cuando sirve; falta decidir cómo se le ofrece al usuario.
- **Cámara lenta:** falta escribir los fotogramas generados a la tasa original en vez de a 60 o 120 fps. Hay que decidir los factores (2x, 4x) y qué pasa con el audio: estirarlo conservando el tono (filtro `atempo` de ffmpeg, en CPU) o quitarlo.
- **Volumen:** filtro de audio; obliga a recodificar el audio, no se puede copiar.
- **Marcas de inicio y fin** en la línea de tiempo.
- Un modelo de vista para un solo archivo: el de Mejorar (`QueueItemViewModel`) está hecho alrededor de la cola.

## Preguntas abiertas, en el orden en que conviene hacerlas

1. **Alcance.** Lectura mínima propuesta y sin confirmar: abrir un video, marcar inicio y fin, elegir velocidad y volumen, exportar. ¿Se espera más: quitar trozos del medio, unir clips, recortar el encuadre, girar?
2. **Imágenes.** Recortar tramo, cámara lenta y volumen son de video. ¿Qué hace Editar con una imagen: solo cambiar formato y calidad, o también recortar encuadre y girar?
3. **Corte:** ¿exacto siempre, o copia rápida cuando no se cambia nada más, con el aviso de que cae en fotogramas clave?
4. **Cámara lenta:** factores, y audio estirado o quitado.
5. **Cómo se abre el archivo:** botón, arrastrar, o las dos; y qué pasa si se suelta otro con una edición a medias.
6. **Vista previa:** si muestra el resultado de la cámara lenta antes de exportar o solo el original con las marcas.

## Pendientes de esta sesión que no son de Editar

- **Mirar el HDR en el monitor HDR.** Nadie lo ha visto todavía. Clips y la app publicada listos (`m20-cierre.md`). De ahí pueden salir cambios en los rangos e iniciales de los cuatro deslizadores, y la decisión de escribir o no los datos de masterización HDR10.
- **Probar a mano en la app real** el método Mixto y el arreglo de entrelazado con un DVD o una captura de TV reales.
- **Optimización posible de HDR con VSR:** que compartan la misma llamada en la GPU (hoy HDR quita cerca de un 43 % de velocidad con VSR).
- **Aparcado:** generativo por baldosas (el caso mayor del usuario, 1080p a 8K, ya cabe sin ellas); un segundo modelo generativo más lento solo para fotos.
- **Texto del aviso junto al método** (el triángulo): describe solo al generativo y sale también con Mixto.

## Cómo se ha trabajado, para seguir igual

- Diseño corto aprobado por el usuario antes de construir (`docs\superpowers\specs\`), luego plan (`docs\superpowers\plans\`), luego implementación tarea a tarea con subagentes Haiku; el modelo principal mide, revisa cada cambio y hace los commits.
- Lo que se decide a ojo (aspecto, calidad) se prueba antes con clips que el usuario mira; lo que es rendimiento se mide antes de elegir.
- Cada hito cierra con su informe en `docs\mN-cierre.md`, con lo comprobado y lo que no.
