using System.ComponentModel;
using Microsoft.UI.Xaml;

namespace Clearloft.App;

/// <summary>
/// Shared state of the Folders columns, for the header and every row template. The window sets it from
/// the width of the list: below the width where the Name column would go under its minimum, the
/// "% of parent" bar and percentage hide, so the name keeps its room.
/// </summary>
public sealed class ColumnLayout : INotifyPropertyChanged
{
    private Visibility _barVisibility = Visibility.Visible;

    public event PropertyChangedEventHandler? PropertyChanged;

    public Visibility BarVisibility
    {
        get => _barVisibility;
        set
        {
            if (_barVisibility != value)
            {
                _barVisibility = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BarVisibility)));
            }
        }
    }
}
