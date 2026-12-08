using System.Collections.Immutable;
using System.Text.Json;
using DesktopWidgets.Core;

namespace DesktopWidgets.HomeAssistant;

public static class RegistryJson
{
    private static string? Text(JsonElement value, string key) => HomeAssistantJson.String(value, key) is { Length: > 0 and <= 1024 } text
        && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
    public static EntityRegistryCatalog Parse(JsonElement? entityResult, JsonElement? deviceResult, JsonElement? areaResult)
    {
        var entities = ImmutableDictionary.CreateBuilder<string, RegistryEntity>(StringComparer.Ordinal);
        var devices = ImmutableDictionary.CreateBuilder<string, RegistryDevice>(StringComparer.Ordinal);
        var areas = ImmutableDictionary.CreateBuilder<string, RegistryArea>(StringComparer.Ordinal);
        var compact = entityResult is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty("entities", out var entries) ? entries : entityResult;
        if (compact is { ValueKind: JsonValueKind.Array } entityArray)
            foreach (var value in entityArray.EnumerateArray())
            {
                if (value.ValueKind != JsonValueKind.Object) continue;
                var id = Text(value, "ei") ?? Text(value, "entity_id");
                if (id == null || HomeEntityCatalog.Domain(id) == null) continue;
                if (value.TryGetProperty("disabled_by", out var disabled) && disabled.ValueKind != JsonValueKind.Null) continue;
                entities[id] = new(id, Text(value, "ai") ?? Text(value, "area_id"), Text(value, "di") ?? Text(value, "device_id"),
                    Text(value, "pl") ?? Text(value, "platform"), Text(value, "en") ?? Text(value, "name") ?? Text(value, "original_name"),
                    Text(value, "translation_key"), Text(value, "unique_id"));
            }
        if (deviceResult is { ValueKind: JsonValueKind.Array } deviceArray)
            foreach (var value in deviceArray.EnumerateArray())
                if (Text(value, "id") is { } id)
                    devices[id] = new(id, Text(value, "area_id"), Text(value, "name_by_user") ?? Text(value, "name"),
                        Text(value, "via_device_id") ?? Text(value, "parent_device_id"), Text(value, "model"));
        if (areaResult is { ValueKind: JsonValueKind.Array } areaArray)
            foreach (var value in areaArray.EnumerateArray())
                if (Text(value, "area_id") is { } id && Text(value, "name") is { } name) areas[id] = new(id, name);
        return new() { Entities = entities.ToImmutable(), Devices = devices.ToImmutable(), Areas = areas.ToImmutable(),
            EntitiesAvailable = compact?.ValueKind == JsonValueKind.Array, DevicesAvailable = deviceResult?.ValueKind == JsonValueKind.Array,
            AreasAvailable = areaResult?.ValueKind == JsonValueKind.Array };
    }
}
