using System.Globalization;
using Clearloft.Agent.Contracts;
using Clearloft.Core;
using Clearloft.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Clearloft.App.ViewModels;

/// <summary>One app in the Memory view. The view model updates the same item in place from each new view.</summary>
public sealed partial class AppMemoryItemViewModel : ObservableObject
{
    /// <summary>The width of the trend box in device-independent pixels.</summary>
    public const double TrendWidth = 96;

    /// <summary>The height of the trend box in device-independent pixels.</summary>
    public const double TrendHeight = 24;

    private long[]? _trend;

    public AppMemoryItemViewModel(AppMemoryView view, DateTime? nowUtc = null)
    {
        Id = view.Id;
        Name = view.Name;
        ProcessText = string.Empty;
        PrivateText = string.Empty;
        WorkingSetText = string.Empty;
        LeakText = string.Empty;
        TrendPoints = [];
        Update(view, nowUtc);
    }

    public string Id { get; }

    /// <summary>False when the agent never restarts this app.</summary>
    public bool CanRestart { get; private set; }

    [ObservableProperty]
    public partial string Name { get; private set; }

    /// <summary>The number of processes, as the column shows it.</summary>
    [ObservableProperty]
    public partial int ProcessCount { get; private set; }

    /// <summary>The number of processes in words, for screen readers.</summary>
    [ObservableProperty]
    public partial string ProcessText { get; private set; }

    /// <summary>The path of the app's program, or null when the agent could not read it. For the search.</summary>
    public string? Path { get; private set; }

    /// <summary>The private bytes, for the sort.</summary>
    public long PrivateBytes { get; private set; }

    /// <summary>The working set, for the sort.</summary>
    public long WorkingSetBytes { get; private set; }

    /// <summary>The query of the apps search, for the highlight. Empty when there is none.</summary>
    [ObservableProperty]
    public partial string MatchQuery { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PrivateText { get; private set; }

    [ObservableProperty]
    public partial string WorkingSetText { get; private set; }

    /// <summary>The growth notice, or an empty text when the app does not leak.</summary>
    [ObservableProperty]
    public partial string LeakText { get; private set; }

    [ObservableProperty]
    public partial bool HasLeak { get; private set; }

    /// <summary>The points of a polyline in a 96x24 box; empty when the trend has no value.</summary>
    [ObservableProperty]
    public partial PointCollection TrendPoints { get; private set; }

    /// <summary>The app name: the list item's name for screen readers and UI Automation.</summary>
    public override string ToString() => Name;

    /// <summary>Copies the numbers of a new view into this item.</summary>
    /// <param name="view">The new numbers of the same app.</param>
    /// <param name="nowUtc">The time of the view, for the age of a leak; null uses the clock.</param>
    public void Update(AppMemoryView view, DateTime? nowUtc = null)
    {
        Name = view.Name;
        CanRestart = view.CanRestart;
        Path = view.Path;
        ProcessCount = view.ProcessCount;
        PrivateBytes = view.PrivateBytes;
        WorkingSetBytes = view.WorkingSetBytes;
        ProcessText = view.ProcessCount == 1
            ? Loc.Get("Memory_OneProcess")
            : Loc.Format("Memory_Processes", view.ProcessCount);
        PrivateText = ByteSize.Format(view.PrivateBytes);
        WorkingSetText = ByteSize.Format(view.WorkingSetBytes);

        if (view.Leak is { } leak)
        {
            double hours = Math.Max(0, ((nowUtc ?? DateTime.UtcNow) - leak.SinceUtc).TotalHours);
            LeakText = Loc.Format("Memory_Growing", hours.ToString("0.#", CultureInfo.CurrentCulture),
                ByteSize.Format(leak.GrowthBytes));
            HasLeak = true;
        }
        else
        {
            LeakText = string.Empty;
            HasLeak = false;
        }

        // Each poll brings new arrays (from the pipe or the local reader), but the values change only when the
        // history records: build the points only when the values differ.
        if (_trend is null || !view.Trend.AsSpan().SequenceEqual(_trend))
        {
            _trend = view.Trend;
            TrendPoints = BuildPoints(view.Trend);
        }
    }

    /// <summary>
    /// Points for a polyline: x evenly spaced over the box, y scaled to the smallest and largest value of this
    /// trend (a flat line in the middle when they are equal). Values of -1 have no point.
    /// </summary>
    internal static PointCollection BuildPoints(long[] trend)
    {
        var points = new PointCollection();
        long min = long.MaxValue;
        long max = long.MinValue;
        foreach (long value in trend)
        {
            if (value < 0)
            {
                continue;
            }

            min = Math.Min(min, value);
            max = Math.Max(max, value);
        }

        if (min > max)
        {
            return points;
        }

        double step = trend.Length > 1 ? TrendWidth / (trend.Length - 1) : 0;
        for (int i = 0; i < trend.Length; i++)
        {
            if (trend[i] < 0)
            {
                continue;
            }

            double y = min == max
                ? TrendHeight / 2
                : TrendHeight - (trend[i] - min) / (double)(max - min) * TrendHeight;
            points.Add(new Point(i * step, y));
        }

        return points;
    }
}
