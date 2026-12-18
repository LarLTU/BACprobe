using System.Windows;
using BACprobe.Core.Shortcuts;

namespace BACprobe.App;

/// <summary>Help > Keyboard shortcuts: the Core shortcut table, grouped. One window, reused; Esc or Ctrl+W closes it.</summary>
public partial class ShortcutsWindow : Window, IToolWindow
{
    private ShortcutsWindow()
    {
        InitializeComponent();
        WindowFit.Apply(this);
        Groups.ItemsSource = ShortcutTable.Grouped()
            .Select(g => new ShortcutGroupRow(g.Group, g.Entries.Select(s => new ShortcutRow(s)).ToList()))
            .ToList();
        SafetyText.Text = $"No shortcut writes to a device. {ShortcutTable.KeysFor(ShortcutAction.OpenWriteConfirmation)} only opens the confirmation, " +
            "which names the priority and starts with Cancel focused. Restart, mute, out of service, releasing someone else's priority, " +
            "acknowledging alarms and turning Read-only off are buttons only.";
    }

    public static void Open()
    {
        var key = Core.ToolWindows.ToolWindowKey.ForApp(Core.ToolWindows.ToolKind.Shortcuts);
        if (!ToolWindows.BringForward(key)) ToolWindows.Show(key, new ShortcutsWindow { Owner = Application.Current.MainWindow });
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}

public sealed record ShortcutGroupRow(string Group, IReadOnlyList<ShortcutRow> Entries);

public sealed class ShortcutRow(Shortcut s)
{
    public string Keys => s.Keys.Text;
    public string Name => s.Name;
    public string Detail => s.Detail;
    /// <summary>Where it works, when that is not simply the main window.</summary>
    public string WhereSuffix => s.Scope == ShortcutScope.MainWindow ? "" : $"  ·  {s.Where}";
    public string Automation => $"{Keys}: {Name}{WhereSuffix}";
}
