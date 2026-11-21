namespace DesktopWidgets.Core;

public enum EntityIcon { Sensor, DoorOpen, DoorClosed, Shield, Alarm, Bell, Unknown, Television, Washer }
public sealed record EntityStateChoice(string Value, string Label);
public sealed record EntityDisplay(string Name, string State, string Availability, EntityIcon Icon, string Color,
    DateTimeOffset? ChangedAt, EntityOccurrence? Occurrence, bool IsEvent, bool IsDoorbell, string ChangeLabel = "Último cambio")
{
    public string Tooltip(string? id, DateTimeOffset now)
    {
        var lines = new List<string> { Name };
        if (id != null && id != Name) lines.Add(id);
        lines.Add(State);
        lines.Add(Availability);
        lines.Add(ChangeLabel + " · " + TimeText(ChangedAt, now));
        if (IsEvent)
        {
            var label = IsDoorbell ? "Última llamada" : "Último evento";
            lines.Add(label + (Occurrence?.Type is { } type ? " (" + type + ")" : "") + " · " + TimeText(Occurrence?.Timestamp, now));
        }
        return string.Join('\n', lines);
    }

    private static string TimeText(DateTimeOffset? value, DateTimeOffset now)
    {
        if (value is not { } time || time == default) return "Fecha desconocida";
        var formatted = time.LocalDateTime.ToString("g");
        if (time > now) return formatted + " · Tiempo transcurrido desconocido";
        return formatted + " · hace " + DeviceTime.FormatDuration(now - time);
    }
}

public static class EntityPresentation
{
    private static readonly IReadOnlyList<EntityStateChoice> AlarmStates = Array.AsReadOnly<EntityStateChoice>(
    [
        new("disarmed", "Desarmada"), new("armed_home", "Armada en casa"), new("armed_away", "Armada fuera de casa"),
        new("armed_night", "Armada en modo noche"), new("armed_vacation", "Armada en modo vacaciones"),
        new("armed_custom_bypass", "Armada con exclusiones"), new("arming", "Armándose"), new("disarming", "Desarmándose"),
        new("pending", "Pendiente"), new("triggered", "ALARMA DISPARADA")
    ]);
    private static readonly Dictionary<string, (string On, string Off)> BinaryLabels = new(StringComparer.Ordinal)
    {
        ["battery"] = ("Batería baja", "Batería normal"), ["battery_charging"] = ("Cargando", "Sin cargar"),
        ["carbon_monoxide"] = ("CO detectado", "Sin CO"), ["cold"] = ("Frío", "Normal"),
        ["connectivity"] = ("Conectado", "Desconectado"), ["door"] = ("Abierta", "Cerrada"),
        ["garage_door"] = ("Abierta", "Cerrada"), ["gas"] = ("Gas detectado", "Sin gas"),
        ["heat"] = ("Calor", "Normal"), ["light"] = ("Luz detectada", "Sin luz"),
        ["lock"] = ("Desbloqueado", "Bloqueado"), ["moisture"] = ("Humedad detectada", "Seco"),
        ["motion"] = ("Movimiento detectado", "Sin movimiento"), ["moving"] = ("En movimiento", "Detenido"),
        ["occupancy"] = ("Ocupado", "Libre"), ["opening"] = ("Abierto", "Cerrado"),
        ["plug"] = ("Enchufado", "Desenchufado"), ["power"] = ("Con alimentación", "Sin alimentación"),
        ["presence"] = ("Presente", "Ausente"), ["problem"] = ("Problema detectado", "Sin problemas"),
        ["running"] = ("En marcha", "Detenido"), ["safety"] = ("Inseguro", "Seguro"),
        ["smoke"] = ("Humo detectado", "Sin humo"), ["sound"] = ("Sonido detectado", "Sin sonido"),
        ["tamper"] = ("Manipulación detectada", "Sin manipulación"), ["update"] = ("Actualización disponible", "Al día"),
        ["vibration"] = ("Vibración detectada", "Sin vibración"), ["window"] = ("Abierta", "Cerrada")
    };
    public const string ActiveColor = "#FFC857", InactiveColor = "#8DE1B3";
    public const string ActiveColorSetting = "active_color", InactiveColorSetting = "inactive_color";

    public static bool IsColor(string? color) => color is { Length: 7 } && color[0] == '#'
        && color.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;

    public static IReadOnlyList<EntityStateChoice> KnownStates(EntityDomain? domain, string? deviceClass) => domain switch
    {
        EntityDomain.Alarm => AlarmStates,
        EntityDomain.Light => [new("on", "Encendida"), new("off", "Apagada")],
        EntityDomain.BinarySensor => BinaryStates(deviceClass),
        EntityDomain.MediaPlayer => DevicePresentation.MediaStates,
        _ => []
    };

    private static IReadOnlyList<EntityStateChoice> BinaryStates(string? deviceClass)
    {
        var (on, off) = BinaryLabels.GetValueOrDefault(deviceClass ?? "", ("Activado", "Desactivado"));
        return [new("on", on), new("off", off)];
    }

    public static EntityDisplay Describe(HomeAssistantViewState snapshot, WidgetInstance widget)
    {
        var id = HomeAssistantWidgetSettings.GetIndicatorId(widget);
        var observation = id == null ? null : snapshot.Entities.GetValueOrDefault(id);
        var domain = HomeEntityCatalog.Domain(id);
        var name = widget.Alias.Length > 0 ? widget.Alias : id == null ? "Selecciona una entidad" : HomeEntityCatalog.Name(snapshot, id);
        var deviceClass = observation?.Details?.DeviceClass;
        var isEvent = domain == EntityDomain.Event;
        var doorbell = isEvent && deviceClass == "doorbell";
        var connected = snapshot.Connection == HomeAssistantConnectionState.Connected;
        var available = connected && observation?.Available == true;
        var state = observation?.Value;
        var availability = !connected ? "Home Assistant · " + HomeAssistantPresentation.ConnectionText(snapshot.Connection)
            : available ? "Disponible" : state == "unavailable" || observation == null ? "No disponible" : "Disponibilidad sin confirmar";
        var label = !connected || state == "unavailable" || observation == null ? "No disponible" : "Estado desconocido";
        var icon = domain == EntityDomain.MediaPlayer ? EntityIcon.Television : EntityIcon.Unknown;
        var color = "#A1AAB8";
        if (available)
        {
            label = KnownStates(domain, deviceClass).FirstOrDefault(x => x.Value == state)?.Label ?? state ?? label;
            switch (domain)
            {
                case EntityDomain.Alarm:
                    icon = state == "triggered" ? EntityIcon.Alarm : EntityIcon.Shield;
                    color = state switch
                    {
                        "triggered" => "#FF6577", "disarmed" => "#8DE1B3",
                        "arming" or "disarming" or "pending" => "#FFC857", _ => "#9ECDFF"
                    };
                    break;
                case EntityDomain.BinarySensor:
                    if (state is "on" or "off")
                    {
                        var on = state == "on";
                        icon = deviceClass is "door" or "garage_door" or "opening" or "window"
                            ? on ? EntityIcon.DoorOpen : EntityIcon.DoorClosed : EntityIcon.Sensor;
                        var custom = widget.Settings.GetValueOrDefault(on ? ActiveColorSetting : InactiveColorSetting);
                        color = IsColor(custom) ? custom! : on ? ActiveColor : InactiveColor;
                    }
                    break;
                case EntityDomain.Event:
                    icon = EntityIcon.Bell;
                    color = "#9ECDFF";
                    label = observation?.Occurrence is { } occurred
                        ? (doorbell ? "Última llamada" : "Último evento" + (occurred.Type is { } kind ? " · " + kind : ""))
                            + " · " + occurred.Timestamp.LocalDateTime.ToString("g")
                        : doorbell ? "Sin llamadas conocidas" : "Sin eventos conocidos";
                    break;
                case EntityDomain.Sensor:
                    icon = EntityIcon.Sensor;
                    color = "#9ECDFF";
                    if (HomeDeviceProjection.Get(observation, "unit_of_measurement") is { } unit) label += " " + unit;
                    break;
            }
        }
        return new(name, label, availability, icon, color, observation?.Details?.ChangedAt, observation?.Occurrence, isEvent, doorbell);
    }
}
