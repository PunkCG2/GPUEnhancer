# M7 — Cierre: idiomas (español, inglés y portugués de Brasil)

Fecha: 2026-11-20. Equipo: RTX 5070 Ti 16 GB, driver 621.14.
Plan: `docs/superpowers/plans/2026-11-20-m7-idiomas.md`.

## Alcance

Opción B: se traducen la ventana y los mensajes del motor. El núcleo en C++ y la consola (`rtxenh.exe`) no se traducen.

## Qué se hizo

1. **Catálogo del motor** (`EngineText`): 110 claves en los tres idiomas. Las excepciones del motor llevan además un detalle técnico sin traducir (`EngineException.TechnicalDetail`).
2. **Catálogo de la app** (`Localizer` y `Strings`): 128 claves en los tres idiomas (94 de la ventana, 28 de servicio y autoprueba, 6 de comprobación de la carpeta del lote).
3. **Ventana traducible.** Todos los textos del XAML son enlaces al localizador. Selector de idioma en la cabecera; el cambio se aplica al momento, sin reiniciar.
4. **Idioma inicial:** el guardado en `settings.json`; si no hay, el de Windows (`es-*` español, `pt-*` portugués, el resto inglés). `--lang es|en|pt-BR` lo fuerza para una ejecución y no se guarda.
5. **Números según el idioma:** `1,5x` en español y portugués, `1.5x` en inglés.
6. **Lo que no cambia con el idioma:** las carpetas `Video` e `Img` y las etiquetas de los nombres de archivo.

Cambiar de idioma no toca los ajustes, la selección ni un lote en marcha. Hay pruebas para cada caso.

## Correcciones durante la verificación

1. **Motivos de la carpeta del lote solo en español.** `BatchOutputPlanner` tenía seis textos fijos. Ahora salen del localizador.
2. **Cabecera solapada en vertical.** El texto de la GPU pisaba el selector de idioma. La cabecera es ahora una rejilla: el texto se recorta con puntos suspensivos y se lee completo al pasar el ratón.
3. **Fila de vista previa en vertical:** mínimo de 344 a 360 px.
4. **`{loc:T}` no funcionó.** La extensión de marcado propia prevista en el plan hacía fallar la carga de la ventana. Se sustituyó por un enlace estándar al indizador del localizador.

## Fallo de pruebas dependiente del orden

Al correr toda la batería de la app, cinco pruebas del servicio fallaban a veces con `No se pudo crear la función VSR (NGX 0xBAD0000B)`.

Medido:

| Orden dentro del proceso de pruebas | Resultado |
|---|---|
| Pruebas de ventana (WPF) antes que las de servicio | VSR falla siempre |
| Pruebas de servicio antes que las de ventana | Pasa siempre |

xunit elige el orden de las clases al azar, de ahí que pareciera intermitente. No lo causa M7: el commit anterior a la ventana traducible (`eaa4640`) falla igual, 4 de 8 pasadas. En M5 y M6 no se observó.

Qué se hizo: un ordenador de colecciones (`GpuFirstOrderer`) corre primero las clases que crean VSR. Con él, 6 de 6 pasadas de la combinación y la batería completa en verde.

Qué no se sabe: la causa. La app real también abre su ventana antes de crear VSR y no falla (comprobado con una vista previa de imagen tras detectar el problema). El orden fijo evita el fallo en las pruebas pero no lo explica.

## Pruebas

Ejecutadas por el modelo principal tras el último cambio:

| Conjunto | Resultado |
|---|---|
| Nativas del núcleo (GPU real) | 48 de 48 |
| Lógica pura de la app | 104 de 104 |
| Motor | 251 de 251 |
| App (GPU real) | 146 de 146 |
| Consola (GPU real) | 87 de 87 |

Total: 636. Sin procesos sueltos.

## Comprobación visual

Ventana capturada en español, inglés y portugués, en horizontal y en vertical, más una fila con error del motor en portugués.

## Límites y pendientes

- **Portugués:** el catálogo de la ventana se revisó por muestreo y el del motor no se revisó. El inglés de ambos se leyó completo. Conviene que lo lea un hablante nativo.
- **Mensajes del motor en español:** los números mantienen el punto decimal.
- **Avisos generados por el servicio** (audio recodificado, tasa normalizada) quedan en el idioma en que se produjeron; no se retraducen al cambiar de idioma. Tampoco el texto de un error ya mostrado.
- **Línea de uso de la autoprueba** (`--selftest`): no menciona `--lang`.
- **Vista vertical:** la línea de datos del archivo bajo la vista previa sigue saliendo recortada en parte.
- **Sin comprobar:** tema claro, cambio de idioma con el ratón sobre el selector real, segundo monitor.
- **Fallo de VSR tras abrir ventanas en el proceso de pruebas:** sin causa conocida (apartado anterior).

## Proceso

Tres subagentes Haiku (motor y lógica de la app en paralelo; después la ventana). Revisión, correcciones de la verificación, diagnóstico del fallo de orden e informe, por el modelo principal.
