using Clearloft.Core.Lists;
using Clearloft.Localization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Clearloft.App.Controls;

/// <summary>
/// A column header that sorts its column. It shows an arrow when the list is sorted by this column.
/// The view model decides what a click does: this control only raises <see cref="SortRequested"/>.
/// </summary>
public sealed partial class SortHeader : UserControl
{
    private const string UpArrow = "▲";
    private const string DownArrow = "▼";

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(SortHeader), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty ColumnProperty = DependencyProperty.Register(
        nameof(Column), typeof(string), typeof(SortHeader), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty SortProperty = DependencyProperty.Register(
        nameof(Sort), typeof(SortState), typeof(SortHeader), new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty FirstDirectionProperty = DependencyProperty.Register(
        nameof(FirstDirection), typeof(SortDirection), typeof(SortHeader), new PropertyMetadata(SortDirection.Ascending));

    public static readonly DependencyProperty IsDefaultColumnProperty = DependencyProperty.Register(
        nameof(IsDefaultColumn), typeof(bool), typeof(SortHeader), new PropertyMetadata(false, OnChanged));

    public SortHeader()
    {
        InitializeComponent();
        RegisterPropertyChangedCallback(HorizontalContentAlignmentProperty, (_, _) => ApplyAlignment());
        ApplyAlignment();
        Refresh();
    }

    /// <summary>Raised on a click, with the <see cref="Column"/> key.</summary>
    public event EventHandler<string>? SortRequested;

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>The key of the column in the view model.</summary>
    public string Column
    {
        get => (string)GetValue(ColumnProperty);
        set => SetValue(ColumnProperty, value);
    }

    /// <summary>The sort of the list. Null means source order.</summary>
    public SortState? Sort
    {
        get => (SortState?)GetValue(SortProperty);
        set => SetValue(SortProperty, value);
    }

    /// <summary>The direction a first click on this column starts with.</summary>
    public SortDirection FirstDirection
    {
        get => (SortDirection)GetValue(FirstDirectionProperty);
        set => SetValue(FirstDirectionProperty, value);
    }

    /// <summary>With no <see cref="Sort"/> (source order), true shows a descending arrow on this column.</summary>
    public bool IsDefaultColumn
    {
        get => (bool)GetValue(IsDefaultColumnProperty);
        set => SetValue(IsDefaultColumnProperty, value);
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((SortHeader)d).Refresh();

    private void ApplyAlignment()
    {
        HeaderButton.HorizontalContentAlignment = HorizontalContentAlignment;
    }

    private void Refresh()
    {
        Label.Text = Text;

        SortDirection? direction = null;
        if (Sort is { } sort)
        {
            if (string.Equals(sort.Column, Column, StringComparison.Ordinal))
            {
                direction = sort.Direction;
            }
        }
        else if (IsDefaultColumn)
        {
            direction = SortDirection.Descending;
        }

        Arrow.Visibility = direction is null ? Visibility.Collapsed : Visibility.Visible;
        Arrow.Text = direction == SortDirection.Ascending ? UpArrow : DownArrow;
        AutomationProperties.SetName(
            HeaderButton,
            direction switch
            {
                SortDirection.Ascending => Loc.Format("Sort_Ascending", Text),
                SortDirection.Descending => Loc.Format("Sort_Descending", Text),
                _ => Text,
            });
    }

    private void HeaderButton_Click(object sender, RoutedEventArgs e) => SortRequested?.Invoke(this, Column);
}
