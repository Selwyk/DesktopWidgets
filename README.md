# Desktop Widgets · 0.6.4

Aplicación nativa Windows de barras flotantes independientes. Todas pueden abrir otras. Cerrar una conserva las demás y la bandeja. Audio de Windows y conexión con Home Assistant compartidos entre barras. Puedes mostrar luces, sensores, alarmas, eventos, televisores y lavadoras.

## Requisitos y ejecución

Windows 11 x64 y **.NET Desktop Runtime 10 x64**. Desarrollo con SDK .NET 10 (probado con 10.0.404). Audio funciona sin servidor ni Internet. Los indicadores domésticos requieren tu servidor Home Assistant. Sin paquetes NuGet de terceros. No tiene telemetría ni instalador. No cambia el arranque de Windows.

```powershell
dotnet build DesktopWidgets.sln -c Release
& ./src/DesktopWidgets.App/bin/Release/net10.0-windows/DesktopWidgets.exe
```

La ejecución normal muestra Audio sin robar el foco. Arrastra por ⠿ y usa ▾ o ▴ para expandir o contraer. El clic en volumen compacto alterna el mute y la rueda cambia el volumen de dos en dos. En la vista expandida hay un regulador y un botón de mute de salida. Pulsa **Abierto** o **Silenciado** para alternar el mute del dispositivo de entrada de Windows en cualquiera de las dos vistas. El estado cambia tras la lectura de Core Audio. El tooltip y ⓘ explican el alcance del control y la disponibilidad del dispositivo.

Desde ⋯ o clic derecho se abre el selector, editor, orientación y opción siempre visible. Desde cualquier barra puedes crear/abrir otra, sin duplicar ventanas existentes. Plantillas Audio, Luces y Mi escritorio son configuraciones iniciales: puedes mezclar cualquiera de los módulos disponibles. Luces no tiene datos ficticios. Las listas compacta y expandida se editan y ordenan por separado. El editor conserva borradores al cambiar entre barras y aplica todas al guardar; cerrar el editor descarta borradores no guardados.

El alias sustituye el título visible del módulo y permanece fijo al cambiar dispositivo; el tooltip muestra el nombre real actual. El nombre del micrófono corresponde a Entrada de Windows y puede ser distinto del dispositivo de salida.

Bandeja: doble clic abre selector; menú permite editar y **Salir completamente**. Cerrar todas las barras mantiene el proceso y la bandeja. Una segunda ejecución con el mismo directorio de datos avisa a la instancia existente.

## Configuración

`%LOCALAPPDATA%/DesktopWidgets/settings.json`, versión 6. Migra perfiles V1–V5 al guardar y conserva la copia original como `settings.json.vN-*.bak`. La posición se guarda en coordenadas físicas junto al monitor, su identificador de dispositivo cuando está disponible, área de trabajo y DPI. La restauración utiliza el DPI del destino y recupera desplazamientos relativos si cambia la pantalla; un ajuste interno para mantener la barra visible no sustituye la posición guardada. El tamaño se calcula a partir del contenido, orientación, vista y escala de interfaz. La vista pequeña conserva la fuente de referencia de 13 DIP y Windows aplica el DPI. El tamaño compacto medido con dos indicadores es 272 × 42 DIP horizontal y 124 × 98 DIP vertical en escala pequeña.

Guardado diferido y atómico con `.bak`; JSON dañado se conserva como `.corrupt-*` y se recupera backup/default con aviso. Versiones futuras se protegen en modo de solo lectura. Ante error de guardado se muestra aviso y los cambios quedan en memoria; comprobar `errors.log` local (rotación 256 KB, sin tokens ni payloads de audio). Los endpoints ausentes/desconocidos se muestran explícitamente.

Para ejecutar con datos aislados:

```powershell
& ./src/DesktopWidgets.App/bin/Release/net10.0-windows/DesktopWidgets.exe --data-dir "$PWD/artifacts/manual-data"
```

Los perfiles de pruebas y sus copias de seguridad son locales. La ejecución normal usa el perfil de LocalAppData y ejecuta el guardado de la configuración al salir completamente.

## Pruebas y distribución

```powershell
powershell -NoProfile -File ./scripts/Verify.ps1
powershell -NoProfile -File ./scripts/Verify.ps1 -Package
```

Ejecuta pruebas core, simulador REST/WebSocket en loopback y WPF con ventanas invisibles. Genera resultados, renders y métricas bajo `artifacts/v064/`. El ejecutor de protocolo necesita el runtime ASP.NET Core 10 incluido con el SDK. La aplicación requiere Desktop Runtime 10. La suite reproduce clips sintéticos a volumen bajo y consulta Core Audio en modo de solo lectura. El ejecutor devuelve un código distinto de cero en caso de fallo.

`-Package` genera localmente `artifacts/DesktopWidgets-0.6.4-win-x64.zip` y `artifacts/publish/v0.6.4-win-x64/`. Extrae el ZIP completo con la carpeta `Sounds` y ejecuta `DesktopWidgets.exe` con el runtime indicado.

El ZIP utiliza una lista cerrada de archivos de ejecución, sonidos y documentación de producto. Excluye símbolos de depuración, configuración personal, informes locales y otros archivos regenerables. El código fuente no incluye los directorios `bin`, `obj`, `artifacts` ni los expedientes locales de `work`.

## Home Assistant

Desde la bandeja, ⋯ o Editor → Home Assistant → Conexión: introduce la URL y el token. El token se protege mediante DPAPI para tu usuario de Windows, fuera del JSON y de los logs. No hay descubrimiento ni configuración de acceso remoto. Consulta la [guía de conexión y token](docs/HOME-ASSISTANT.md).

En **Editor → Home Assistant**, elige la barra y la vista, pulsa **Elegir entidades…**, filtra por dominio o busca por nombre o `entity_id`, marca las entidades y guarda las barras. Puedes asignar alias, cambiar el orden, sustituir una entidad, quitar indicadores y ajustar la presentación compacta. Cada vista tiene sus propias instancias. El selector permite agrupar por Tipo → Área → Dispositivo, por Área → Tipo → Dispositivo o por Integración → Tipo → Área → Dispositivo. Utiliza los registros reales de Home Assistant; el área asignada directamente a una entidad tiene prioridad. Cuando faltan datos muestra «Sin área», «Sin dispositivo» o «Sin integración». Cada nodo muestra entidades y seleccionadas. Los niveles intermedios que no añaden opciones se omiten o combinan. Puedes desplegar varias pulsando sus cabeceras; la búsqueda encuentra nombres, IDs, áreas, dispositivos e integraciones, abre temporalmente las ramas coincidentes y al borrarla recupera los despliegues anteriores. Los nombres largos se ajustan en varias líneas y los tooltips muestran el contexto y el ID completo. El catálogo virtualiza las filas visibles y desplegar ramas no consulta Home Assistant. «Seleccionadas» permite quitar entidades y conserva su orden. «Ambas vistas» añade nuevas selecciones y elimina las desmarcadas en las dos vistas; conserva las diferencias previas entre ellas y los alias de los módulos retenidos. Una entidad no se añade dos veces a la misma vista.

La luz compacta usa **un icono** por defecto: bombilla amarilla encendida, gris apagada, `!` no disponible y `?` desconocida/sin conexión. El tooltip muestra nombre real, estado y conexión. El clic muestra información; habilita **Alternar encendido / apagado** individualmente en el editor si lo deseas. Clic derecho ofrece Encender/Apagar. La vista expandida permite on/off e intensidad cuando se soporta: mueve el regulador y pulsa **Aplicar**. Solo se representa el estado confirmado por HA; ante error se conserva ese estado y se informa del fallo. El contador cuenta únicamente el conjunto seleccionado; `?` avisa de estados que faltan.

Los sensores binarios, alarmas y eventos son indicadores de solo lectura. La vista compacta muestra un icono de forma predeterminada y la expandida añade el estado. Los sensores de apertura usan iconos distintos al abrir y cerrar. Puedes editar sus colores por vista. Mantén el cursor sobre un indicador para consultar estado, disponibilidad, último cambio y, en un evento, la última ocurrencia. Audio sigue operativo durante una desconexión de Home Assistant.

Los televisores y las lavadoras también son de solo lectura. En el editor, selecciona el módulo y abre **Configurar dispositivo…** para vincular fuentes auxiliares. En la vista compacta puedes activar **Mostrar tiempo en la vista compacta**. Los tiempos se muestran cuando hay una referencia suficiente. La lavadora puede mostrar programa, estimación de fin, progreso y error según las lecturas disponibles. [Configuración de televisores y lavadoras](docs/HOME-ASSISTANT.md#televisores-lavadoras-y-sensores).

### Avisos de entidades

En el editor de barras, pulsa la **campana** de un elemento Home Assistant para abrir directamente sus reglas. Funciona en ambas vistas y conserva los cambios de la barra sin guardar. El tooltip distingue **Sin reglas**, **Desactivadas** y el número de reglas activas y totales. El contador de luces permite elegir entre sus integrantes; el módulo de conexión no representa una entidad y tiene la campana deshabilitada.

**Avisos de entidades…** está disponible en la configuración de Home Assistant y en la bandeja. Desde el editor o el menú de una barra, comienza en **En esta barra**, con la unión de ambas vistas sin duplicados. Desde la configuración general comienza en **En mis barras**, con las entidades de todas las barras. **Otras entidades → Buscar entidad…** reutiliza el selector jerárquico para configurar avisos sin añadir indicadores. Puedes buscar por nombre o `entity_id` dentro del ámbito. **Con avisos configurados** muestra todas las entidades con reglas, incluidas las desactivadas, sin indicador o no encontradas; al quitar el filtro se recupera el ámbito anterior.

Usa **Añadir regla** para dar efectos distintos a transiciones de la misma entidad. Puedes activar cada regla, elegir uno de los cuatro sonidos incluidos o un WAV/MP3 local y configurar el parpadeo. **Guardar** aplica los cambios globalmente a todos los accesos; cerrar sin guardar los descarta. Añadir un indicador no crea avisos y quitarlo o borrar una barra conserva sus reglas. Una entidad ausente permanece editable como **No encontrada** o **Entidad no disponible**.

**Probar sonido** y **Probar parpadeo** permiten ajustar los efectos desde el editor. El parpadeo aparece en los indicadores visibles de la entidad; las reglas sin indicador también pueden generar sonido. Para pausar los avisos automáticos y cancelar los efectos activos, desmarca **Activar avisos de Desktop Widgets** y guarda. La pausa global se refleja en el recuento de reglas activas.

El intervalo mínimo predeterminado es de 5 segundos por regla. El parpadeo inicial dura 3 segundos con ciclos de 800 ms. Los sonidos se reproducen de uno en uno. Una prioridad superior puede interrumpir la anterior y los avisos omitidos no se encolan. Conserva el archivo personalizado en la ubicación elegida para que siga disponible después de reiniciar.

### Proxmox y sistemas supervisados

En el editor de barras, elige las vistas de destino y pulsa **Monitorización → Proxmox…**. Selecciona un dispositivo detectado o utiliza **Elegir estado manualmente…** con el selector jerárquico. Confirma si es un nodo, VM QEMU o LXC y qué entidad representa su estado. Si hay varios estados o fuentes de una métrica, selecciona el correcto. Los vínculos proceden del dispositivo y las claves semánticas del registro, nunca de nombres parecidos.

CPU, memoria, disco, uptime e información de copias son opcionales. Una métrica vinculada se muestra cuando es válida. Las fuentes con `%` se conservan como porcentajes; una fracción sin unidad solo se convierte si confirmas explícitamente que expresa 0–1. Los tamaños mantienen su unidad. Una copia «en curso» no acredita que la anterior haya terminado correctamente.

Un nodo puede resumir sus **sistemas seleccionados** y mostrar una lista en la vista expandida. Seleccionar huéspedes no añade todos sus sensores como indicadores independientes. También puedes añadir cada VM o LXC por separado. Cada vista conserva su presentación, alias, colores y métrica compacta; usa **Configurar dispositivo…** para editar los vínculos globales. Elige una sola fuente de estado por sistema; se reutiliza en sus demás indicadores.

Cada sistema tiene una expectativa: **solo informar** (predeterminada), **debe estar encendida** o **debe estar apagada**. En la lista del nodo puedes configurar la expectativa y la espera de cada huésped. Una parada prevista no se califica como incidencia. Esto no cambia el estado real de la máquina ni crea reglas automáticamente.

Los ámbitos de avisos de barras incluyen también los huéspedes seleccionados en el nodo, aunque no tengan un indicador individual. Su configuración permanece accesible al quitar el indicador del nodo mediante **Con avisos configurados**.

Tras guardar, abre la campana y elige una condición **confirmada**: parada o inicio inesperado según la expectativa, pérdida de disponibilidad, nodo sin respuesta o recuperación de una incidencia confirmada. La espera configurable de 1–3600 segundos (30 de inicio) filtra pérdidas breves. Las reglas anteriores de estado/disponibilidad conservan su comportamiento sin esta espera. Se reutilizan sonidos, parpadeos, prioridades e intervalos; las reglas sobreviven al borrado de indicadores y barras.

Una VM con sensor binario solo distingue ejecución y parada. Pausa y suspensión solo se muestran si el estado textual lo expresa. **No disponible**, **estado desconocido** y **conexión HA perdida** no demuestran una caída física. La primera carga y cada reconexión establecen una referencia silenciosa; la aplicación no reconstruye incidentes ocurridos mientras estaba cerrada. No ofrece acciones de control, históricos ni umbrales de métricas en esta entrega. [Guía de Proxmox](docs/HOME-ASSISTANT.md#proxmox).

## Alcance de las pruebas

Las pruebas automatizadas usan un simulador local de Home Assistant, WPF con ventanas invisibles, DPAPI con credenciales sintéticas y un sondeo de Core Audio de solo lectura. Topmost está sujeto a los límites del modo de pantalla completa exclusivo y del escritorio seguro.

[Arquitectura](docs/ARCHITECTURE.md) · [Decisiones](docs/DECISIONS.md) · [Guía de Home Assistant](docs/HOME-ASSISTANT.md).

## Contenido del repositorio

Se versionan código, solución/proyectos, pruebas, scripts y documentación de uso/arquitectura. `.gitignore` excluye compilaciones (`bin/`, `obj/`), cachés (`.tools/`), paquetes y salidas de pruebas (`artifacts/`), registros, capturas, expedientes de trabajo (`work/`), informes internos y configuración/credenciales personales.

Después de clonar, `scripts/Verify.ps1 -Package` reconstruye los binarios, ejecuta las pruebas y genera el ZIP. Los perfiles, contratos e informes internos se conservan únicamente en el equipo original y no se distribuyen con el código.
