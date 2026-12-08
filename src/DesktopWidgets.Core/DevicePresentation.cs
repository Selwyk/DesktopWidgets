namespace DesktopWidgets.Core;

public sealed record DeviceDisplayDetails(string Text, string? Compact, double? Progress);

public static class DevicePresentation
{
    public const string ShowTimeSetting = "show_device_time", StandbyColorSetting = "standby_color";
    public const string TvOnColor = "#8DE1B3", TvOffColor = "#A1AAB8", TvStandbyColor = "#FFC857";
    public static IReadOnlyList<EntityStateChoice> MediaStates { get; } = Array.AsReadOnly<EntityStateChoice>(
    [
        new("on", "Encendido"), new("off", "Apagado"), new("playing", "En reproducción"), new("paused", "En pausa"),
        new("idle", "Encendido · inactivo"), new("standby", "En espera"), new("buffering", "Cargando")
    ]);
    public static IReadOnlyList<EntityStateChoice> WasherStates { get; } = Array.AsReadOnly<EntityStateChoice>(
    [
        new("off", "Apagada"), new("idle", "Inactiva"), new("powered", "Encendida · fase desconocida"), new("washing", "Lavando"), new("paused", "Pausada"),
        new("completed", "Finalizada"), new("error", "Error")
    ]);
    public static string SignalLabel(string value) => ProxmoxSystems.Signals.Contains(value) ? ProxmoxSystems.SignalLabel(value) : value switch
    {
        HomeDeviceProjection.PowerOn => "Encendido confirmado", HomeDeviceProjection.PowerOff => "Apagado confirmado",
        HomeDeviceProjection.CycleCompleted => "Fin de lavado", HomeDeviceProjection.DeviceError => "Error de lavadora", _ => value
    };

    public static EntityDisplay Apply(EntityDisplay fallback, WidgetInstance widget, HomeDeviceReading reading)
    {
        var state = reading.Observation.Value;
        var states = reading.IsWasher ? WasherStates : MediaStates;
        var label = states.FirstOrDefault(choice => choice.Value == state)?.Label ?? (state switch
        {
            "unavailable" => "No disponible", null or "unknown" => "Estado desconocido",
            _ when reading.IsWasher => "Estado desconocido", _ => state
        });
        var availability = reading.Observation.Available ? "Disponible"
            : reading.PowerFromLink ? "Reproductor no disponible · alimentación según sensor"
            : fallback.Availability;
        var color = reading.IsWasher ? state switch
        {
            "washing" => "#9ECDFF", "paused" => "#FFC857", "completed" => "#8DE1B3", "error" => "#FF6577", _ => TvOffColor
        } : state == "standby" ? Color(widget, StandbyColorSetting, TvStandbyColor) : reading.Power switch
        {
            true => Color(widget, EntityPresentation.ActiveColorSetting, TvOnColor),
            false => Color(widget, EntityPresentation.InactiveColorSetting, TvOffColor),
            _ => TvOffColor
        };
        return fallback with
        {
            State = label, Availability = availability, Icon = reading.IsWasher ? EntityIcon.Washer : EntityIcon.Television,
            Color = color, ChangeLabel = "Último cambio de la entidad principal"
        };
    }

    public static DeviceDisplayDetails Details(HomeDeviceReading reading, DateTimeOffset now)
    {
        var items = new List<string>();
        string? compact = null;
        double? progress = null;
        if (!reading.IsWasher)
        {
            if (reading.Power is { } power)
            {
                var state = power ? "Encendido" : "Apagado";
                if (reading.PowerChangedAt is { } at && at != default && now >= at)
                {
                    var duration = DeviceTime.FormatDuration(now - at);
                    items.Add(state + " desde hace " + duration);
                    if (power) compact = duration;
                }
                else items.Add(state + " · hora del cambio desconocida");
            }
            if (reading.Observation.Available && reading.Power != false)
            {
                Add(items, "Fuente", HomeDeviceProjection.Get(reading.Observation, "source"));
                Add(items, "Aplicación", HomeDeviceProjection.Get(reading.Observation, "app_name") ?? HomeDeviceProjection.Get(reading.Observation, "app_id"));
                var channel = HomeDeviceProjection.Get(reading.Observation, "media_channel");
                if (channel == null && HomeDeviceProjection.Get(reading.Observation, "media_content_type") == "channel")
                    channel = HomeDeviceProjection.Get(reading.Observation, "media_title");
                Add(items, "Canal", channel);
            }
            return new(string.Join('\n', items), compact, null);
        }

        Add(items, "Programa", reading.Course);
        Add(items, "Detalle del error", reading.Error);
        if (reading.CompletionAt is { } completed && completed != default)
            Add(items, "Finalización registrada", completed.LocalDateTime.ToString("g"));
        var active = reading.Observation.Value is "washing" or "paused";
        if (!active) return new(string.Join('\n', items), null, null);
        var fresh = reading.RemainingReadAt is { } readAt && now >= readAt
            && now - readAt <= TimeSpan.FromMinutes(reading.FreshMinutes);
        var remaining = reading.Remaining;
        if (remaining.Kind == DeviceTimeKind.Duration)
        {
            var duration = DeviceTime.FormatDuration(remaining.Duration);
            Add(items, "Tiempo restante", duration + (fresh ? " (última lectura)" : " (lectura antigua o sin fecha válida)"));
            if (fresh) compact = duration;
            if (reading.Total is { } total && total > TimeSpan.Zero && remaining.Duration <= total)
            {
                Add(items, "Duración inicial", DeviceTime.FormatDuration(total));
                if (fresh && remaining.Duration > TimeSpan.Zero) progress = 100 * (1 - remaining.Duration / total);
            }
        }
        else if (remaining.Kind != DeviceTimeKind.Timestamp)
            Add(items, "Tiempo restante", remaining.Kind == DeviceTimeKind.Invalid ? "Formato no compatible" : "Desconocido");
        if (reading.Observation.Value == "washing")
        {
            var eta = reading.ExpectedEndReadAt is { } etaRead && etaRead != default && now >= etaRead
                && now - etaRead <= TimeSpan.FromMinutes(reading.FreshMinutes) ? reading.ExpectedEnd : null;
            if (eta == null && fresh && remaining.Kind == DeviceTimeKind.Duration && remaining.Duration > TimeSpan.Zero
                && reading.RemainingReadAt is { } start && DateTimeOffset.MaxValue - start > remaining.Duration)
                eta = start + remaining.Duration;
            if (eta is { } end && end >= now && end - now <= TimeSpan.FromDays(7))
                Add(items, "Finalización estimada", end.LocalDateTime.ToString(end.LocalDateTime.Date == now.LocalDateTime.Date ? "t" : "g"));
        }
        return new(string.Join('\n', items), compact, progress);
    }

    private static void Add(List<string> items, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) items.Add(label + " · " + value);
    }

    private static string Color(WidgetInstance widget, string key, string fallback) =>
        widget.Settings.GetValueOrDefault(key) is { } color && EntityPresentation.IsColor(color) ? color : fallback;
}
