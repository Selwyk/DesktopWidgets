using System.ComponentModel;
using System.Windows.Automation;
using System.Windows.Data;

namespace DesktopWidgets.App;

public sealed class EntityTreeRow(EntityHierarchyNode node, int depth, bool expanded, Action<EntityTreeRow, bool> expand,
    Action<string, bool> select) : INotifyPropertyChanged
{
    private bool expandedValue = expanded, selected;
    private int selectedCount;
    private string power = "";
    public EntityHierarchyNode Node { get; } = node;
    public Thickness Indent { get; } = new(depth * 14, 2, 0, 2);
    public bool Expanded { get => expandedValue; set { if (value == expandedValue) return; expandedValue = value; Changed(nameof(Expanded)); expand(this, value); } }
    public bool Selected { get => selected; set { if (value == selected) return; select(Node.Entity!.Id, value); } }
    public string Heading => Node.Label + " · " + Node.Total + " entidades · " + selectedCount + " seleccionadas";
    public string Power => power;
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(string property) => PropertyChanged?.Invoke(this, new(property));
    public void Update(IReadOnlySet<string> chosen, HomeAssistantViewState snapshot)
    {
        var nextCount = Node.SelectedCount(chosen);
        if (nextCount != selectedCount) { selectedCount = nextCount; Changed(nameof(Heading)); }
        var nextSelected = Node.Entity is { } entity && chosen.Contains(entity.Id);
        if (selected != nextSelected) { selected = nextSelected; Changed(nameof(Selected)); }
        var nextPower = Node.Entity?.Domain == EntityDomain.Light ? HomeAssistantPresentation.PowerText(snapshot.Connection == HomeAssistantConnectionState.Connected
            ? snapshot.Lights.GetValueOrDefault(Node.Entity.Id)?.Power ?? LightPowerState.Unknown : LightPowerState.Unknown) : "";
        if (power != nextPower) { power = nextPower; Changed(nameof(Power)); }
    }
}

// A recycled visual for one visible tree row; descendants stay as data until expanded.
public sealed class EntityTreeRowView : ContentControl
{
    public EntityTreeRowView() => DataContextChanged += (_, _) => Render();
    private void Render()
    {
        if (DataContext is not EntityTreeRow row) { Content = null; return; }
        Margin = row.Indent; HorizontalContentAlignment = HorizontalAlignment.Stretch;
        if (row.Node.Entity is { } entity)
        {
            var name = new TextBlock { Text = entity.Name, TextWrapping = TextWrapping.Wrap };
            var id = new TextBlock { Text = entity.Id, FontSize = 11, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
            var state = new TextBlock(); state.SetBinding(TextBlock.TextProperty, new Binding(nameof(EntityTreeRow.Power)));
            var panel = new StackPanel(); panel.Children.Add(name); panel.Children.Add(id);
            if (entity.Domain == EntityDomain.Light) panel.Children.Add(state);
            var check = new CheckBox { Content = panel, ToolTip = row.Node.Tooltip, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(check, entity.Id);
            check.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(nameof(EntityTreeRow.Selected)) { Mode = BindingMode.TwoWay });
            Content = check;
        }
        else
        {
            var heading = new TextBlock { TextWrapping = TextWrapping.Wrap }; heading.SetBinding(TextBlock.TextProperty, new Binding(nameof(EntityTreeRow.Heading)));
            var group = new Expander { Header = heading, ToolTip = row.Node.Tooltip, Style = (Style)Application.Current.FindResource("EntityGroup") };
            AutomationProperties.SetName(group, row.Node.Label);
            group.SetBinding(Expander.IsExpandedProperty, new Binding(nameof(EntityTreeRow.Expanded)) { Mode = BindingMode.TwoWay });
            Content = group;
        }
    }
}
