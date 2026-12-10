using System.Collections.ObjectModel;
using Clearloft.Core;
using Clearloft.Localization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Clearloft.App.ViewModels;

/// <summary>
/// The drives and their free space. A drive keeps its item when its numbers change, so the list keeps its focus. Use it
/// on the UI thread only. This type has no UI dependency: the tests compile it directly.
/// </summary>
public sealed class DriveListViewModel(IDriveService service)
{
    private bool _isReading;

    /// <summary>Changes when the list gets newer data, or must get no more: an older query is then not shown.</summary>
    private int _version;

    public ObservableCollection<DriveItemViewModel> Items { get; } = [];

    /// <summary>Reads the drives now.</summary>
    public void Load()
    {
        _version++;
        Show(service.GetDrives());
    }

    /// <summary>
    /// Reads the drives off the UI thread. One query runs at a time: a drive that is away can hold it for a long time,
    /// and a call during that time does nothing.
    /// </summary>
    public async Task RefreshAsync()
    {
        if (_isReading)
        {
            return;
        }

        _isReading = true;
        int version = _version;
        try
        {
            IReadOnlyList<DriveSummary> drives = await Task.Run(service.GetDrives);
            if (version == _version)
            {
                Show(drives);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The old numbers stay. The next read of the followed folder asks again.
        }
        finally
        {
            _isReading = false;
        }
    }

    /// <summary>Call it when the window closes: a query that still runs is not shown.</summary>
    public void Discard() => _version++;

    private void Show(IReadOnlyList<DriveSummary> drives)
    {
        for (int i = Items.Count - 1; i >= 0; i--)
        {
            if (!drives.Any(d => d.RootPath == Items[i].RootPath))
            {
                Items.RemoveAt(i);
            }
        }

        // Windows gives the drives in the order of their letters, so the items that stay are in the right order.
        for (int i = 0; i < drives.Count; i++)
        {
            if (i < Items.Count && Items[i].RootPath == drives[i].RootPath)
            {
                Items[i].Update(drives[i]);
            }
            else
            {
                Items.Insert(i, new DriveItemViewModel(drives[i]));
            }
        }

        while (Items.Count > drives.Count)
        {
            Items.RemoveAt(Items.Count - 1);
        }
    }
}

/// <summary>One drive. Only a value that changed raises an event.</summary>
public sealed partial class DriveItemViewModel : ObservableObject
{
    public DriveItemViewModel(DriveSummary drive)
    {
        RootPath = drive.RootPath;
        Title = string.Empty;
        Subtitle = string.Empty;
        Update(drive);
    }

    public string RootPath { get; }

    [ObservableProperty]
    public partial string Title { get; private set; }

    [ObservableProperty]
    public partial string Subtitle { get; private set; }

    [ObservableProperty]
    public partial double UsedPercent { get; private set; }

    public void Update(DriveSummary drive)
    {
        ArgumentNullException.ThrowIfNull(drive);
        Title = $"{(string.IsNullOrWhiteSpace(drive.Label) ? Loc.Get("Drive_LocalDisk") : drive.Label)} ({drive.RootPath.TrimEnd('\\')})";
        Subtitle = Loc.Format("Drive_Subtitle", ByteSize.Format(drive.FreeBytes), ByteSize.Format(drive.TotalBytes), drive.Format);
        UsedPercent = drive.UsedFraction * 100;
    }
}
