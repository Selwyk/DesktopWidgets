# Decisiones

- 2026-11-14: .NET 10/WPF porque el host ya incluye SDK 10.0.404 y runtime. Sin Electron, servicios ni telemetría. No se instala software.
- Interop COM propio y acotado frente a NAudio: necesitamos solo enumerador, propiedades y endpoint volume; evita paquetes/restauraciones externas. Coste: validar firmas COM y ciclos de vida con pruebas reales, mantener referencia al SDK oficial.
- WinForms NotifyIcon incluido en WindowsDesktop para bandeja; evita otra dependencia.
- Una instancia por usuario/sesión, ninguna MainWindow funcional. ShutdownMode OnExplicitShutdown. Cerrar una barra cambia solo su visibilidad persistida.
- Predeterminados eConsole de render/capture (el dispositivo multimedia de Windows). No cambiar el predeterminado; no sustituir automáticamente por el dispositivo de comunicaciones de Teams.
- Micro: indicar solo mute de endpoint, no mute de Teams/Discord ni actividad/físico. V0.1 de lectura para micro: sin control hasta validar fiabilidad del hardware. Cuando la API no responde, Desconocido/No disponible/No compatible.
- V0.1: persistencia JSON versión 1; versión 0 migra añadiendo listas separadas. Versión futura desconocida se preserva y se abre en modo de configuración no escribible, evitando destrucción silenciosa. Backup y cuarentena de archivos dañados.
- La plantilla Luces queda vacía: selección explícita del usuario, sin estados ficticios ni autoalta.
- Publicación local x64 dependiente del runtime disponible; documentar alternativa autónoma sin descargar ni instalar dependencias sin autorización.
- La aplicación de estilos WPF a subclases de Window es explícita; un estilo implícito para Window no basta para heredar el tema en ventanas derivadas. Los TextBlock heredan el color de su contenedor para conservar contraste en ComboBox/ListBox claros.
- Los límites de ventana usan el área útil del monitor actual y su DPI; contenidos grandes tienen desplazamiento. La prueba de viewport reducido es sintética y no equivale a dos monitores físicos.
- Reintentar solo endpoints fallidos evita interrumpir una entrada/salida saludable cuando falta el otro dispositivo. Los callbacks de cambio de dispositivo solicitan reasignación completa.

Referencias oficiales consultadas: [Core Audio endpoints](https://learn.microsoft.com/en-us/windows/win32/coreaudio/endpoint-volume-controls), [notificaciones de dispositivo](https://learn.microsoft.com/en-us/windows/win32/api/mmdeviceapi/nn-mmdeviceapi-immnotificationclient), [publicación .NET](https://learn.microsoft.com/en-us/dotnet/core/deploying/).

## V0.2 — 2026-11-15

- HA usa APIs oficiales REST/WebSocket mediante librerías de .NET, sin dependencias de terceros. Un proveedor por host, arquitectura inyectable y estados observables que permite ampliar dominios en el futuro; solo luces implementadas ahora.
- Autenticación primero, suscripción antes del snapshot y orden temporal por entidad. Reconexión asíncrona; audio y gestor independientes. Sin acceso a Hue ni cambios de red/automatizaciones.
- DPAPI CurrentUser, credencial ligada a URI, JSON sin token. HTTPS conserva validación de certificados; HTTP requiere confiar en la red local. No seguir redirects ni usar proxy del sistema con la credencial.
- Clic de luz informativo por defecto; alternancia opt-in por instancia. Las acciones son explícitas, sin optimismo engañoso. Intensidad usa Aplicar para evitar ráfagas al mover slider y permitir uso por teclado. Color se difiere: opcional en el encargo, requeriría elegir espacios/capacidades y recargar la UI.
- Compacta Auto = solo icono para luces; los demás indicadores conservan icono y valor. Las tres presentaciones están disponibles en el editor; la expandida conserva los controles y textos necesarios.
- Config V2 aditiva con rollback V1 conservado. Los perfiles y las credenciales se mantienen fuera del repositorio y de los paquetes.
- Pruebas técnicas con simulador local, WPF, DPAPI y lectura de Core Audio. La guía de Home Assistant incluye cuatro comprobaciones breves para cada instalación real.

Referencias: [WebSocket oficial](https://developers.home-assistant.io/docs/api/websocket/), [REST oficial](https://developers.home-assistant.io/docs/api/rest/), [capacidad de luces](https://developers.home-assistant.io/docs/core/entity/light/), [DPAPI](https://learn.microsoft.com/windows/win32/api/dpapi/nf-dpapi-cryptprotectdata).

## DW-005.3 — 2026-11-22

- Los avisos se navegan por entidades relevantes y se editan en el formulario existente. Se conserva el esquema V6 y la independencia respecto a las barras: eliminar un indicador o una barra nunca elimina sus reglas.
- Una campana abre la entidad directamente, con las mismas reglas desde cualquier vista o barra. El contador ofrece sus miembros; la conexión no tiene una entidad propia. Los borradores de barras se usan para el ámbito contextual sin persistirlos al guardar avisos.
- El filtro «Con avisos configurados» es global y recuerda el ámbito al desactivarse. Incluye reglas desactivadas y entidades ausentes. «Otras entidades» reutiliza el selector jerárquico y muestra selecciones explícitas y reglas sin indicador, evitando otro catálogo completo.
- Un único diálogo conserva los borradores entre accesos. Guardar avisa a todos los editores solo después del éxito; los cambios de disponibilidad no reemplazan los campos en edición. No se cambia el motor de eventos, las prioridades ni las rutas de credenciales.

## DW-006 — 2026-11-22

- Monitorización de Proxmox exclusivamente mediante el proveedor HA compartido. Se amplían perfiles compuestos, registro, presentación y señales existentes; no se incorpora otro transporte ni acciones de administración.
- Relaciones por dispositivo/padre y funciones por claves de integración. Se admiten los metadatos oficiales y custom reconocidos. La coincidencia de nombres no crea asociaciones. Un candidato ambiguo requiere elección explícita y cada dispositivo conserva una fuente global de estado.
- «Solo informar» es la expectativa inicial y nunca crea reglas. Las expectativas y vínculos se comparten; alias, colores y métrica compacta se configuran por indicador y vista. Una máquina detenida de forma prevista no es un error.
- Las incidencias de sistemas se confirman con espera local configurable y reloj monotónico antes de alimentar el motor global. Se conservan las reglas anteriores, su intervalo y los efectos. La pérdida de HA no genera una caída física, y la base inicial/reconectada es silenciosa.
- Se conserva V6 con campos opcionales, sin migración destructiva. CPU/memoria/disco se presentan con unidades verificables; los umbrales quedan como ampliación posterior. No se habilitan entidades, no se consulta Proxmox directamente y no se registra historia mientras la aplicación está cerrada.

Referencias de semántica: [integración oficial](https://www.home-assistant.io/integrations/proxmoxve/), [entidades oficiales](https://github.com/home-assistant/core/blob/dev/homeassistant/components/proxmoxve/entity.py), [integración custom](https://github.com/dougiteixeira/proxmoxve), [claves de sensores custom](https://github.com/dougiteixeira/proxmoxve/blob/master/custom_components/proxmoxve/sensor.py).

## DW-006.2 — 2026-12-08

- La instantánea inicial se pide por WebSocket (`get_states`). Con una entidad no serializable, Home Assistant la omite en esa respuesta, mientras que `GET /api/states` falla entero y dejaba la aplicación sin entidades. REST se mantiene solo para las acciones de iluminación.
- Los fallos de conexión se anotan en `errors.log` una vez por causa, más la recuperación. Solo se escriben mensajes propios o el tipo de excepción, nunca token, dirección ni estados.
- Se reconoce el dominio `proxmoxve_custom` (integración custom 6.0+) igual que `proxmoxve`.
