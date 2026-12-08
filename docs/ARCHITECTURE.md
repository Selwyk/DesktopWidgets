# Arquitectura

`DesktopWidgets.Core`: configuración versionada, validación, almacenamiento atómico con backup, catálogo, plantillas, ciclo de vida lógico y proveedor observable inyectable. Sin referencias UI ni hardware.

`DesktopWidgets.Audio`: interoperabilidad Core Audio, un hilo MTA propietario de todos los objetos COM; los callbacks solo encolan trabajo. Notificación de volumen/mute y dispositivo, rebind y reintento espaciado cuando falla. No graba sonido ni abre streams de captura.

`DesktopWidgets.App`: WPF, bandeja WinForms, instancia única por sesión y usuario, ventanas pares sin Owner y cierre explícito. Selector/editor accesibles desde todas las barras y bandeja. Suscripciones UI se liberan al cerrar. Mensajes de sistema corrigen monitores/DPI. Una segunda ejecución avisa a la primera mediante evento local.

`DesktopWidgets.Tests`: ejecutor de pruebas sin paquetes; pruebas de contratos, persistencia y proveedor con doble. `DesktopWidgets.WindowsTests`: WPF real y Core Audio de solo lectura, sin controlar el escritorio ni cambiar audio. Artefactos aislados bajo el repositorio.

## Bocetos (DIP, escala pequeña)

```text
compacta horizontal, ~290 × 40
╭────────────────────────────────────╮
│ ⠿  🔊 42%    🎙 Abierto     ▾  ⋯  │
╰────────────────────────────────────╯
expandida: misma cabecera, controles debajo
╭────────────────────────────────────╮
│ ⠿  Audio                   ▴  ⋯  │
│ 🔊 Altavoces…           [Silenciar]│
│ ━━━━━━━━━●━━━━━━━━━━━━        42% │
│ 🎙 Micrófono…             Abierto │
╰────────────────────────────────────╯
vertical, ~124 × 100, crece según contenido
╭──────────────╮
│ ⠿     ▾  ⋯  │
│ 🔊 42%       │
│ 🎙 Abierto   │
╰──────────────╯
```

Las vistas tienen listas independientes de instancias de widget con ID, tipo y alias. Un panel expandido se mantiene dentro del área útil: si no cabe debajo, sube. Posiciones persistidas en píxeles físicos con monitor identificado y tamaño acotado al restaurar; WPF presenta y mide en DIP. El tamaño final depende del contenido y escala.

En 0.5.1, `SourceInitialized` sitúa el HWND en el monitor destino antes de medir. `Loaded`, `ContentRendered`, cambios de tamaño, DPI y área de trabajo reaplican geometría y Z order sin activar. Las solicitudes de layout se agrupan en el dispatcher, sin esperas ni sondeo. `SetWindowPos` utiliza `HWND_TOPMOST`/`HWND_NOTOPMOST` y `SWP_NOACTIVATE`, incluso cuando la propiedad WPF ya tiene el valor deseado. [Contrato de SetWindowPos](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-setwindowpos).

JSON V6 añade `PlacementAnchor` opcional: interfaz del monitor, área útil y DPI de referencia. Las coordenadas V1–V5 conservan su significado físico. Cuando cambia el monitor o DPI se recupera el desplazamiento relativo en DIP; se acota la ventana visible sin reemplazar la posición preferida. Solo el arrastre completado por el usuario captura nuevas coordenadas; una barra sin posición inicial captura su primera ubicación válida. El cierre no captura geometría transitoria. `BarManager.Update` conserva el ancla actual frente a borradores antiguos. El identificador de interfaz puede cambiar con hardware/controladores; en ese caso se elige el área más cercana. [Identificación de monitores](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-enumdisplaydevicesa), [DPI del HWND](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-getdpiforwindow).

`EntitySelection` conserva el orden y la expansión manual de cada categoría. Las búsquedas proyectan los resultados sin alterar esa expansión. «Seleccionadas» y los checkboxes leen la misma selección; no generan módulos adicionales. El editor aplica el delta por vista, preserva instancias retenidas y rechaza indicadores duplicados. En «Ambas vistas», las diferencias anteriores se conservan: las selecciones nuevas se añaden a ambas y las desmarcadas se quitan de ambas.

En 0.5.2, `EntityRegistryCatalog` es un snapshot en memoria de entidades, dispositivos y áreas. El receptor WebSocket existente serializa consultas y suscripciones por ID y conserva estados intercalados en la cola existente. Las respuestas rechazadas o incompatibles producen metadatos parciales; no invalidan una conexión de estados válida. Hay fallback de `list_for_display` al listado completo. Los eventos de actualización invalidan la caché y se agrupan durante su lectura; la reconexión y el cambio de servidor reemplazan los registros. No se añade otro socket ni un sondeo periódico.

`EntityHierarchy` proyecta tres agrupaciones utilizando IDs de registro como claves. Aplica el área explícita de entidad antes de heredar la del dispositivo, también cuando referencia un área desconocida. Puede seguir un padre explícito de dispositivo con protección contra ciclos. Omite niveles intermedios unitarios conservando el contexto en búsquedas y tooltips. Cada nodo mantiene IDs únicos de descendientes para contadores estables; la búsqueda poda ramas sin cambiar los totales originales.

`EntityPickerWindow` conserva la expansión por clave y modo y proyecta solo filas visibles en un ListBox jerárquico con `VirtualizingStackPanel` y reciclaje. `EntityTreeRowView` crea controles para esas filas, sin miles de checkboxes ocultos. Las actualizaciones de estado conservan el árbol cuando no cambian nombres ni registros. La selección usa el mismo modelo ordenado de 0.5.1 y no introduce cambios al esquema de configuración V6. [Campos oficiales del registro compacto](https://github.com/home-assistant/developers.home-assistant/blob/master/docs/api/websocket.md).

## Home Assistant

`DesktopWidgets.HomeAssistant`: transporte REST y WebSocket desacoplado de WPF y hardware. `AppHost` posee un único `IHomeAssistantProvider` inyectable; todas las barras/pickers observan snapshots inmutables. El protocolo se suscribe a `state_changed` antes de pedir `get_states` por WebSocket (REST queda para las acciones); conserva eventos en cola y descarta cambios anteriores a la versión conocida. Las bajas mantienen una marca temporal para impedir resurrección por mensajes antiguos. Autenticación fallida detiene reintentos hasta reconfigurar; otros fallos reintentan con espera progresiva 1–30 s. Keepalive detecta conexiones silenciosas.

Las acciones se serializan por entidad. Se usa `light.turn_on/turn_off` (con `brightness_pct` opcional), nunca `POST api/states`. La UI conserva el último estado confirmado, muestra pendiente y solo considera éxito si REST/evento confirma el objetivo dentro de 12 s y HTTP no rechaza la solicitud. La reconfiguración cancela acciones y descarta respuestas de una generación anterior. El proveedor no publica estado optimista ni expone el token en sus snapshots.

`DpapiCredentialStore` protege tokens con DPAPI CurrentUser y entropía de aplicación. Un archivo cifrado por URI bajo `secrets/` evita enviar una credencial de otro servidor; configuración JSON solo guarda dirección/habilitado. HTTP y WebSocket comparten un handler sin redirects, proxy, cookies ni bypass TLS. Se limita el tamaño de mensajes a 8 MB y la profundidad JSON; los errores de servidor no se copian a logs ni UI. El token existe en memoria mientras la conexión lo necesita y queda sujeto a la seguridad de la sesión de Windows.

Las barras guardan `entity_id` por indicador o `entity_ids` para el conjunto del contador, y conservan `click_action` para luces. El catálogo usa las proyecciones de `light`, `binary_sensor`, `alarm_control_panel`, `event`, `media_player` y `sensor` de la conexión existente. Cada alta es explícita. Los indicadores de sensor, alarma, evento y reproductor comparten un módulo de solo lectura. Las suscripciones UI y los temporizadores se liberan al cerrar. Los eventos de ambos proveedores se agrupan en una actualización de dispatcher por barra.

`DesktopWidgets.HomeAssistantTests`: Kestrel en loopback y credenciales sintéticas prueban el transporte HTTP/WebSocket real, errores, reconexión y acciones. `WindowsTests` añade DPAPI nativo, catálogo/editor y dos barras con proveedor doble. Son simulaciones HA, no validación de dispositivos reales.

## Indicadores y avisos de entidad

El proveedor compartido proyecta la misma respuesta WebSocket `get_states` y la suscripción `state_changed` como una instantánea base y un flujo ordenado de observaciones. La vista de luces conserva sus datos y confirmaciones REST. El motor en Core decide avisos a partir de los cambios WebSocket para procesar una sola vez las transiciones que también trae la respuesta REST de una acción. Al perder la conexión descarta el contexto de comparación. La siguiente instantánea vuelve a establecer la base en silencio.

Los indicadores leen `last_changed` para la antigüedad del estado y `last_updated` para ordenar versiones. Para eventos, la fecha de ocurrencia se toma del valor de estado. El tooltip calcula el tiempo con un temporizador local de un segundo activo mientras se muestra. Un cambio de atributos puede actualizar el nombre sin alterar el último cambio de estado. [Objeto de estado de Home Assistant](https://www.home-assistant.io/docs/configuration/state_object/).

`EntityEventEngine` compara valores disponibles, diferencia pérdida y recuperación, descarta actualizaciones viejas o repetidas y usa tiempo monotónico para el intervalo mínimo por regla (de 1 a 3600 s). El adaptador de `event.*` extrae la fecha de cada ocurrencia y su `event_type`. Las ocurrencias del mismo tipo con fecha distinta conservan su identidad. La primera observación de cada entidad fija la base y la recuperación de disponibilidad no activa una ocurrencia almacenada. [Contrato de las entidades event de Home Assistant](https://contributors.home-assistant.io/core/entities/event/).

`NotificationEffects` recibe el flujo una vez, agrupa efectos pendientes por entidad y selecciona el sonido de mayor prioridad de cada lote. Un único reproductor multimedia WPF admite interrupción por una prioridad superior y limita cada clip a 30 s. Los errores se registran por tipo de sonido con mensajes controlados. Un pulso por entidad sincroniza el resaltado entre barras. Finaliza por tiempo o se cancela al desconectar o guardar ajustes. [API de reproducción de WPF](https://learn.microsoft.com/en-us/dotnet/api/system.windows.media.mediaplayer?view=windowsdesktop-10.0).

JSON V6 mantiene `NotificationsEnabled` y `NotificationRules` fuera de las barras. Cada condición se identifica por entidad, disparador y filtros pertinentes. El intervalo es independiente por condición. Las migraciones aditivas conservan copias V1–V5 antes del reemplazo atómico. Se reutilizan los cuatro WAV originales y el soporte para WAV/MP3 locales.

Desde 0.5.3, `NotificationNavigation` proyecta entidades de la barra actual, de todas las barras o de selecciones explícitas del catálogo jerárquico. Las vistas compacta y expandida se unen por `entity_id`; los contadores aportan sus miembros. El filtro de reglas configuradas opera globalmente e incluye entidades ausentes. No consulta HA ni mantiene otro catálogo: lee la instantánea y los nombres de `HomeEntityCatalog`.

`AppHost` mantiene un único editor de avisos con borradores globales. Los accesos contextuales seleccionan la entidad y los generales conservan el ámbito y la búsqueda mientras siga abierto. El editor de barras aporta copias de sus borradores para calcular los ámbitos sin guardarlos. Tras un guardado correcto, un evento actualiza las campanas de los editores sin reconstruir sus controles; un fallo revierte la configuración y no anuncia cambios. Los cambios de HA actualizan nombres y disponibilidad mediante dispatcher sin sustituir el formulario en edición. La lista de entidades virtualiza sus controles. El motor, las suscripciones de eventos, los efectos y la persistencia V6 conservan sus rutas existentes.

### Dispositivos compuestos

`HomeDevices` guarda perfiles opcionales por ID principal, con los vínculos por función y la validez temporal de las lecturas. Los colores y el texto compacto son ajustes de cada indicador. La proyección corre en serie junto al motor preexistente, indexa los vínculos por entidad de origen y reevalúa los principales afectados por el mismo flujo REST/WebSocket. La presentación y las reglas capturan la misma proyección. Las señales derivadas llegan al motor como ocurrencias del ID principal, y luz, alarma y demás entidades conservan su feed normal.

El transporte extrae solo atributos escalares admitidos de reproductores y sensores. La proyección separa alimentación y reproducción, y mantiene una referencia de encendido mientras el estado de alimentación siga confirmado. La lavadora combina señales explícitas y un estado terminal tras actividad conocida. Las señales del mismo ciclo se agrupan hasta que el siguiente ciclo o el rearme explícito del único proveedor de finalización permiten volver a avisar. Los perfiles se aplican sobre una base silenciosa.

El tiempo de estado, el tiempo de alimentación, el último valor de duración y una hora prevista tienen referencias distintas. La interfaz calcula localmente la antigüedad y la validez de las estimaciones. El progreso se calcula únicamente a partir de una duración inicial y una restante válidas y compatibles. Los indicadores usan un solo widget por dispositivo lógico, con un único resaltado por ID principal.

### Sistemas Proxmox (0.6.0)

`HomeDeviceProfile` añade tipos Nodo/VM/LXC y vínculos de CPU, memoria, disco, uptime y copias. Conserva `HomeDevices`, el ID principal y JSON V6 con campos opcionales de expectativa, confirmación, miembros y semántica de fracciones. Los perfiles anteriores conservan sus valores y comportamiento. `HomeDeviceProjection` utiliza el mismo índice de dependencias y flujo serializado para producir señales de sistemas; `EntityEventEngine` mantiene su implementación y sigue decidiendo las reglas globales y el intervalo mínimo.

`ProxmoxSystems.Discover` une exclusivamente por `device_id`, reconoce modelos y claves semánticas del registro y utiliza el padre explícito para ofrecer huéspedes. Se admiten claves de la integración oficial y de la variante custom observada; una clave desconocida exige selección manual. No se analizan nombres descriptivos ni `entity_id` para correlacionar métricas. Si hay varios candidatos, el usuario elige. Los demás indicadores de un mismo dispositivo reutilizan la fuente global elegida para evitar incidencias duplicadas por sensores alternativos.

El registro de dispositivos conserva modelo y `via_device_id` (con compatibilidad para el campo anterior). Si el listado compacto contiene `proxmoxve`, se enriquece con las claves semánticas del listado completo mediante el mismo WebSocket. Una respuesta incompleta conserva las entradas compactas y sus áreas; errores de metadatos no invalidan los estados. Esta lectura ocurre al cargar o invalidar la caché, nunca al expandir una rama o renderizar un indicador.

La confirmación se mide con `TimeProvider` monotónico. Un temporizador local de un segundo procesa candidatos pendientes sin llamadas de red. Los cambios de atributos y de métricas no reinician el plazo. Una incidencia confirmada produce una sola ocurrencia y, al volver a un estado conocido sin incidencia, una recuperación. Desconectar, reconectar o cambiar un perfil establece una base silenciosa y descarta pendientes; no se reproduce historia ausente. Estado inicial anómalo no genera parada ni recuperación inventadas. Las reglas anteriores de estado/disponibilidad conservan sus disparadores originales.

`ProxmoxWindow` configura perfiles globales y preferencias locales del indicador. El nodo selecciona fuentes y expectativas por huésped; las listas virtualizan controles. `ProxmoxPresentation` lee la instantánea existente, oculta métricas inválidas y diferencia conexión perdida, desconocido, no disponible y estado explícito de no respuesta. Los porcentajes necesitan unidad o confirmación manual de fracción; los tamaños conservan unidad y uptime requiere duración con unidad o fecha válida. No se añade un cliente Proxmox, credenciales, llamadas de control ni almacenamiento histórico.

## Mute de entrada V0.3

El botón del micrófono compacto y el estado en la vista expandida llaman al proveedor de audio. La flecha de la cabecera conserva su propio botón. El backend serializa lectura, escritura y verificación del mute de captura en el hilo MTA, y descarta una orden en cola si la vinculación ha cambiado. WPF muestra los valores publicados después de leer el endpoint y señala los rechazos de escritura o el modo de solo lectura. [IAudioEndpointVolume::SetMute](https://learn.microsoft.com/en-us/windows/win32/api/endpointvolume/nf-endpointvolume-iaudioendpointvolume-setmute).
