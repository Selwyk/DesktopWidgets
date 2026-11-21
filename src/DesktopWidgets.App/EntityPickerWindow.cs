using System.Collections.ObjectModel;
using System.Windows.Automation;

namespace DesktopWidgets.App;

public sealed class EntityPickerWindow : Window
{
    private readonly AppHost host;
    private readonly bool single;
    private readonly EntitySelection selection;
    private readonly EntityDomain[] domains;
    private readonly TextBox search = new();
    private readonly ComboBox domain = new() { DisplayMemberPath = "Label" }, grouping = new() { DisplayMemberPath = "Label" };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap }, selectedHeading = new() { FontWeight = FontWeights.SemiBold };
    private readonly StackPanel selectedRows = new();
    private readonly ObservableCollection<EntityTreeRow> visible = [];
    private readonly ListBox tree = new();
    private readonly HashSet<string> expanded = new(StringComparer.Ordinal), searchCollapsed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EntityTreeRow> rowCache = new(StringComparer.Ordinal);
    private IReadOnlyList<EntityHierarchyNode> roots = [], filtered = [];
    private IReadOnlyList<EntityChoice> catalog = [], renderedSelected = [];
    private EntityRegistryCatalog? lastRegistry;
    private EntityGrouping lastGrouping;
    private EntityDomain? lastDomain;
    private string lastQuery = "";
    private bool ready, queued, closed;
    private bool Searching => !string.IsNullOrWhiteSpace(search.Text);
    public IReadOnlyList<string> SelectedIds => selection.SelectedIds;
    public EntityPickerWindow(AppHost host, IEnumerable<string>? selected = null, bool single = false, EntityDomain[]? domains = null)
    {
        this.host = host; this.single = single; this.domains = domains ?? EntitySelection.DomainOrder;
        selection = new((selected ?? []).Where(id => HomeEntityCatalog.Domain(id) is { } allowed && this.domains.Contains(allowed)));
        Title = single ? "Elegir entidad" : "Seleccionar entidades"; Width = 660; Height = 760; MinWidth = 420; MinHeight = 480;
        Style = (Style)Application.Current.FindResource(typeof(Window)); WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SourceInitialized += (_, _) => { if (Owner?.Opacity == 0) { Opacity = 0; ShowActivated = false; ShowInTaskbar = false; } };
        var root = new DockPanel { Margin = new Thickness(16), Background = (Brush)Application.Current.FindResource("Surface") };
        var top = new StackPanel(); DockPanel.SetDock(top, Dock.Top);
        top.Children.Add(new TextBlock { Text = "Buscar por entidad, tipo, área, dispositivo o integración" });
        AutomationProperties.SetName(search, "Buscar entidades"); search.TextChanged += (_, _) => Reload(); top.Children.Add(search);
        top.Children.Add(new TextBlock { Text = "Agrupar por" });
        grouping.ItemsSource = new GroupChoice[] { new(EntityGrouping.TypeAreaDevice, "Tipo → Área → Dispositivo"),
            new(EntityGrouping.AreaTypeDevice, "Área → Tipo → Dispositivo"), new(EntityGrouping.IntegrationTypeAreaDevice, "Integración → Tipo → Área → Dispositivo") };
        grouping.SelectedIndex = 0; AutomationProperties.SetName(grouping, "Agrupar entidades"); grouping.SelectionChanged += (_, _) => Reload(); top.Children.Add(grouping);
        if (this.domains.Length > 1)
        {
            domain.ItemsSource = new DomainChoice[] { new(null, "Todos los dominios") }.Concat(this.domains.Select(d => new DomainChoice(d, EntityHierarchy.DomainLabel(d))));
            domain.SelectedIndex = 0; AutomationProperties.SetName(domain, "Dominio de entidades"); domain.SelectionChanged += (_, _) => Reload(); top.Children.Add(domain);
        }
        top.Children.Add(BarWindow.Button("Configurar conexión…", "Configurar Home Assistant", host.ShowHomeAssistantSetup));
        top.Children.Add(status); top.Children.Add(selectedHeading);
        AutomationProperties.SetName(selectedRows, "Entidades seleccionadas");
        top.Children.Add(new ScrollViewer { Content = selectedRows, MaxHeight = 135, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }); root.Children.Add(top);
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) }; DockPanel.SetDock(bottom, Dock.Bottom);
        bottom.Children.Add(BarWindow.Button("Usar selección", "Usar entidades seleccionadas", () => { if (!single || SelectedIds.Count == 1) DialogResult = true; else status.Text = "Selecciona una entidad."; }));
        bottom.Children.Add(BarWindow.Button("Cancelar", "Cancelar selección", () => DialogResult = false)); root.Children.Add(bottom);
        tree.ItemsSource = visible; tree.Background = Brushes.Transparent; tree.Foreground = Foreground; tree.BorderThickness = new(0);
        AutomationProperties.SetName(tree, "Árbol de entidades");
        tree.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        tree.SetValue(ScrollViewer.CanContentScrollProperty, true);
        VirtualizingPanel.SetIsVirtualizing(tree, true); VirtualizingPanel.SetVirtualizationMode(tree, VirtualizationMode.Recycling);
        tree.ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(EntityTreeRowView)) };
        var itemStyle = new Style(typeof(ListBoxItem)); itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0))); tree.ItemContainerStyle = itemStyle;
        root.Children.Add(tree); Content = root;
        ready = true; host.HomeAssistant.Changed += OnChanged;
        Closed += (_, _) => { closed = true; host.HomeAssistant.Changed -= OnChanged; }; Reload();
    }
    private void OnChanged()
    {
        if (closed || Dispatcher.HasShutdownStarted || Interlocked.Exchange(ref queuedFlag, 1) != 0) return;
        Dispatcher.BeginInvoke(() => { Interlocked.Exchange(ref queuedFlag, 0); if (!closed) Reload(); });
    }
    private int queuedFlag;
    private void Reload()
    {
        if (!ready || closed) return;
        var snapshot = host.HomeAssistant.State;
        var mode = (grouping.SelectedItem as GroupChoice)?.Mode ?? EntityGrouping.TypeAreaDevice;
        var filterDomain = Searching ? null : (domain.SelectedItem as DomainChoice)?.Domain;
        var allowed = filterDomain is { } d ? new[] { d } : domains;
        var next = HomeEntityCatalog.Search(snapshot, SelectedIds, allowed, "");
        var changed = lastRegistry != snapshot.Registry || mode != lastGrouping || filterDomain != lastDomain || !next.SequenceEqual(catalog);
        if (changed)
        {
            roots = EntityHierarchy.Build(snapshot, SelectedIds, allowed, mode); rowCache.Clear();
            catalog = next; lastRegistry = snapshot.Registry; lastGrouping = mode; lastDomain = filterDomain;
        }
        if (changed || search.Text != lastQuery)
        {
            lastQuery = search.Text; searchCollapsed.Clear(); filtered = EntityHierarchy.Search(roots, search.Text); RebuildVisible();
        }
        UpdateSelection();
        status.Text = HomeAssistantPresentation.ConnectionText(snapshot.Connection) + " · " + SelectedIds.Count + " seleccionadas"
            + (snapshot.Registry.IsComplete ? "" : " · Metadatos parciales: se usan grupos de recuperación")
            + (filtered.Count == 0 ? " · Sin coincidencias" : "");
    }
    private void RebuildVisible()
    {
        if (queued) return;
        queued = true;
        try
        {
            visible.Clear();
            void Add(EntityHierarchyNode node, int depth)
            {
                var open = Searching ? !searchCollapsed.Contains(node.Key) : expanded.Contains(node.Key);
                if (!rowCache.TryGetValue(node.Key, out var row) || row.Node != node)
                    rowCache[node.Key] = row = new(node, depth, open, Expand, Change);
                // New rows use the expansion projection of this particular search.
                if (row.Expanded != open) rowCache[node.Key] = row = new(node, depth, open, Expand, Change);
                visible.Add(row);
                if (open) foreach (var child in node.Children) Add(child, depth + 1);
            }
            foreach (var node in filtered) Add(node, 0);
        }
        finally { queued = false; }
        UpdateSelection();
    }
    private void Expand(EntityTreeRow row, bool value)
    {
        if (Searching) { if (value) searchCollapsed.Remove(row.Node.Key); else searchCollapsed.Add(row.Node.Key); }
        else { if (value) expanded.Add(row.Node.Key); else expanded.Remove(row.Node.Key); }
        RebuildVisible();
    }
    private void Change(string id, bool value) { selection.Select(id, value, single); Reload(); }
    private void UpdateSelection()
    {
        var snapshot = host.HomeAssistant.State; var chosen = SelectedIds.ToHashSet(StringComparer.Ordinal);
        foreach (var row in visible) row.Update(chosen, snapshot);
        selectedHeading.Text = "Seleccionadas (" + chosen.Count + ")";
        var matching = new HashSet<string>(StringComparer.Ordinal);
        void Leaves(EntityHierarchyNode node) { if (node.Entity is { } entity) matching.Add(entity.Id); else foreach (var child in node.Children) Leaves(child); }
        foreach (var node in filtered) Leaves(node);
        var ordered = SelectedIds.Where(id => !Searching || matching.Contains(id)).Select(id => new EntityChoice(id, HomeEntityCatalog.Name(snapshot, id), HomeEntityCatalog.Domain(id)!.Value)).ToArray();
        if (selectedRows.Children.Count > 0 && renderedSelected.SequenceEqual(ordered)) return;
        renderedSelected = ordered; selectedRows.Children.Clear();
        if (chosen.Count == 0) selectedRows.Children.Add(new TextBlock { Text = "Aún no hay entidades seleccionadas.", Opacity = 0.65, Margin = new Thickness(0, 6, 0, 6) });
        foreach (var choice in ordered)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var remove = BarWindow.Button("Quitar", "Quitar selección " + choice.Id, () => Change(choice.Id, false));
            DockPanel.SetDock(remove, Dock.Right); row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = choice.Name, ToolTip = choice.Label, TextWrapping = TextWrapping.Wrap }); selectedRows.Children.Add(row);
        }
    }
    private sealed record DomainChoice(EntityDomain? Domain, string Label);
    private sealed record GroupChoice(EntityGrouping Mode, string Label);
}
