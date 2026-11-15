# Home Assistant · Guía breve V0.2

1. Abre tu Home Assistant. En tu perfil → **Seguridad** → **Tokens de acceso de larga duración**, crea uno para Desktop Widgets y cópialo. Utiliza un usuario con los permisos necesarios para ver/controlar las luces. [Autenticación oficial](https://www.home-assistant.io/docs/authentication/).
2. En Desktop Widgets: bandeja o ⋯ → **Home Assistant…**. Activa la conexión, escribe la dirección exacta (por ejemplo `http://homeassistant.local:8123/`) y pega el token en el campo protegido. Pulsa **Guardar y conectar**. No pegues el token en chats, JSON ni informes.
3. Editor → elige una barra → **Home Assistant · luces individuales** → Compacta/Expandida/Ambas → **Elegir luces…**. Busca, marca las deseadas, usa la selección y guarda las barras. Se guardan por `entity_id`. El catálogo no añade nada automáticamente. Puedes mezclar luces con audio.
4. En cada lista puedes ordenar, quitar y asignar alias. **Elegir / cambiar luces** remapea una luz o define el conjunto del contador. El catálogo general permite añadir contador y conexión. La presentación afecta a la compacta; Auto usa solo icono para cada luz.

El clic de una luz compacta es informativo. Para accionarla, selecciona su instancia en el editor y cambia el comportamiento a **Alternar encendido / apagado**, o usa las acciones explícitas del menú derecho. En expandida: botón on/off e intensidad cuando se soporta; pulsa **Aplicar** para enviarla. Un error no se representa como éxito. El estado desconocido o desconectado deshabilita las acciones.

**Credenciales.** El token queda cifrado bajo el directorio de datos, `secrets/ha-<hash de URI>.bin`, mediante DPAPI para el usuario actual de Windows. No se escribe en `settings.json` ni logs. Un campo de token vacío conserva el del mismo servidor; cambiar URL requiere su propia credencial. Para desactivar conexión, desmarca la casilla y guarda. Para reemplazar/revocar, crea uno nuevo, guárdalo y revoca el antiguo en HA. Una copia de la carpeta puede contener un backup cifrado anterior; tampoco es portable a otro usuario/equipo. Procesos con acceso a tu sesión pueden leer tu memoria: protege tu cuenta.

**Red.** Solo se contacta la URL configurada, sin Hue directo ni descubrimiento. Las redirecciones se bloquean; introduce el destino correcto. HTTPS valida el certificado de forma normal. HTTP transmite el token sin cifrar por tu red; usa únicamente una red de confianza o HTTPS con certificado válido. La aplicación no abre puertos, instala certificados ni configura acceso remoto. No configures una URL de un tercero.

**Errores.** “Token rechazado” requiere corregir permisos/token y volver a guardar; no se reintenta indefinidamente con credenciales rechazadas. Con fallo de red se reconecta automáticamente. Las luces pasan a `?`, conservan su selección y no aceptan comandos; audio continúa. `!` significa que HA informa “unavailable”. Un contador `?/N` está desconectado; `x/N ?` contiene alguna entidad desconocida/no disponible. Las entidades eliminadas siguen guardadas y pueden remapearse desde el editor.

**Compatibilidad.** V0.2 migra la configuración V0.1 al guardar y conserva `settings.json.v1-*.bak`. Para volver a V0.1, sal completamente y restaura esa copia con nombre `settings.json`, conservando primero la V2. Extrae el ZIP completo; requiere .NET Desktop Runtime 10 x64. Las luces que HA exponga como grupos también son entidades `light.*`; elige las individuales si quieres control por bombilla.

**Límites:** color no implementado; solo on/off e intensidad cuando se anuncia. Las pruebas técnicas usan un simulador REST/WebSocket. Comprueba la integración con tus dispositivos mediante los pasos siguientes.

La validación breve de una instalación consiste en estas cuatro comprobaciones:

1. Configurar la conexión y ver tus luces en el catálogo.
2. Cambiar una luz desde HA y observar el icono actualizarse.
3. Añadir dos luces a una barra compacta y guardar.
4. Habilitar el control de una luz y probarlo desde el widget.

No hace falta repetir DPI, reinicios de Windows ni desconexiones físicas de V0.1.
