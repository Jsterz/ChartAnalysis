using System.Windows;

namespace ChartAnalysis;

/// <summary>
/// Marks a plain <see cref="System.Windows.Controls.Button"/> as a toggled-on control
/// (auto mode, newsfeed, menu, important). The button styles react to this in a trigger,
/// so the active look still yields to the disabled state instead of being pinned by
/// local values.
/// </summary>
public static class ToggleButtonState
{
    public static readonly DependencyProperty IsActiveProperty =
        DependencyProperty.RegisterAttached(
            "IsActive",
            typeof(bool),
            typeof(ToggleButtonState),
            new FrameworkPropertyMetadata(false));

    public static bool GetIsActive(DependencyObject element) =>
        (bool)element.GetValue(IsActiveProperty);

    public static void SetIsActive(DependencyObject element, bool value) =>
        element.SetValue(IsActiveProperty, value);
}
