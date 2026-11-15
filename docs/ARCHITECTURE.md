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

## Home Assistant V0.2

`DesktopWidgets.HomeAssistant`: transporte REST y WebSocket desacoplado de WPF y hardware. `AppHost` posee un único `IHomeAssistantProvider` inyectable; todas las barras/pickers observan snapshots inmutables. El protocolo se suscribe a `state_changed` antes del GET `api/states`; conserva eventos en cola y descarta cambios anteriores a la versión conocida. Las bajas mantienen una marca temporal para impedir resurrección por mensajes antiguos. Autenticación fallida detiene reintentos hasta reconfigurar; otros fallos reintentan con espera progresiva 1–30 s. Keepalive detecta conexiones silenciosas.

Las acciones se serializan por entidad. Se usa `light.turn_on/turn_off` (con `brightness_pct` opcional), nunca `POST api/states`. La UI conserva el último estado confirmado, muestra pendiente y solo considera éxito si REST/evento confirma el objetivo dentro de 12 s y HTTP no rechaza la solicitud. La reconfiguración cancela acciones y descarta respuestas de una generación anterior. El proveedor no publica estado optimista ni expone el token en sus snapshots.

`DpapiCredentialStore` protege tokens con DPAPI CurrentUser y entropía de aplicación. Un archivo cifrado por URI bajo `secrets/` evita enviar una credencial de otro servidor; configuración JSON solo guarda dirección/habilitado. HTTP y WebSocket comparten un handler sin redirects, proxy, cookies ni bypass TLS. Se limita el tamaño de mensajes a 8 MB y la profundidad JSON; los errores de servidor no se copian a logs ni UI. El token existe en memoria mientras la conexión lo necesita y queda sujeto a la seguridad de la sesión de Windows.

JSON V2 añade conexión HA, presentación Auto/IconOnly/IconAndValue/ValueOnly y settings `entity_id`, `entity_ids`, `click_action`. Migración V1 aditiva y copia inmutable V1 previa al primer reemplazo. El contador usa una lista explícita de IDs. El catálogo filtra `light.*`; no hay autoalta ni dependencia de fabricante. Las suscripciones UI se liberan al cerrar. Los eventos de ambos proveedores se agrupan en una actualización de dispatcher por barra.

`DesktopWidgets.HomeAssistantTests`: Kestrel en loopback y credenciales sintéticas prueban el transporte HTTP/WebSocket real, errores, reconexión y acciones. `WindowsTests` añade DPAPI nativo, catálogo/editor y dos barras con proveedor doble. Son simulaciones HA, no validación de dispositivos reales.
