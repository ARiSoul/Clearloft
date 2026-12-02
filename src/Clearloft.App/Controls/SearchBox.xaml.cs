using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using VirtualKey = Windows.System.VirtualKey;

namespace Clearloft.App.Controls;

/// <summary>
/// A search field. Raises <see cref="QueryChanged"/> with the trimmed query, once, after the user stops typing.
/// </summary>
public sealed partial class SearchBox : UserControl
{
    /// <summary>Wait after the last key before the query is raised.</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(300);

    public static readonly DependencyProperty PlaceholderTextProperty = DependencyProperty.Register(
        nameof(PlaceholderText), typeof(string), typeof(SearchBox),
        new PropertyMetadata(string.Empty, OnPlaceholderTextChanged));

    public static readonly DependencyProperty MinLengthProperty = DependencyProperty.Register(
        nameof(MinLength), typeof(int), typeof(SearchBox), new PropertyMetadata(1));

    private readonly DispatcherQueueTimer _timer;

    /// <summary>The placeholder is also the field's accessible name: a placeholder alone is only a hint.</summary>
    private static void OnPlaceholderTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var box = (SearchBox)d;
        var text = (string)e.NewValue;
        box.Input.PlaceholderText = text;
        AutomationProperties.SetName(box.Input, text);
    }

    public SearchBox()
    {
        InitializeComponent();
        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = Delay;
        _timer.IsRepeating = false;
        _timer.Tick += (_, _) => Raise();
    }

    /// <summary>Raised with the trimmed query, or an empty query when the text is shorter than <see cref="MinLength"/>.</summary>
    public event EventHandler<string>? QueryChanged;

    public string PlaceholderText
    {
        get => (string)GetValue(PlaceholderTextProperty);
        set => SetValue(PlaceholderTextProperty, value);
    }

    /// <summary>The fewest characters, after trimming, that make a query.</summary>
    public int MinLength
    {
        get => (int)GetValue(MinLengthProperty);
        set => SetValue(MinLengthProperty, value);
    }

    /// <summary>Empties the field. Raises an empty query, as Esc does.</summary>
    public void Clear() => Input.Text = string.Empty;

    private void Input_TextChanged(object sender, TextChangedEventArgs e)
    {
        _timer.Stop();
        if (Input.Text.Length == 0)
        {
            // Clear (button or Esc): no wait.
            Raise();
            return;
        }

        _timer.Start();
    }

    private void Input_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape || Input.Text.Length == 0)
        {
            return;
        }

        Input.Text = string.Empty;
        e.Handled = true;
    }

    private void Raise()
    {
        _timer.Stop();
        string query = Input.Text.Trim();
        QueryChanged?.Invoke(this, query.Length < MinLength ? string.Empty : query);
    }
}
