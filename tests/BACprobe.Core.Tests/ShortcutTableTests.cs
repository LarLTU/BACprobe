using BACprobe.Core.Shortcuts;

namespace BACprobe.Core.Tests;

public class ShortcutTableTests
{
    [Fact]
    public void Every_action_has_exactly_one_entry()
    {
        foreach (var action in Enum.GetValues<ShortcutAction>())
            Assert.Single(ShortcutTable.All, s => s.Action == action);
    }

    [Fact]
    public void Every_entry_is_named_described_and_listed_under_a_known_heading()
    {
        Assert.All(ShortcutTable.All, s =>
        {
            Assert.False(string.IsNullOrWhiteSpace(s.Name));
            Assert.False(string.IsNullOrWhiteSpace(s.Detail));
            Assert.Contains(s.Group, ShortcutTable.Groups);
            Assert.False(string.IsNullOrWhiteSpace(s.Where));
        });
        Assert.Equal(ShortcutTable.All.Count, ShortcutTable.Grouped().Sum(g => g.Entries.Count));
    }

    [Fact]
    public void No_gesture_is_used_twice_in_one_scope()
    {
        var clashes = ShortcutTable.All.GroupBy(s => (s.Scope, s.Keys)).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.Empty(clashes);
    }

    [Fact]
    public void A_main_window_gesture_is_not_reused_inside_the_main_window()
    {
        var main = ShortcutTable.All.Where(s => s.Scope == ShortcutScope.MainWindow).Select(s => s.Keys).ToHashSet();
        var inner = ShortcutTable.All.Where(s => ShortcutTable.IsInsideMainWindow(s.Scope));
        Assert.DoesNotContain(inner, s => main.Contains(s.Keys));
    }

    [Fact]
    public void An_every_window_gesture_is_not_reused_anywhere_else()
    {
        // AnyWindow keys are bound on the main window AND handled in every tool window, so they may clash with nothing.
        var everywhere = ShortcutTable.All.Where(s => s.Scope == ShortcutScope.AnyWindow).Select(s => s.Keys).ToHashSet();
        Assert.DoesNotContain(ShortcutTable.All, s => s.Scope != ShortcutScope.AnyWindow && everywhere.Contains(s.Keys));
    }

    [Theory]
    [InlineData(ShortcutKey.V)]
    [InlineData(ShortcutKey.Z)]
    [InlineData(ShortcutKey.Y)]
    [InlineData(ShortcutKey.X)]
    [InlineData(ShortcutKey.A)]
    public void Paste_undo_redo_cut_and_select_all_count_as_text_box_keys(ShortcutKey key)
    {
        Assert.Contains(KeyChord.Ctrl(key), ShortcutTable.TextEditingKeys);
    }

    [Fact]
    public void Esc_and_Ctrl_W_are_used_only_for_closing()
    {
        var global = ShortcutTable.All.Where(s => s.Scope is ShortcutScope.MainWindow or ShortcutScope.AnyWindow or ShortcutScope.ToolWindow);
        Assert.DoesNotContain(global, s => s.Keys == new KeyChord(ShortcutKey.Escape) && s.Action != ShortcutAction.CloseDropDownOrWindow);
        Assert.DoesNotContain(global, s => s.Keys == KeyChord.Ctrl(ShortcutKey.W) && s.Action != ShortcutAction.CloseToolWindow);
    }

    [Fact]
    public void Window_wide_shortcuts_leave_text_box_keys_alone()
    {
        // Main-window, tool-window and every-window keys all fire while the cursor is in a text box (Find's query, a filter box...).
        // Esc is the one exception: a box that uses Esc (a filter box clearing itself) handles it first.
        var main = ShortcutTable.All.Where(s => s.Scope is ShortcutScope.MainWindow or ShortcutScope.ToolWindow or ShortcutScope.AnyWindow
                                                && s.Action != ShortcutAction.CloseDropDownOrWindow);
        Assert.DoesNotContain(main, s => ShortcutTable.TextEditingKeys.Contains(s.Keys));
        // Alt+letter belongs to the menu's access keys; a plain letter or digit belongs to typing.
        Assert.DoesNotContain(main, s => s.Keys.Modifiers.HasFlag(ShortcutModifiers.Alt));
        Assert.DoesNotContain(main, s => s.Keys.Modifiers is ShortcutModifiers.None or ShortcutModifiers.Shift
                                         && s.Keys.Key is not (ShortcutKey.F1 or ShortcutKey.F2 or ShortcutKey.F5 or ShortcutKey.F6));
    }

    [Theory]
    [InlineData("Restart")]
    [InlineData("Start")]
    [InlineData("Mute")]
    [InlineData("OutOfService")]
    [InlineData("Release")]
    [InlineData("Acknowledge")]
    [InlineData("Ack")]
    [InlineData("ReadOnlyOff")]
    [InlineData("Join")]
    [InlineData("Mstp")]
    public void Nothing_risky_has_a_shortcut(string word)
    {
        Assert.DoesNotContain(Enum.GetNames<ShortcutAction>(), n => n.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_only_write_related_shortcut_opens_a_confirmation_and_says_so()
    {
        var write = ShortcutTable.For(ShortcutAction.OpenWriteConfirmation);
        Assert.Equal(ShortcutScope.ValueBox, write.Scope);
        Assert.Contains("confirm", write.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("...", write.Name);
        // Read-only has a shortcut only to turn it ON.
        Assert.Contains("on", ShortcutTable.For(ShortcutAction.ReadOnlyOn).Name);
    }

    [Theory]
    [InlineData(ShortcutAction.Scan, "F5")]
    [InlineData(ShortcutAction.OpenJob, "Ctrl+O")]
    [InlineData(ShortcutAction.Alarms, "Ctrl+Shift+A")]
    [InlineData(ShortcutAction.DevicesPane, "Ctrl+1")]
    [InlineData(ShortcutAction.PreviousPane, "Shift+F6")]
    [InlineData(ShortcutAction.CloseDropDownOrWindow, "Esc")]
    [InlineData(ShortcutAction.OpenWriteConfirmation, "Ctrl+Enter")]
    public void Keys_are_written_as_Windows_menus_write_them(ShortcutAction action, string text)
    {
        Assert.Equal(text, ShortcutTable.KeysFor(action));
    }

    [Theory]
    [InlineData("Find the devices.", "Find the devices (F5).")]
    [InlineData("Find the devices", "Find the devices (F5)")]
    [InlineData("Find the devices (F5).", "Find the devices (F5).")]
    [InlineData("Scan...", "Scan... (F5)")]
    public void Tooltips_get_the_keys_once(string tooltip, string expected)
    {
        Assert.Equal(expected, ShortcutTable.WithKeys(tooltip, ShortcutAction.Scan));
    }

    [Fact]
    public void The_known_shortcuts_stay_where_people_learned_them()
    {
        Assert.Equal("F5", ShortcutTable.KeysFor(ShortcutAction.Scan));
        Assert.Equal("Ctrl+F", ShortcutTable.KeysFor(ShortcutAction.Find));
        Assert.Equal("F1", ShortcutTable.KeysFor(ShortcutAction.Lessons));
        Assert.Equal("Ctrl+S", ShortcutTable.KeysFor(ShortcutAction.SaveJob));
    }

    [Fact]
    public void The_filter_key_is_not_Find_and_works_in_every_window()
    {
        // Ctrl+F stays Find (as shipped); the filter boxes get Ctrl+Shift+F, in the main window and in tool windows alike.
        var filter = ShortcutTable.For(ShortcutAction.FilterList);
        Assert.Equal("Ctrl+Shift+F", filter.Keys.Text);
        Assert.Equal(ShortcutScope.AnyWindow, filter.Scope);
        Assert.NotEqual(ShortcutTable.For(ShortcutAction.Find).Keys, filter.Keys);
    }

    [Fact]
    public void Check_device_has_a_key_and_says_it_only_reads()
    {
        var check = ShortcutTable.For(ShortcutAction.CheckDevice);
        Assert.Equal("Ctrl+K", check.Keys.Text);
        Assert.Contains("Reads only", check.Detail, StringComparison.Ordinal);
    }
}
