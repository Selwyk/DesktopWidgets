# Desktop Widgets · 0.2.0

Aplicación nativa Windows de barras flotantes independientes. Todas pueden abrir otras; cerrar una conserva las demás y la bandeja. Audio real de Windows compartido entre barras. Home Assistant compartido mediante REST/WebSocket, con luces individuales como iconos compactos. Luces empieza vacía: tú eliges las entidades.

## Requisitos y ejecución

Windows 11 x64 y **.NET Desktop Runtime 10 x64**. Desarrollo con SDK .NET 10 (probado con 10.0.404). Audio funciona sin servidor ni Internet; las luces requieren tu servidor Home Assistant. Sin paquetes NuGet de terceros. No tiene telemetría ni instalador. No cambia el arranque de Windows.

```powershell
dotnet build DesktopWidgets.sln -c Release
& ./src/DesktopWidgets.App/bin/Release/net10.0-windows/DesktopWidgets.exe
```

La ejecución normal muestra Audio sin robar el foco. Arrastra por ⠿; ▾ expande y ▴ contrae. Clic en volumen compacto alterna mute; rueda sobre él cambia volumen de dos en dos. En expandida hay slider y mute de salida. El micro informa solo del **endpoint**: Teams/Discord, uso activo y mute físico no expuesto son desconocidos. No hay control de micro; los detalles están en el tooltip y en ⓘ.

Desde ⋯ o clic derecho se abre el selector, editor, orientación y opción siempre visible. Desde cualquier barra puedes crear/abrir otra, sin duplicar ventanas existentes. Plantillas Audio, Luces y Mi escritorio son configuraciones iniciales: puedes mezclar cualquiera de los módulos disponibles. Luces no tiene datos ficticios. Las listas compacta y expandida se editan y ordenan por separado. El editor conserva borradores al cambiar entre barras y aplica todas al guardar; cerrar el editor descarta borradores no guardados.

El alias sustituye el título visible del módulo y permanece fijo al cambiar dispositivo; el tooltip muestra el nombre real actual. El nombre del micrófono corresponde a Entrada de Windows y puede ser distinto del dispositivo de salida.

Bandeja: doble clic abre selector; menú permite editar y **Salir completamente**. Cerrar todas las barras mantiene el proceso y la bandeja. Una segunda ejecución con el mismo directorio de datos avisa a la instancia existente.

## Configuración

`%LOCALAPPDATA%/DesktopWidgets/settings.json`, versión 2 (migra V0.1 conservando barras, IDs, listas, alias y posición; crea una copia inmutable `settings.json.v1-*.bak` antes del primer guardado). IDs estables, nombre, monitor, coordenadas físicas, orientación, escala pequeña/normal/grande, siempre visible y contenidos por vista. La vista pequeña conserva fuente de 13 px de referencia WPF (DIP); Windows aplica DPI. El tamaño compacto medido con dos indicadores es 272 × 42 DIP horizontal y 124 × 98 DIP vertical en escala pequeña.

Guardado diferido y atómico con `.bak`; JSON dañado se conserva como `.corrupt-*` y se recupera backup/default con aviso. Versiones futuras se protegen en modo de solo lectura. Ante error de guardado se muestra aviso y los cambios quedan en memoria; comprobar `errors.log` local (rotación 256 KB, sin tokens ni payloads de audio). Los endpoints ausentes/desconocidos se muestran explícitamente.

Para ejecutar con datos aislados:

```powershell
& ./src/DesktopWidgets.App/bin/Release/net10.0-windows/DesktopWidgets.exe --data-dir "$PWD/artifacts/manual-data"
```

Los perfiles de pruebas y sus copias de seguridad son locales y no forman parte del repositorio ni del ZIP. Al ejecutar normalmente se usa tu configuración de LocalAppData; V0.2 migra una configuración V0.1 al guardar, conservando una copia previa.

## Pruebas y distribución

```powershell
powershell -NoProfile -File ./scripts/Verify.ps1
powershell -NoProfile -File ./scripts/Verify.ps1 -Package
```

Ejecuta pruebas core, simulador REST/WebSocket en loopback y WPF de ventanas propias invisibles; genera renders y métricas bajo `artifacts/v02/`. El ejecutor de protocolo necesita el runtime ASP.NET Core 10 incluido con el SDK; la aplicación solo requiere Desktop Runtime 10. Prueba Core Audio de solo lectura; **no cambia volumen/mute reales**. El ejecutor devuelve código distinto de cero ante fallo y no requiere framework de tests externo. `dotnet test` no sustituye este comando.

`-Package` genera `artifacts/DesktopWidgets-0.2.0-win-x64.zip` y carpeta `artifacts/publish/v0.2.0-win-x64/`, sin instalar nada. Extraer el ZIP completo y ejecutar `DesktopWidgets.exe`; requiere el runtime indicado. La publicación es local, no una subida a ningún servicio. Alternativa autónoma, cuando se autorice obtener los runtime packs oficiales: `dotnet publish src/DesktopWidgets.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true`; no fue ejecutada porque el entorno no tiene esos packs y el encargo restringe operaciones externas. No activar trimming en WPF.

## Home Assistant

Desde la bandeja, ⋯ o Editor → Home Assistant → Conexión: introduce la URL y el token. El token se protege mediante DPAPI para tu usuario de Windows, fuera del JSON y de los logs. No hay descubrimiento ni configuración de acceso remoto. Consulta la [guía de conexión y token](docs/HOME-ASSISTANT.md).

Editor → elegir barra → Home Assistant → elegir Compacta, Expandida o Ambas → Elegir luces. Busca y marca entidades; guarda las barras. Puedes asignar alias, cambiar orden, remapear `entity_id`, quitar módulos o elegir presentación. No se añaden luces automáticamente. Cada vista tiene sus propias instancias.

La luz compacta usa **un icono** por defecto: bombilla amarilla encendida, gris apagada, `!` no disponible y `?` desconocida/sin conexión. El tooltip muestra nombre real, estado y conexión. El clic muestra información; habilita **Alternar encendido / apagado** individualmente en el editor si lo deseas. Clic derecho ofrece Encender/Apagar. La vista expandida permite on/off e intensidad cuando se soporta: mueve el regulador y pulsa **Aplicar**. Solo se representa el estado confirmado por HA; ante error se conserva ese estado y se informa del fallo. El contador cuenta únicamente el conjunto seleccionado; `?` avisa de estados que faltan.

Una conexión sirve a todas las barras. Audio sigue operativo cuando HA falta o se reconecta. No hay integración directa con Hue ni control de color en esta versión.

## Alcance de las pruebas

Las pruebas automatizadas usan un **simulador local** de Home Assistant, WPF real con ventanas invisibles, DPAPI con credenciales sintéticas y un sondeo de Core Audio de solo lectura. No requieren tus credenciales ni accionan dispositivos de tu instalación. La [guía](docs/HOME-ASSISTANT.md) propone cuatro comprobaciones breves para validar una instalación real. Topmost no garantiza superposición sobre fullscreen exclusivo ni escritorio seguro.

[Arquitectura](docs/ARCHITECTURE.md) · [Decisiones](docs/DECISIONS.md) · [Guía de Home Assistant](docs/HOME-ASSISTANT.md).

## Contenido del repositorio

Se versionan código, solución/proyectos, pruebas, scripts y documentación de uso/arquitectura. `.gitignore` excluye compilaciones (`bin/`, `obj/`), cachés (`.tools/`), paquetes y salidas de pruebas (`artifacts/`), registros, capturas, expedientes de trabajo (`work/`), informes internos y configuración/credenciales personales.

Después de clonar, `scripts/Verify.ps1 -Package` reconstruye los binarios, ejecuta las pruebas y genera el ZIP. Los perfiles, contratos e informes internos se conservan únicamente en el equipo original y no se distribuyen con el código.
