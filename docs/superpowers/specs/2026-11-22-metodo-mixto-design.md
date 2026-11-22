# Método Mixto — diseño

Fecha: 2026-11-22. Segundo proyecto de la pestaña Mejorar. Sustituye a "limpieza de video viejo" tal como estaba planteada.

## Por qué

El generativo recupera más detalle percibido que VSR, pero alisa la imagen ("aspecto pastel") y pierde fidelidad; VSR conserva la imagen pero corrige poco y deja pasar ruido. El usuario quiere un punto intermedio que pueda ajustar a ojo con la vista previa.

Prueba previa: `docs\limpieza-conclusiones.md`. De los dos caminos probados se eligió mezclar los resultados de VSR y del generativo; mezclar los pesos del modelo con su hermano de limpieza suave se descartó porque no recupera más detalle.

## Objetivo

Un tercer método, **Mixto**, junto a RTX VSR y Generativo, con un deslizador **Intensidad**: cuánto del resultado generativo entra en la mezcla.

## Fuera de alcance

- El modelo de limpieza suave (`realesr-general-wdn-x4v3`): no se usa ni se distribuye.
- Filtros de ruido antes de escalar.
- Desentrelazado y píxeles no cuadrados: son defectos reales encontrados de paso; van en un arreglo aparte.
- Generativo por baldosas: aparcado; el caso mayor del usuario (1080p a 8K) ya cabe.

## Qué no debe pasar

- Que VSR o Generativo cambien de resultado o de velocidad.
- Que Mixto sea claramente más lento que Generativo: los dos escaladores trabajan a la vez (medido: 0,98x a 1,00x de la velocidad del generativo solo).
- Que la vista previa muestre algo distinto de lo que luego se procesa.

## Enfoques

- **A. Mezcla de pesos del modelo.** Descartado tras medir.
- **B. Mezcla de resultados (elegido).** Cada fotograma pasa por VSR y por el generativo; el resultado es `intensidad × generativo + (1 − intensidad) × VSR`, canal a canal.

Dónde se mezcla:

- **En CPU, vectorizado (elegido).** Medido: 0,6 ms por fotograma de 2560×1440, frente a 20 a 70 ms del generativo. Sirve igual para video (NV12) y para imágenes (RGBA).
- En GPU dentro del modelo. Obligaría a subir a la GPU el fotograma de VSR ya ampliado, que es más caro que mezclar. No compensa.

## Diseño

### Interfaz

- El selector de método pasa a tres opciones: **RTX VSR**, **Generativo**, **Mixto**.
- Con Mixto aparece el deslizador **Intensidad**, de 10 a 90 en pasos de 10, inicial 50. Los extremos no están porque 0 es VSR y 100 es Generativo.
- Con Mixto sigue visible "Calidad" (el nivel de VSR), porque afecta a la parte de VSR de la mezcla.
- Cambiar el método o la intensidad invalida la vista previa, como hoy el método.
- Mixto está disponible solo cuando lo están los dos métodos y la fila cabe en los dos: entrada de hasta 2048 por lado y los límites de escala de VSR. Si no, aparece deshabilitado con el motivo, como hoy Generativo.
- Texto de ayuda de Mixto: mezcla los dos resultados; más intensidad limpia más y alisa más, menos intensidad conserva más la imagen original y su ruido.
- "Aplicar a todos" copia el método y la intensidad. Donde Mixto no se puede, la fila cae a VSR, como hoy con Generativo.

### Motor

- Un escalador que envuelve a los otros dos y cumple la misma interfaz que ellos, así las tuberías de imagen y de video no cambian de forma.
- Por fotograma: VSR y generativo a la vez (VSR en un hilo auxiliar), luego la mezcla.
- Con fotogramas añadidos (60 o 120 fps), Mixto sigue el orden del generativo: escalar primero.
- La intensidad viaja en el trabajo como un entero de 10 a 90; el motor rechaza otros valores.

### Consola

- `--method mixed` y `--intensity <10..90, múltiplo de 10>` (por defecto 50; error sin `--method mixed`).

### Nombre de archivo

- Los nombres de salida no llevan hoy marca de método; Mixto tampoco.

## Comprobaciones

- Con intensidad 50, cada byte del resultado es la media de los dos resultados por separado (±1 por redondeo); con 10 y 90, el peso correspondiente. En NV12 y en RGBA.
- VSR y Generativo: mismos argumentos y mismos bytes que antes.
- Velocidad de Mixto frente a Generativo, por consola, en 640×360 a 4x y 720×1280 a 2x, con y sin 60 fps.
- Vista previa de Mixto: se genera, y cambia al mover la intensidad.
- Cancelar en mitad de un video Mixto no deja procesos ni archivos.
- Mixto deshabilitado con su motivo cuando la entrada pasa de 2048, o falta el modelo.

## Sin comprobar todavía

- Que VSR admita ejecutarse en un hilo auxiliar distinto en cada fotograma dentro de la tubería real (en la prueba suelta funcionó).
- El coste de Mixto con fotogramas añadidos: tres trabajos de GPU a la vez.

## A decisión de quien lo construya

- Nombres internos.
- Si el hilo auxiliar de VSR es uno fijo por trabajo o uno por fotograma, según lo que mida mejor.
