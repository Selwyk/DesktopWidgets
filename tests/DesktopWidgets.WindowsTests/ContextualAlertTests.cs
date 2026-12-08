using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using DesktopWidgets.App;
using DesktopWidgets.Core;

namespace DesktopWidgets.WindowsTests;

internal static partial class Program
{
    private sealed class AlertFixture : IDisposable
    {
        public string Data { get; } = Path.Combine(evidence, "context-alerts-" + Guid.NewGuid().ToString("N"));
        public TestHomeAssistant Ha { get; } = new();
        public AppHost Host { get; }
        public Guid FirstId { get; }
        public Guid SecondId { get; }
        public BarConfiguration First => Host.Manager.Configuration.Bars.Single(b => b.Id == FirstId);
        public BarConfiguration Second => Host.Manager.Configuration.Bars.Single(b => b.Id == SecondId);
        public AlertFixture()
        {
            WidgetInstance Light(string id) => new() { Type = WidgetCatalog.Light, Settings = new() { ["entity_id"] = id } };
            var first = new BarConfiguration { Name = "Primera", Compact = [Light("light.desk")], ExpandedWidgets = [Light("light.desk"), Light("light.sofa")] };
            var second = new BarConfiguration { Name = "Segunda", Compact = [Light("light.desk"), new() { Type = WidgetCatalog.HomeEntity, Settings = new() { ["entity_id"] = "event.bell" } }] };
            FirstId = first.Id; SecondId = second.Id;
            var config = new AppConfiguration { Bars = [first, second], NotificationRules = [
                new() { EntityId = "light.desk", Trigger = EntityTrigger.Enter, To = "on", Blink = new() },
                new() { EntityId = "light.desk", Trigger = EntityTrigger.AvailabilityLost, Enabled = false },
                new() { EntityId = "sensor.missing", Trigger = EntityTrigger.AvailabilityLost, Enabled = false }] };
            new ConfigurationStore(Path.Combine(Data, "settings.json")).Save(config);
            var now = DateTimeOffset.UtcNow;
            Ha.SetEntity(new("binary_sensor.hidden", now, true, "off", Details: new("Contacto sin indicador", "door", now, [])));
            Ha.SetEntity(new("event.bell", now, true, Details: new("Timbre simulado", "doorbell", null, ["ring"])));
            Host = new(Data, new AudioProvider(new TestBackend()), diagnostics: true, homeAssistant: Ha);
            Host.Start(); Ha.Emit(); Ha.Baseline(); Pump();
        }
        public EditorWindow Editor(Guid? id = null)
        {
            var window = new EditorWindow(Host) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
            window.Select(id ?? FirstId); window.Show(); Pump(); return window;
        }
        public void Dispose() => Host.Dispose();
    }
    private static void InAlertDialog(Action open, Action<NotificationRulesWindow> check)
    {
        Exception? error = null;
        Dispatcher.CurrentDispatcher.BeginInvoke(() =>
        {
            var window = Application.Current.Windows.OfType<NotificationRulesWindow>().Single();
            try { check(window); }
            catch (Exception ex) { error = ex; }
            finally { if (window.IsVisible) window.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        open(); if (error != null) throw new InvalidOperationException("Contextual alert dialog test failed", error);
    }
    private static NotificationEntityChoice ChosenAlert(Window window) => (NotificationEntityChoice)Named<ComboBox>(window, "Entidad del aviso").SelectedItem;
    private static void SetAlertEnabled(Window window, bool value) => Descendants<CheckBox>(window).Single(b => Equals(b.Content, "Activar este aviso")).IsChecked = value;
    private static void CheckContextualAlerts()
    {
        Check("compact and expanded bells preselect the same global rules, update peer badges and preserve bar drafts", () =>
        {
            using var f = new AlertFixture(); var editor = f.Editor(); var peer = f.Editor(f.SecondId);
            try
            {
                var compact = f.First.Compact[0]; var expanded = f.First.ExpandedWidgets[0];
                var compactName = "Vista compacta: avisos " + compact.Id;
                var expandedName = "Vista expandida: avisos " + expanded.Id;
                Named<TextBox>(editor, "Nombre de barra").Text = "Nombre sin guardar";
                Named<ListBox>(editor, "Vista compacta: módulos y orden").SelectedIndex = 0;
                Named<TextBox>(editor, "Vista compacta: alias de módulo").Text = "Alias sin guardar";
                Named<ComboBox>(editor, "Orientación").SelectedIndex = (int)BarOrientation.Vertical;
                InAlertDialog(() => Click(editor, compactName), window =>
                {
                    Assert(ChosenAlert(window).Id == "light.desk" && Named<ComboBox>(window, "Entidad del aviso").Items.Count == 1);
                    Assert(!Named<ComboBox>(window, "Ámbito de avisos").IsVisible);
                    Assert(Named<ComboBox>(window, "Regla de la entidad").Items.Count == 2);
                    SetAlertEnabled(window, false); Click(window, "Guardar avisos de entidades");
                });
                Assert(f.Host.Manager.Configuration.NotificationRules.Where(r => r.EntityId == "light.desk").All(r => !r.Enabled));
                Assert(AutomationProperties.GetItemStatus(Named<Button>(editor, compactName)).StartsWith("Desactivadas", StringComparison.Ordinal));
                Assert(AutomationProperties.GetItemStatus(Named<Button>(peer, "Vista compacta: avisos " + f.Second.Compact[0].Id)).StartsWith("Desactivadas", StringComparison.Ordinal));
                Assert(Named<TextBox>(editor, "Nombre de barra").Text == "Nombre sin guardar" && Named<TextBox>(editor, "Vista compacta: alias de módulo").Text == "Alias sin guardar");
                Assert(f.First.Name == "Primera" && f.First.Compact[0].Alias == "");
                InAlertDialog(() => Click(editor, expandedName), window =>
                {
                    Assert(ChosenAlert(window).Id == "light.desk" && ChosenAlert(window).Summary.Total == 2);
                    SetAlertEnabled(window, true); Click(window, "Guardar avisos de entidades");
                });
                Assert(AutomationProperties.GetItemStatus(Named<Button>(editor, compactName)).StartsWith("1 activas", StringComparison.Ordinal));
                Click(editor, "Guardar configuración de barras"); Pump();
                Assert(f.First.Name == "Nombre sin guardar" && f.First.Compact[0].Alias == "Alias sin guardar" && f.First.Orientation == BarOrientation.Vertical);
                Assert(f.Host.Manager.Configuration.NotificationRules.Count == 3 && f.Host.Manager.Configuration.NotificationRules.Count(r => r.EntityId == "light.desk" && r.Enabled) == 1);
            }
            finally { editor.Close(); peer.Close(); Pump(); }
        });
        Check("bar navigation defaults to this bar, general defaults to all bars, filters persist and configured view finds missing disabled rules", () =>
        {
            using var f = new AlertFixture(); var editor = f.Editor();
            f.Ha.Registry = new() { Entities = Enumerable.Range(0, 1000).ToImmutableDictionary(i => "sensor.unused_" + i, i => new RegistryEntity("sensor.unused_" + i, null, null, "mqtt", "Sensor no usado " + i)) };
            f.Ha.Emit(); Pump();
            try
            {
                InAlertDialog(() => Click(editor, "Configurar avisos de entidades"), window =>
                {
                    var scope = Named<ComboBox>(window, "Ámbito de avisos"); var entities = Named<ComboBox>(window, "Entidad del aviso");
                    Assert(scope.SelectedIndex == 0 && entities.Items.Cast<NotificationEntityChoice>().Select(e => e.Id).ToHashSet().SetEquals(["light.desk", "light.sofa"]));
                    scope.SelectedIndex = 1; Assert(entities.Items.Count == 3);
                    Named<TextBox>(window, "Buscar en avisos").Text = "light.sofa"; Assert(entities.Items.Count == 1);
                    scope.SelectedIndex = 0; Assert(Named<TextBox>(window, "Buscar en avisos").Text == "light.sofa" && entities.Items.Count == 1);
                    Named<TextBox>(window, "Buscar en avisos").Text = ""; scope.SelectedIndex = 2;
                    Assert(entities.Items.Cast<NotificationEntityChoice>().Single().Id == "sensor.missing");
                    var configured = Named<CheckBox>(window, "Con avisos configurados"); configured.IsChecked = true; configured.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert(!scope.IsEnabled && entities.Items.Count == 2 && entities.Items.Cast<NotificationEntityChoice>().Any(e => e.Id == "sensor.missing" && e.Summary.Active == 0 && e.Availability == "No encontrada"));
                    Capture(window, "contextual-alerts.png");
                    configured.IsChecked = false; configured.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert(scope.SelectedIndex == 2 && scope.IsEnabled && entities.Items.Count == 1);
                });
                InAlertDialog(() => f.Host.ShowNotificationRules(), window =>
                {
                    var scope = Named<ComboBox>(window, "Ámbito de avisos"); Assert(scope.SelectedIndex == 1 && Named<ComboBox>(window, "Entidad del aviso").Items.Count == 3);
                    scope.SelectedIndex = 2; Named<TextBox>(window, "Buscar en avisos").Text = "sensor.missing";
                    f.Host.ShowNotificationRules(); Assert(scope.SelectedIndex == 2 && Named<TextBox>(window, "Buscar en avisos").Text == "sensor.missing");
                });
            }
            finally { editor.Close(); Pump(); }
        });
        Check("other entity is selected with the existing hierarchical picker and its rule survives restart with no indicator", () =>
        {
            string data;
            using (var f = new AlertFixture())
            {
                data = f.Data;
                InAlertDialog(() => f.Host.ShowNotificationRules(), window =>
                {
                    Named<ComboBox>(window, "Ámbito de avisos").SelectedIndex = 2;
                    ChooseInPicker(() => Click(window, "Buscar entidad para el aviso"), picker => Named<CheckBox>(picker, "binary_sensor.hidden").IsChecked = true);
                    Assert(ChosenAlert(window).Id == "binary_sensor.hidden" && Named<ComboBox>(window, "Ámbito de avisos").SelectedIndex == 2);
                    Assert(!f.Host.Manager.Configuration.NotificationRules.Any(r => r.EntityId == "binary_sensor.hidden"));
                    SetAlertEnabled(window, true);
                    var trigger = Named<ComboBox>(window, "Condición del aviso");
                    trigger.SelectedItem = trigger.Items.Cast<object>().Single(item => Equals(item.GetType().GetProperty("Trigger")?.GetValue(item), EntityTrigger.AvailabilityLost));
                    Descendants<CheckBox>(window).Single(b => Equals(b.Content, "Parpadear")).IsChecked = true;
                    Click(window, "Guardar avisos de entidades");
                });
                Assert(!f.Host.Manager.Configuration.Bars.SelectMany(NotificationNavigation.EntityIds).Contains("binary_sensor.hidden"));
            }
            using var restarted = new AppHost(data, new AudioProvider(new TestBackend()), diagnostics: true, homeAssistant: new TestHomeAssistant());
            restarted.Start(); Pump();
            Assert(restarted.Manager.Configuration.NotificationRules.Single(r => r.EntityId == "binary_sensor.hidden") is { Enabled: true, Trigger: EntityTrigger.AvailabilityLost });
            InAlertDialog(() => restarted.ShowNotificationRules(), window =>
            {
                var configured = Named<CheckBox>(window, "Con avisos configurados"); configured.IsChecked = true; configured.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(Named<ComboBox>(window, "Entidad del aviso").Items.Cast<NotificationEntityChoice>().Any(c => c.Id == "binary_sensor.hidden"));
            });
        });
        Check("deleting indicators and all bars retains global rules and a hidden entity still dispatches only one sound", () =>
        {
            using var f = new AlertFixture(); var editor = f.Editor();
            try
            {
                var before = f.Host.Manager.Configuration.NotificationRules.ToArray();
                Named<ListBox>(editor, "Vista compacta: módulos y orden").SelectedIndex = 0;
                Click(editor, "Vista compacta: quitar módulo"); Click(editor, "Guardar configuración de barras"); Pump();
                Assert(f.Host.Manager.Configuration.NotificationRules.SequenceEqual(before));
                foreach (var bar in f.Host.Manager.Configuration.Bars.ToArray()) f.Host.Manager.Delete(bar.Id);
                Assert(f.Host.Manager.Configuration.NotificationRules.SequenceEqual(before));
                var rule = new NotificationRule { EntityId = "binary_sensor.hidden", Trigger = EntityTrigger.Enter, To = "on", Sound = new(NotificationSound.Custom, 1, Path.Combine(f.Data, "synthetic-missing.wav")), Blink = new() };
                Assert(f.Host.SaveNotificationSettings(true, before.Append(rule).ToList()));
                f.Ha.Baseline(); var time = DateTimeOffset.UtcNow.AddSeconds(1);
                var observation = new EntityObservation("binary_sensor.hidden", time, true, "on"); f.Ha.SetEntity(observation); f.Ha.SetEntity(observation);
                var log = Path.Combine(f.Data, "errors.log");
                PumpUntil(() => File.Exists(log) && File.ReadAllText(log).Contains("Aviso sonoro (Custom)"), 3000);
                Assert(File.ReadAllLines(log).Count(line => line.Contains("Aviso sonoro (Custom)")) == 1);
                Assert(f.Ha.Actions == 0 && f.Ha.StartCount == 1 && f.Host.Notifications.AccentFor("binary_sensor.hidden") != null);
            }
            finally { editor.Close(); Pump(); }
        });
        Check("configured orphan rules can be removed and HA updates do not overwrite an unfinished form", () =>
        {
            using var f = new AlertFixture();
            InAlertDialog(() => f.Host.ShowNotificationRules(), window =>
            {
                var configured = Named<CheckBox>(window, "Con avisos configurados"); configured.IsChecked = true; configured.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var entities = Named<ComboBox>(window, "Entidad del aviso"); entities.SelectedItem = entities.Items.Cast<NotificationEntityChoice>().Single(c => c.Id == "sensor.missing");
                Named<TextBox>(window, "Intervalo mínimo entre avisos").Text = "17";
                f.Ha.Set("light.desk", LightPowerState.On); Pump(); Assert(Named<TextBox>(window, "Intervalo mínimo entre avisos").Text == "17");
                Click(window, "Quitar regla de aviso"); Click(window, "Guardar avisos de entidades");
                Assert(!f.Host.Manager.Configuration.NotificationRules.Any(r => r.EntityId == "sensor.missing") && f.Host.Manager.Configuration.NotificationRules.Count == 2);
            });
        });
        Check("one shared alert dialog preserves pending rules when another contextual access is requested", () =>
        {
            using var f = new AlertFixture();
            InAlertDialog(() => f.Host.ShowNotificationRules(ids: ["light.desk"]), window =>
            {
                Named<TextBox>(window, "Intervalo mínimo entre avisos").Text = "19";
                f.Host.ShowNotificationRules(ids: ["light.sofa"]); Assert(Application.Current.Windows.OfType<NotificationRulesWindow>().Count() == 1 && ChosenAlert(window).Id == "light.sofa");
                f.Host.ShowNotificationRules(ids: ["light.desk"]); Assert(Named<TextBox>(window, "Intervalo mínimo entre avisos").Text == "19");
                Click(window, "Guardar avisos de entidades"); Assert(f.Host.Manager.Configuration.NotificationRules.First(r => r.EntityId == "light.desk").CooldownSeconds == 19);
            });
        });
        Check("counter bells expose their member entities, connection status has no invented rule and a plain Save creates no rule", () =>
        {
            using var f = new AlertFixture();
            var counter = new WidgetInstance { Type = WidgetCatalog.LightCount }; HomeAssistantWidgetSettings.SetLightIds(counter, ["light.desk", "light.sofa"]);
            var connection = new WidgetInstance { Type = WidgetCatalog.ConnectionStatus };
            f.First.Compact = [counter, connection]; var editor = f.Editor();
            try
            {
                Assert(!Named<Button>(editor, "Vista compacta: avisos " + connection.Id).IsEnabled);
                Assert(AutomationProperties.GetItemStatus(Named<Button>(editor, "Vista expandida: avisos " + f.First.ExpandedWidgets[1].Id)) == "Sin reglas");
                var before = f.Host.Manager.Configuration.NotificationRules.ToArray();
                InAlertDialog(() => Click(editor, "Vista compacta: avisos " + counter.Id), window =>
                {
                    var entities = Named<ComboBox>(window, "Entidad del aviso"); Assert(entities.Items.Count == 2);
                    entities.SelectedItem = entities.Items.Cast<NotificationEntityChoice>().Single(c => c.Id == "light.sofa");
                    Assert(Named<TextBlock>(window, "Entidad contextual del aviso").Text.Contains("light.sofa"));
                    Click(window, "Guardar avisos de entidades");
                });
                Assert(f.Host.Manager.Configuration.NotificationRules.SequenceEqual(before));
            }
            finally { editor.Close(); Pump(); }
        });
        Check("failed alert save rolls back configuration and leaves all indicator badges unchanged", () =>
        {
            using var f = new AlertFixture(); var editor = f.Editor();
            var changes = 0; void OnSaved() => changes++;
            f.Host.NotificationSettingsChanged += OnSaved;
            try
            {
                var before = f.Host.Manager.Configuration.NotificationRules.ToArray();
                InAlertDialog(() => Click(editor, "Vista compacta: avisos " + f.First.Compact[0].Id), window =>
                {
                    SetAlertEnabled(window, false);
                    using var locked = new FileStream(Path.Combine(f.Data, "settings.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    Click(window, "Guardar avisos de entidades");
                    Assert(f.Host.Status != null);
                });
                Assert(f.Host.Manager.Configuration.NotificationRules.SequenceEqual(before) && changes == 0);
                Assert(AutomationProperties.GetItemStatus(Named<Button>(editor, "Vista compacta: avisos " + f.First.Compact[0].Id)).StartsWith("1 activas", StringComparison.Ordinal));
            }
            finally { f.Host.NotificationSettingsChanged -= OnSaved; editor.Close(); Pump(); }
        });
        Check("invalid rule input blocks scope and search changes without discarding a draft", () =>
        {
            using var f = new AlertFixture();
            InAlertDialog(() => f.Host.ShowNotificationRules(), window =>
            {
                var scope = Named<ComboBox>(window, "Ámbito de avisos"); var search = Named<TextBox>(window, "Buscar en avisos");
                Named<TextBox>(window, "Intervalo mínimo entre avisos").Text = "0";
                scope.SelectedIndex = 2; Assert(scope.SelectedIndex == 1 && ChosenAlert(window).Id == "light.desk");
                search.Text = "sofa"; Assert(search.Text == "" && Named<TextBox>(window, "Intervalo mínimo entre avisos").Text == "0");
                Named<TextBox>(window, "Intervalo mínimo entre avisos").Text = "23";
                scope.SelectedIndex = 2; scope.SelectedIndex = 1;
                Assert(Named<TextBox>(window, "Intervalo mínimo entre avisos").Text == "23");
                Click(window, "Guardar avisos de entidades"); Assert(f.Host.Manager.Configuration.NotificationRules.First(r => r.EntityId == "light.desk").CooldownSeconds == 23);
            });
        });
    }
}
