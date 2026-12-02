using Microsoft.UI.Xaml;

namespace Clearloft.App;

/// <summary>
/// Shared state of the Folders columns, for the header and every row template. The window sets it from
/// the width of the list: below the width where the Name column would go under its minimum, the
/// "% of parent" bar and percentage hide, so the name keeps its room. A dependency object, so every
/// <c>{Binding}</c> to it resolves without reflection.
/// </summary>
public sealed partial class ColumnLayout : DependencyObject
{
    public static readonly DependencyProperty BarVisibilityProperty = DependencyProperty.Register(
        nameof(BarVisibility), typeof(Visibility), typeof(ColumnLayout), new PropertyMetadata(Visibility.Visible));

    public Visibility BarVisibility
    {
        get => (Visibility)GetValue(BarVisibilityProperty);
        set => SetValue(BarVisibilityProperty, value);
    }
}
