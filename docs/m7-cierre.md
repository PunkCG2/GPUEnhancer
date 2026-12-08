# M7 — Cierre: idiomas (español, inglés y portugués de Brasil)

Fecha: 2026-11-20. Equipo: RTX 5070 Ti 16 GB, driver 621.14.
Plan: `docs/superpowers/plans/2026-11-20-m7-idiomas.md`.

## Alcance

Opción B: se traducen la ventana y los mensajes del motor. El núcleo en C++ y la consola (`gpuenh.exe`) no se traducen.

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

## Fallo de pruebas dependiente del orden (resuelto)

Al correr toda la batería de la app, cinco pruebas del servicio fallaban a veces con `No se pudo crear la función VSR (NGX 0xBAD0000B)`.

**Síntoma medido.** Dependía del orden de las clases, que xunit elige al azar: con las pruebas de ventana antes que las de servicio, VSR fallaba siempre; al revés, nunca.

**Causa.** Las pruebas de ventana cargan `App.xaml` para tener los estilos y el tema. Eso crea un objeto `App`, y WPF llama a `App.OnStartup` desde el bucle de mensajes. Resultado: el programa entero arrancaba dentro del proceso de pruebas, con su ventana en pantalla, los ajustes reales del usuario y un segundo núcleo nativo. NGX admite una sola inicialización por proceso; con dos, la creación de VSR falla.

**Cómo se encontró.**
1. Registro detallado de NGX (variable `GPUENH_NGX_LOG`, añadida al núcleo para esto): dos inicializaciones, una con la carpeta `…pp` del servicio de pruebas y otra con la carpeta base del proceso.
2. Bisección por pasos: hilo STA, ventana WPF simple, `MediaElement` y render por software no lo provocan. Cargar `App.xaml` y poner en marcha el bucle de mensajes, sí.
3. Prueba que lo demuestra: tras alojar los recursos aparecía una segunda ventana en pantalla (`Left = 286`).

**Corrección.** `App.ResourcesOnly`: quien solo quiere los recursos de `App.xaml` lo activa y `OnStartup` no arranca el programa. Las pruebas de ventana lo activan. Prueba nueva: `Hosting_the_resources_does_not_start_the_program`.

**Verificación.** El orden de las clases queda fijo, con las de ventana primero: el orden que antes fallaba siempre. Así 3 de 3 pasadas de la combinación y la batería completa en verde. La app real no estaba afectada (crea un solo núcleo) y sigue arrancando y previsualizando igual.

**Sin explicar.** Por qué no apareció en M5 y M6, donde las pruebas de ventana ya cargaban `App.xaml`. El commit anterior a la ventana traducible también falla hoy, así que M7 no lo introdujo.

**Efecto colateral que desaparece.** Cada pasada de las pruebas de ventana abría la ventana real de la app en pantalla y leía `settings.json` del usuario. Ya no.

## Pruebas

Ejecutadas por el modelo principal tras el último cambio:

| Conjunto | Resultado |
|---|---|
| Nativas del núcleo (GPU real) | 48 de 48 |
| Lógica pura de la app | 104 de 104 |
| Motor | 251 de 251 |
| App (GPU real) | 147 de 147 |
| Consola (GPU real) | 87 de 87 |

Total: 637. Sin procesos sueltos.

## Comprobación visual

Ventana capturada en español, inglés y portugués, en horizontal y en vertical, más una fila con error del motor en portugués.

## Límites y pendientes

- **Portugués:** el catálogo de la ventana se revisó por muestreo y el del motor no se revisó. El inglés de ambos se leyó completo. Conviene que lo lea un hablante nativo.
- **Mensajes del motor en español:** los números mantienen el punto decimal.
- **Avisos generados por el servicio** (audio recodificado, tasa normalizada) quedan en el idioma en que se produjeron; no se retraducen al cambiar de idioma. Tampoco el texto de un error ya mostrado.
- **Línea de uso de la autoprueba** (`--selftest`): no menciona `--lang`.
- **Vista vertical:** la línea de datos del archivo bajo la vista previa sigue saliendo recortada en parte.
- **Sin comprobar:** tema claro, cambio de idioma con el ratón sobre el selector real, segundo monitor.

## Proceso

Tres subagentes Haiku (motor y lógica de la app en paralelo; después la ventana). Revisión, correcciones de la verificación, diagnóstico y corrección del fallo de orden e informe, por el modelo principal.
