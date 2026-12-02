using System.Collections.ObjectModel;
using Clearloft.Agent.Contracts;
using Clearloft.App.Services;
using Clearloft.Core;
using Clearloft.Localization;
using Clearloft.Memory;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;

namespace Clearloft.App.ViewModels;

/// <summary>The Memory view: polls the memory source every 2 seconds while it is visible.</summary>
public sealed partial class MemoryViewModel(IMemoryViewSource source) : ObservableObject
{
    /// <summary>The time between two polls.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    private DispatcherQueueTimer? _timer;
    private CancellationTokenSource? _cts;
    private bool _visible;
    private bool _refreshing;

    /// <summary>True when this visible session already wrote a failed refresh to the crash log.</summary>
    private bool _failureLogged;

    /// <summary>Raised on the UI thread after each new view was applied (the numbers and the apps list).</summary>
    public event EventHandler? Updated;

    /// <summary>The apps, largest first. Items are updated in place, so the list does not flicker.</summary>
    public ObservableCollection<AppMemoryItemViewModel> Apps { get; } = [];

    [ObservableProperty]
    public partial string? SelectedAppId { get; set; }

    [ObservableProperty]
    public partial string InUseText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string CommitText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string PoolsText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string CompressedText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasCompressed { get; private set; }

    [ObservableProperty]
    public partial string DriverLeakText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasDriverLeak { get; private set; }

    [ObservableProperty]
    public partial string CommitWarningText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasCommitWarning { get; private set; }

    [ObservableProperty]
    public partial string UnreadableText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasUnreadable { get; private set; }

    /// <summary>True when no agent answers, so there is no history and no leak detection.</summary>
    [ObservableProperty]
    public partial bool ShowsLiveOnly { get; private set; }

    /// <summary>The share of the physical memory that apps use (0 to 1).</summary>
    [ObservableProperty]
    public partial double InUse { get; private set; }

    /// <summary>The share that is modified, or 0 when Windows does not report it.</summary>
    [ObservableProperty]
    public partial double Modified { get; private set; }

    /// <summary>The share that is standby, or 0 when Windows does not report it.</summary>
    [ObservableProperty]
    public partial double Standby { get; private set; }

    /// <summary>The share that is free (available, when the list counters are not known).</summary>
    [ObservableProperty]
    public partial double Free { get; private set; }

    /// <summary>Selects an app, for example from a leak notice.</summary>
    public void Select(string appId) => SelectedAppId = appId;

    /// <summary>Starts the 2-second polling (the first poll at once) or stops it.</summary>
    public void SetVisible(bool visible)
    {
        if (visible == _visible)
        {
            return;
        }

        _visible = visible;
        if (visible)
        {
            _failureLogged = false;
            _cts = new CancellationTokenSource();
            _timer ??= CreateTimer();
            _timer.Start();
            _ = TickAsync();
        }
        else
        {
            _timer?.Stop();
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
        }
    }

    private DispatcherQueueTimer CreateTimer()
    {
        DispatcherQueueTimer timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        timer.Interval = PollInterval;
        timer.Tick += (_, _) => _ = TickAsync();
        return timer;
    }

    private async Task TickAsync()
    {
        try
        {
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            // A failure repeats every 2 seconds: one log per visible session is enough.
            if (!_failureLogged)
            {
                _failureLogged = true;
                CrashLog.Write(ex);
            }
        }
    }

    /// <summary>Gets one view and applies it. The source itself asks a warming-up agent once more.</summary>
    private async Task RefreshAsync()
    {
        // One refresh at a time: skip this tick when the last one is still running.
        if (_refreshing || _cts is null)
        {
            return;
        }

        _refreshing = true;
        CancellationToken ct = _cts.Token;
        try
        {
            // No ConfigureAwait(false): the update below must run on the UI thread.
            MemoryViewResult result = await source.GetAsync(ct);
            if (!ct.IsCancellationRequested)
            {
                Apply(result);
            }
        }
        catch (OperationCanceledException)
        {
            // The view was hidden.
        }
        catch (InvalidOperationException)
        {
            // The local reader failed: keep the last numbers and try again at the next tick.
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void Apply(MemoryViewResult result)
    {
        ShowsLiveOnly = !result.FromAgent;
        if (result.View is not { } view)
        {
            // The agent is warming up: keep what is shown (nothing at first) until it has a view.
            return;
        }

        SystemMemory sys = view.System;

        long used = Math.Max(0, sys.TotalPhysicalBytes - sys.AvailablePhysicalBytes);
        InUseText = Loc.Format("Memory_InUse", ByteSize.Format(used), ByteSize.Format(sys.TotalPhysicalBytes));
        CommitText = Loc.Format("Memory_Commit", ByteSize.Format(sys.CommitChargeBytes), ByteSize.Format(sys.CommitLimitBytes));
        PoolsText = Loc.Format("Memory_Pools", ByteSize.Format(sys.KernelPagedBytes), ByteSize.Format(sys.KernelNonPagedBytes));
        HasCompressed = sys.CompressedBytes is not null;
        CompressedText = sys.CompressedBytes is { } compressed ? Loc.Format("Memory_Compressed", ByteSize.Format(compressed)) : string.Empty;
        ApplyComposition(sys);

        MemoryWarning? driver = view.Warnings.FirstOrDefault(w => w.Kind == MemoryWarningKind.DriverLeak);
        HasDriverLeak = driver is not null;
        DriverLeakText = driver is null ? string.Empty : Loc.Format("Memory_DriverLeak", ByteSize.Format(driver.Bytes));

        MemoryWarning? commit = view.Warnings.FirstOrDefault(w => w.Kind == MemoryWarningKind.CommitNearLimit);
        HasCommitWarning = commit is not null;
        CommitWarningText = commit is null
            ? string.Empty
            : Loc.Format("Memory_CommitNearLimit", ByteSize.Format(commit.Bytes), ByteSize.Format(sys.CommitLimitBytes));

        HasUnreadable = view.UnreadableProcesses > 0;
        UnreadableText = HasUnreadable ? Loc.Format("Memory_Unreadable", view.UnreadableProcesses) : string.Empty;

        UpdateApps(view);
        Updated?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyComposition(SystemMemory sys)
    {
        double total = sys.TotalPhysicalBytes;
        if (total <= 0)
        {
            InUse = Modified = Standby = Free = 0;
            return;
        }

        if (sys.StandbyBytes is { } standby && sys.ModifiedBytes is { } modified && sys.FreeBytes is { } free)
        {
            Modified = Share(modified, total);
            Standby = Share(standby, total);
            Free = Share(free, total);
            InUse = Math.Max(0, 1 - Modified - Standby - Free);
        }
        else
        {
            // Without the list counters the bar shows in use and free only.
            Modified = 0;
            Standby = 0;
            Free = Share(sys.AvailablePhysicalBytes, total);
            InUse = 1 - Free;
        }
    }

    private static double Share(long bytes, double total) => Math.Clamp(bytes / total, 0, 1);

    /// <summary>Updates the list by id: existing items in place, new ones inserted, missing ones removed.</summary>
    private void UpdateApps(MemoryView view)
    {
        var ids = new HashSet<string>(view.Apps.Select(a => a.Id), StringComparer.Ordinal);
        for (int i = Apps.Count - 1; i >= 0; i--)
        {
            if (!ids.Contains(Apps[i].Id))
            {
                Apps.RemoveAt(i);
            }
        }

        for (int i = 0; i < view.Apps.Count; i++)
        {
            AppMemoryView app = view.Apps[i];
            int current = -1;
            for (int j = i; j < Apps.Count; j++)
            {
                if (string.Equals(Apps[j].Id, app.Id, StringComparison.Ordinal))
                {
                    current = j;
                    break;
                }
            }

            if (current < 0)
            {
                Apps.Insert(i, new AppMemoryItemViewModel(app, view.AtUtc));
                continue;
            }

            if (current != i)
            {
                Apps.Move(current, i);
            }

            Apps[i].Update(app, view.AtUtc);
        }
    }
}
