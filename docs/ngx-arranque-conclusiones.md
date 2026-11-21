# Prueba de riesgo: arranque de NGX

Fecha: 2026-11-20. Equipo: RTX 5070 Ti 16 GB, driver 621.14.
Origen: bloque 3 del análisis general de optimización. Código: `spikes/ngx_init/`.

## Pregunta

Crear una sesión del núcleo con VSR cuesta entre 2,3 y 3 s. Lo paga cada proceso que escala: la app una vez al arrancar, la consola en cada orden. ¿Se puede acortar?

## Resultado

**No, desde nuestro código.** Todo el tiempo está dentro de `NVSDK_NGX_D3D11_Init`, en el núcleo de NGX que instala el driver. No se cambió nada en el producto.

## Mediciones

Un proceso nuevo por medida:

| Paso | Tiempo |
|---|---|
| Buscar el adaptador | 10 ms |
| `D3D11CreateDevice` | 175 a 197 ms |
| `NVSDK_NGX_D3D11_Init` | 2350 a 2620 ms |
| `GetCapabilityParameters` | 0 ms |
| Leer `VSR.Available` | 0 ms |
| Crear la función VSR (720p a 1440p) | 80 a 96 ms |
| Liberar y cerrar | 30 a 36 ms |

## Qué hace NGX en esos 2,4 s

Con el registro detallado y marcas de milisegundos: unas 13 esperas de entre 165 y 200 ms cada una. NGX recorre todas sus funciones (DLSS, DLSS-G, DLSS-D, eliminación de ruido, etc.), aunque la app solo use VSR. Por cada una:

- comprueba si hay una configuración que la sustituya (la espera está entre "doesn't exist in embedded search path" y "app ships no … snippet and has no override enabled");
- carga y valida las bibliotecas que encuentra en la carpeta del driver.

Además reúne datos del sistema para telemetría dos veces (unos 170 ms cada vez) y lanza su actualizador cuatro veces.

## Alternativas probadas

| Alternativa | Resultado |
|---|---|
| No pedir capacidades (`AllocateParameters` en vez de `GetCapabilityParameters`) | Sin efecto: pedir capacidades ya costaba 0 ms. Además `VSR.Available` deja de poder leerse. |
| Inicializar con identificador de proyecto (`Init_with_ProjectID`) | Sin mejora: 2660 a 2890 ms. |
| Cerrar NGX y volver a iniciarlo en el mismo proceso | La segunda vez tarda lo mismo: 2330 ms. No hay caché dentro del proceso. |
| Opciones de `NVSDK_NGX_FeatureCommonInfo` | Solo admite rutas de búsqueda y registro. No hay opción para limitar las funciones ni para desactivar el actualizador o la telemetría. |

Corrección al análisis general: allí se estimó "hasta 1 o 2 s" de ganancia evitando la consulta de capacidades. La estimación era errónea; esa consulta no cuesta nada.

## No probado

- Cambiar los perfiles del driver de NVIDIA para la app (el registro muestra `NvAPI_DRS_FindApplicationByName -166`: la app no tiene perfil). Es configuración del sistema del usuario y no se toca.
- Otros drivers u otras GPU. Solo se midió en este equipo.

## Qué queda como mitigación

Ya está hecho en hitos anteriores:

- La app crea el núcleo en segundo plano tras mostrar la ventana y lo reutiliza para todo.
- Los trabajos sin escalado y los auxiliares de FRUC no inicializan NGX (M6): 26 ms en vez de 2,3 s.

Lo único que evitaría el coste en la consola es un proceso residente que mantenga el núcleo vivo entre órdenes. No se recomienda: complica mucho el producto para ahorrar 2,4 s por orden.
