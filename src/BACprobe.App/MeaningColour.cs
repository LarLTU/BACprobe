using System.Windows;
using System.Windows.Controls;
using BACprobe.Core.Display;

namespace BACprobe.App;

/// <summary>
/// <c>app:MeaningColour.Of="{Binding StatusMeaning}"</c> on a TextBlock: paints it with that meaning's theme brush (FaultBrush,
/// AlarmBrush, ...) as a resource reference, so a theme switch repaints it like DynamicResource would; None leaves the normal colour.
/// One place for "which colour means what", instead of a DataTrigger per state in every window.
/// </summary>
public static class MeaningColour
{
    public static readonly DependencyProperty OfProperty = DependencyProperty.RegisterAttached(
        "Of", typeof(Meaning), typeof(MeaningColour), new PropertyMetadata(Meaning.None, OnChanged));

    public static Meaning GetOf(DependencyObject d) => (Meaning)d.GetValue(OfProperty);
    public static void SetOf(DependencyObject d, Meaning value) => d.SetValue(OfProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock text) return;
        if (Meanings.BrushKey((Meaning)e.NewValue) is { } key) text.SetResourceReference(TextBlock.ForegroundProperty, key);
        else text.ClearValue(TextBlock.ForegroundProperty);
    }
}
