using System.Globalization;

namespace DesktopWidgets.Core;

public enum DeviceTimeKind { Unknown, Invalid, Duration, Timestamp }
public readonly record struct DeviceTime(DeviceTimeKind Kind, TimeSpan Duration = default, DateTimeOffset Timestamp = default)
{
    public static DeviceTime Parse(string? value, string? unit = null, bool timestamp = false)
    {
        if (value == null || value.Trim().ToLowerInvariant() is "" or "-" or "--" or "unknown" or "unavailable" or "none" or "n/a" or "not_applicable")
            return new(DeviceTimeKind.Unknown);
        value = value.Trim();
        if (timestamp)
        {
            var date = ReadTimestamp(value);
            return date is { } parsed ? new(DeviceTimeKind.Timestamp, Timestamp: parsed) : new(DeviceTimeKind.Invalid);
        }
        double seconds;
        var fields = value.Split(':');
        if (fields.Length is 2 or 3 && fields[0].Length is > 0 and <= 3 && fields.Skip(1).All(part => part.Length == 2)
            && fields.All(part => part.All(char.IsAsciiDigit)) && int.TryParse(fields[0], out var hours)
            && int.TryParse(fields[1], out var minutes) && minutes < 60)
        {
            var remainder = fields.Length == 3 ? int.Parse(fields[2], CultureInfo.InvariantCulture) : 0;
            if (remainder >= 60) return new(DeviceTimeKind.Invalid);
            seconds = hours * 3600d + minutes * 60d + remainder;
        }
        else if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            seconds = number * (unit?.Trim().ToLowerInvariant() switch
            {
                "s" => 1, "min" => 60, "h" => 3600, "d" => 86400, _ => double.NaN
            });
        }
        else return new(DeviceTimeKind.Invalid);
        return double.IsFinite(seconds) && seconds is >= 0 and <= 604800
            ? new(DeviceTimeKind.Duration, TimeSpan.FromSeconds(seconds)) : new(DeviceTimeKind.Invalid);
    }

    public static DateTimeOffset? ReadTimestamp(string? value) =>
        value is { Length: >= 20 and <= 40 } && value[10] is 'T' or ' '
        && (value.EndsWith('Z') || value.AsSpan(11).IndexOfAny('+', '-') >= 0)
        && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ? parsed : null;

    public static string FormatDuration(TimeSpan time) => time.TotalDays >= 1 ? $"{time.Days} d {time.Hours} h"
        : time.TotalHours >= 1 ? $"{(int)time.TotalHours} h {time.Minutes} min"
        : time.TotalMinutes >= 1 ? $"{time.Minutes} min" : $"{time.Seconds} s";
}
