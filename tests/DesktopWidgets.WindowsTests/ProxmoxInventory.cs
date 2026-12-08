using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using DesktopWidgets.App;
using DesktopWidgets.Core;
using DesktopWidgets.HomeAssistant;

namespace DesktopWidgets.WindowsTests;

internal static partial class Program
{
    // Explicit read-only diagnostic. Never instantiate AppHost/ConfigurationStore or call an HA action.
    private static async Task<int> InspectProxmox(string data, string output)
    {
        var file = Path.Combine(data, "settings.json");
        var before = SHA256.HashData(File.ReadAllBytes(file));
        var config = JsonSerializer.Deserialize<AppConfiguration>(File.ReadAllText(file), ConfigurationJson.Options)!;
        var settings = config.HomeAssistant;
        if (!settings.Enabled || string.IsNullOrWhiteSpace(settings.ServerUrl)) { Console.WriteLine("NOT RUN: perfil HA no habilitado."); return 2; }
        var token = new DpapiCredentialStore(data).ReadToken(HomeAssistantAddress.Parse(settings.ServerUrl));
        if (token == null) { Console.WriteLine("NOT RUN: sin credencial configurada."); return 2; }
        using var provider = new HomeAssistantProvider(); provider.Start(); await provider.ConfigureAsync(settings, token); token = null;
        var watch = Stopwatch.StartNew();
        while (provider.State.Connection != HomeAssistantConnectionState.Connected && watch.Elapsed < TimeSpan.FromSeconds(45)) await Task.Delay(100);
        var state = provider.State;
        var candidates = ProxmoxSystems.Discover(state.Registry);
        var summary = new
        {
            Connection = state.Connection.ToString(), RegistryComplete = state.Registry.IsComplete,
            ProxmoxEntities = state.Registry.Entities.Values.Count(e => ProxmoxSystems.IsIntegration(e.Integration)),
            DeviceCount = candidates.Count,
            Devices = candidates.Select((candidate, index) => new
            {
                Ordinal = index + 1, Model = candidate.Device.Model, Kind = candidate.Kind?.ToString(), HasExplicitParent = candidate.Device.ParentId != null,
                StateCandidates = ProxmoxSystems.StateCandidates(candidate, state).Count,
                MetricCandidates = HomeDeviceProfile.Roles(EntityDomain.Sensor, HomeDeviceKind.ProxmoxNode)
                    .ToDictionary(role => role.ToString(), role => ProxmoxSystems.MetricCandidates(candidate, role).Count),
                Entities = candidate.Entities.Select(entity => new { Domain = HomeEntityCatalog.Domain(entity.Id)?.ToString(),
                    HasSemanticKey = entity.TranslationKey != null, SemanticKey = entity.TranslationKey, HasUniqueId = entity.UniqueId != null,
                    DeviceClass = state.Entities.GetValueOrDefault(entity.Id)?.Details?.DeviceClass,
                    Unit = HomeDeviceProjection.Get(state.Entities.GetValueOrDefault(entity.Id), "unit_of_measurement"),
                    HasState = state.Entities.ContainsKey(entity.Id) })
            }),
            SettingsUnchanged = before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(file))),
            ActionCalls = 0
        };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllText(output, JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"HA read-only: {state.Connection}; Proxmox devices={candidates.Count}; profile unchanged={summary.SettingsUnchanged}; actions=0. No names, IDs, address or credentials exported.");
        return state.Connection == HomeAssistantConnectionState.Connected && summary.SettingsUnchanged ? 0 : 1;
    }
}
