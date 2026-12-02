using System.Collections.ObjectModel;
using System.Globalization;
using Clearloft.Agent.Contracts;
using Clearloft.App.Services;
using Clearloft.Core;
using Clearloft.Core.Lists;
using Clearloft.Localization;
using Clearloft.Memory;
using Clearloft.Memory.Startup;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;

namespace Clearloft.App.ViewModels;

/// <summary>
/// The Memory view: polls the memory source every 2 seconds while it is visible. Focus mode and Restart go to the
/// agent through <see cref="IMemoryActions"/>; the state shown always comes from the polled view.
/// </summary>
public sealed partial class MemoryViewModel(
    IMemoryViewSource source,
    IMemoryActions actions,
    IDialogService dialogs,
    IShellService shell,
    Func<StartupCatalog> createStartupCatalog)
    : ObservableObject
{
    /// <summary>The time between two polls.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    /// <summary>How long the switch keeps the requested value while the polled view still shows the old one.</summary>
    private static readonly TimeSpan FocusRequestHold = TimeSpan.FromSeconds(5);

    private DispatcherQueueTimer? _timer;
    private CancellationTokenSource? _cts;
    private bool _visible;
    private bool _refreshing;
    private bool _refreshAgain;

    /// <summary>The focus state of the last polled view (on for every phase but Off).</summary>
    private bool _polledFocusOn;

    /// <summary>The value the user asked for, until the polled view shows it or the hold time ends.</summary>
    private bool? _focusRequest;
    private long _focusRequestUntil;

    /// <summary>True while a focus request is on its way to the agent.</summary>
    private bool _focusSending;

    /// <summary>True while a restart or end request is on its way to the agent.</summary>
    private bool _actionSending;

    /// <summary>The restart or end status of the last polled view.</summary>
    private AppActionStatus? _action;

    /// <summary>True when the agent has sent a startup list at least once.</summary>
    private bool _startupListed;

    /// <summary>True when this visible session already wrote a failed refresh to the crash log.</summary>
    private bool _failureLogged;

    private readonly FilteredList<AppMemoryItemViewModel> _visibleApps = new();
    private readonly FilteredList<StartupAppItemViewModel> _visibleStartup = new();
    private string _appQuery = string.Empty;
    private bool _growingOnly;
    private string _startupQuery = string.Empty;
    private bool _runningOnly;
    private bool _onOnly;

    /// <summary>Raised on the UI thread after each new view was applied (the numbers and the apps list).</summary>
    public event EventHandler? Updated;

    /// <summary>Raised when the apps search and filter must be emptied (a selection from outside that they hide).</summary>
    public event Action? AppFilterClearRequested;

    /// <summary>
    /// The apps, in the agent's order (largest first). Items are updated in place, so the list does not flicker.
    /// The list shows <see cref="VisibleApps"/>.
    /// </summary>
    public ObservableCollection<AppMemoryItemViewModel> Apps { get; } = [];

    /// <summary>The apps that match the search and the filter, in <see cref="AppSort"/>.</summary>
    public ObservableCollection<AppMemoryItemViewModel> VisibleApps => _visibleApps.Items;

    /// <summary>
    /// The apps that start with Windows, in the agent's order. Items are updated in place, so the switches do not jump.
    /// The list shows <see cref="VisibleStartupApps"/>.
    /// </summary>
    public ObservableCollection<StartupAppItemViewModel> StartupApps { get; } = [];

    /// <summary>The startup apps that match the search and the filters, in <see cref="StartupSort"/>.</summary>
    public ObservableCollection<StartupAppItemViewModel> VisibleStartupApps => _visibleStartup.Items;

    /// <summary>The apps list's default sort: the agent's live order, which <see cref="AppSort"/> null stands for.</summary>
    private static readonly SortState DefaultAppSort = new(AppColumn.Private, SortDirection.Descending);

    /// <summary>The Start with Windows list's default sort: the agent's order, which <see cref="StartupSort"/> null stands for.</summary>
    private static readonly SortState DefaultStartupSort = new(StartupColumn.MemoryNow, SortDirection.Descending);

    /// <summary>The sort of the apps list. Null (the default) follows the agent's order at every sample. Kept for the session.</summary>
    [ObservableProperty]
    public partial SortState? AppSort { get; private set; }

    /// <summary>The sort of the Start with Windows list. Null (the default) keeps the agent's order. Kept for the session.</summary>
    [ObservableProperty]
    public partial SortState? StartupSort { get; private set; }

    /// <summary>The no-match text of the apps list, or empty.</summary>
    [ObservableProperty]
    public partial string AppSearchSummary { get; private set; } = string.Empty;

    /// <summary>The no-match text of the Start with Windows list, or empty.</summary>
    [ObservableProperty]
    public partial string StartupSearchSummary { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string? SelectedAppId { get; set; }

    /// <summary>True when the Start with Windows tab is shown. The choice is kept for the session, not saved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsAppsTab), nameof(ShowsAppBar), nameof(ShowsStartupList), nameof(ShowsStartupEmpty), nameof(ShowsStartupNeedsAgent), nameof(ShowsStartupAdminHint))]
    public partial bool ShowsStartupTab { get; set; }

    /// <summary>True when the apps tab is shown.</summary>
    public bool ShowsAppsTab => !ShowsStartupTab;

    /// <summary>True when the selected-app bar is shown: the apps tab, and an app is selected.</summary>
    public bool ShowsAppBar => ShowsAppsTab && HasSelectedApp;

    /// <summary>
    /// True while the Start with Windows tab shows its apps: the search, the headers and the list. It stays true when a
    /// filter hides every app (the list then says that nothing matches).
    /// </summary>
    public bool ShowsStartupList => ShowsStartupTab && CanUseActions && StartupApps.Count > 0;

    /// <summary>True when the agent answers and lists no app.</summary>
    public bool ShowsStartupEmpty => ShowsStartupTab && CanUseActions && _startupListed && StartupApps.Count == 0;

    /// <summary>True when the list needs the agent and none answers.</summary>
    public bool ShowsStartupNeedsAgent => ShowsStartupTab && !CanUseActions;

    /// <summary>True when an all-users entry is shown and this window cannot change it.</summary>
    public bool ShowsStartupAdminHint => ShowsStartupList && !shell.IsElevated && VisibleStartupApps.Any(a => a.IsAllUsers);

    /// <summary>The text of the last failed change of a startup entry.</summary>
    [ObservableProperty]
    public partial string StartupChangeFailedText { get; private set; } = string.Empty;

    /// <summary>True while the failed-change notice is open. The notice is closable, so the view may set it.</summary>
    [ObservableProperty]
    public partial bool HasStartupChangeFailed { get; set; }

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

    /// <summary>True when the last result came from the agent: focus mode and Restart need it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FocusDescriptionText), nameof(ShowsStartupList), nameof(ShowsStartupEmpty), nameof(ShowsStartupNeedsAgent), nameof(ShowsStartupAdminHint))]
    public partial bool CanUseActions { get; private set; }

    /// <summary>The state of the focus switch. Only <see cref="ToggleFocusCommand"/> sends a change to the agent.</summary>
    [ObservableProperty]
    public partial bool FocusOn { get; private set; }

    /// <summary>True when the agent answers and no focus request is on its way.</summary>
    [ObservableProperty]
    public partial bool CanToggleFocus { get; private set; }

    /// <summary>The text under the switch: what focus mode does, or that it needs the agent.</summary>
    public string FocusDescriptionText => Loc.Get(CanUseActions ? "Memory_FocusHint" : "Memory_FocusNeedsAgent");

    /// <summary>True while the agent reports a focus phase other than Off.</summary>
    [ObservableProperty]
    public partial bool HasFocusCard { get; private set; }

    [ObservableProperty]
    public partial string FocusStatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string NotChangedText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasNotChanged { get; private set; }

    [ObservableProperty]
    public partial string FocusBeforeText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string FocusAfterText { get; private set; } = string.Empty;

    /// <summary>True when the agent has measured the memory before the change.</summary>
    [ObservableProperty]
    public partial bool HasFocusEffect { get; private set; }

    /// <summary>True when the selected app is in the list: the view shows its actions.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsAppBar))]
    public partial bool HasSelectedApp { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestartCommand))]
    public partial bool CanRestart { get; private set; }

    /// <summary>The progress of the last restart or end, when it is for the selected app.</summary>
    [ObservableProperty]
    public partial string ActionText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasActionText { get; private set; }

    /// <summary>True when the selected app did not close after Restart: End and restart is offered.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EndAndRestartCommand))]
    public partial bool CanEndAndRestart { get; private set; }

    partial void OnSelectedAppIdChanged(string? value) => UpdateAppActions();

    /// <summary>Selects an app, for example from a leak notice. A search or filter that hides the app is emptied.</summary>
    public void Select(string appId)
    {
        if (IsAppFilterActive && !VisibleApps.Any(a => string.Equals(a.Id, appId, StringComparison.Ordinal)))
        {
            _appQuery = string.Empty;
            _growingOnly = false;
            AppFilterClearRequested?.Invoke();
            ApplyAppView(resort: true);
        }

        SelectedAppId = appId;
    }

    private bool IsAppFilterActive => _appQuery.Length > 0 || _growingOnly;

    private bool IsStartupFilterActive => _startupQuery.Length > 0 || _runningOnly || _onOnly;

    /// <summary>The query of the apps search box changed. It matches the name and the path.</summary>
    public void SearchApps(string? query)
    {
        _appQuery = query?.Trim() ?? string.Empty;
        ApplyAppView(resort: true);
        UpdateAppActions();
    }

    /// <summary>The Growing only filter changed: only the apps with a growth notice show.</summary>
    public void SetGrowingOnly(bool on)
    {
        _growingOnly = on;
        ApplyAppView(resort: true);
        UpdateAppActions();
    }

    /// <summary>
    /// A click on a header of the apps list. The default sort (Private, descending) is the live order (no sort): a
    /// click toggles from it, and a result equal to it goes back to the live order.
    /// </summary>
    [RelayCommand]
    private void SortApps(string? column)
    {
        if (string.IsNullOrEmpty(column))
        {
            return;
        }

        SortState next = (AppSort ?? DefaultAppSort).Toggle(column, AppColumn.FirstDirection(column));
        AppSort = next == DefaultAppSort ? null : next;
        ApplyAppView(resort: true);
    }

    /// <summary>The query of the Start with Windows search box changed. It matches the name and the publisher.</summary>
    public void SearchStartup(string? query)
    {
        _startupQuery = query?.Trim() ?? string.Empty;
        ApplyStartupView(resort: true);
    }

    /// <summary>The Running only filter changed: only the apps that have a memory value now show.</summary>
    public void SetRunningOnly(bool on)
    {
        _runningOnly = on;
        ApplyStartupView(resort: true);
    }

    /// <summary>The On only filter changed: only the entries that start with Windows show.</summary>
    public void SetOnOnly(bool on)
    {
        _onOnly = on;
        ApplyStartupView(resort: true);
    }

    /// <summary>
    /// A click on a header of the Start with Windows list. The default sort (Memory now, descending) is the agent's order
    /// (no sort), as for <see cref="SortApps"/>.
    /// </summary>
    [RelayCommand]
    private void SortStartup(string? column)
    {
        if (string.IsNullOrEmpty(column))
        {
            return;
        }

        SortState next = (StartupSort ?? DefaultStartupSort).Toggle(column, StartupColumn.FirstDirection(column));
        StartupSort = next == DefaultStartupSort ? null : next;
        ApplyStartupView(resort: true);
    }

    /// <summary>
    /// Shows the apps that match the search and the filter. With <paramref name="resort"/> false (a poll), the rows stay
    /// where they are and only new ones are placed; the default order (no sort) always follows the agent.
    /// </summary>
    private void ApplyAppView(bool resort)
    {
        string query = _appQuery;
        bool growingOnly = _growingOnly;
        foreach (AppMemoryItemViewModel app in Apps)
        {
            app.MatchQuery = query;
        }

        _visibleApps.Sync(
            Apps,
            a => (!growingOnly || a.HasLeak) && (TextMatch.Contains(a.Name, query) || TextMatch.Contains(a.Path, query)),
            AppSort is { } sort ? AppColumn.For(sort) : null,
            resort);

        AppSearchSummary = IsAppFilterActive && Apps.Count > 0 && VisibleApps.Count == 0
            ? Loc.Get("Search_NoAppMatch")
            : string.Empty;
    }

    /// <summary>Shows the startup apps that match the search and the filters, as <see cref="ApplyAppView"/> does.</summary>
    private void ApplyStartupView(bool resort)
    {
        string query = _startupQuery;
        bool runningOnly = _runningOnly;
        bool onOnly = _onOnly;
        foreach (StartupAppItemViewModel app in StartupApps)
        {
            app.MatchQuery = query;
        }

        _visibleStartup.Sync(
            StartupApps,
            a => (a.IsChangePending || ((!runningOnly || a.PrivateBytes is not null) && (!onOnly || a.IsOn)))
                 && (TextMatch.Contains(a.Name, query) || TextMatch.Contains(a.Publisher, query)),
            StartupSort is { } sort ? StartupColumn.For(sort) : null,
            resort);

        StartupSearchSummary = IsStartupFilterActive && StartupApps.Count > 0 && VisibleStartupApps.Count == 0
            ? Loc.Get("Search_NoMatch")
            : string.Empty;
        RaiseStartupVisibility();
    }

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
        // One refresh at a time. A tick skips while the last one runs; a refresh asked after a command runs once
        // more after it, so the view shows the agent's answer at once.
        if (_refreshing)
        {
            _refreshAgain = true;
            return;
        }

        _refreshing = true;
        try
        {
            do
            {
                _refreshAgain = false;
                if (_cts is null)
                {
                    return;
                }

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
            }
            while (_refreshAgain);
        }
        finally
        {
            _refreshing = false;
            _refreshAgain = false;
        }
    }

    private void Apply(MemoryViewResult result)
    {
        ShowsLiveOnly = !result.FromAgent;
        CanUseActions = result.FromAgent;
        CanToggleFocus = result.FromAgent && !_focusSending;
        if (!result.FromAgent)
        {
            // The local numbers have no focus mode and no restarts.
            ApplyFocus(null);
            _action = null;
            ClearStartup();
        }

        if (result.View is not { } view)
        {
            // The agent is warming up: keep what is shown (nothing at first) until it has a view.
            UpdateAppActions();
            return;
        }

        if (result.FromAgent)
        {
            ApplyFocus(view.Focus);
            _action = view.Action;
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
        if (result.FromAgent && view.Startup is { } startup)
        {
            UpdateStartup(startup);
        }

        UpdateAppActions();
        Updated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Shows the polled focus status: the switch, and the card while the phase is not Off.</summary>
    private void ApplyFocus(FocusStatus? status)
    {
        FocusPhase phase = status?.Phase ?? FocusPhase.Off;
        _polledFocusOn = phase != FocusPhase.Off;

        // Keep the user's value while the agent has not yet carried the request out.
        if (_focusRequest is bool requested
            && !_focusSending
            && (requested == _polledFocusOn || Environment.TickCount64 > _focusRequestUntil))
        {
            _focusRequest = null;
        }

        FocusOn = _focusRequest ?? _polledFocusOn;

        if (status is null || phase == FocusPhase.Off)
        {
            HasFocusCard = false;
            FocusStatusText = string.Empty;
            HasNotChanged = false;
            NotChangedText = string.Empty;
            HasFocusEffect = false;
            FocusBeforeText = string.Empty;
            FocusAfterText = string.Empty;
            return;
        }

        HasFocusCard = true;
        FocusStatusText = phase == FocusPhase.MeasuringBefore
            ? Loc.Get("Memory_FocusMeasuring")
            : Loc.Format("Memory_FocusOn", status.Changed, status.NotChanged);

        HasNotChanged = status.NotChangedApps.Count > 0;
        NotChangedText = HasNotChanged ? Loc.Format("Memory_FocusNotChanged", string.Join(", ", status.NotChangedApps)) : string.Empty;

        FocusEffect? effect = status.Effect;
        HasFocusEffect = effect is not null;
        if (effect is null)
        {
            FocusBeforeText = string.Empty;
            FocusAfterText = string.Empty;
            return;
        }

        FocusBeforeText = Loc.Format("Memory_FocusBefore", ByteSize.Format(effect.BeforeAvailableBytes),
            ByteSize.Format(effect.BeforeCommitBytes), FormatFaults(effect.BeforeHardFaultsPerSecond));
        FocusAfterText = effect.AfterAvailableBytes is long available && effect.AfterCommitBytes is long commit
            ? Loc.Format("Memory_FocusAfter", ByteSize.Format(available), ByteSize.Format(commit),
                FormatFaults(effect.AfterHardFaultsPerSecond))
            : Loc.Get("Memory_FocusAfterPending");
    }

    /// <summary>Pages read from disk per second, with one decimal; a dash when the counter could not be read.</summary>
    private static string FormatFaults(double? perSecond) =>
        perSecond is double value ? value.ToString("0.0", CultureInfo.CurrentCulture) : "—";

    /// <summary>The Restart and End and restart state of the selected app, from the last polled action.</summary>
    private void UpdateAppActions()
    {
        AppMemoryItemViewModel? app = SelectedApp();
        HasSelectedApp = app is not null;

        AppActionStatus? action = _action;
        bool running = action is { Phase: AppActionPhase.Closing or AppActionPhase.Ending };
        CanRestart = CanUseActions && app is { CanRestart: true } && !running && !_actionSending;

        AppActionStatus? mine = action is not null && app is not null
                                && string.Equals(action.AppId, app.Id, StringComparison.Ordinal)
            ? action
            : null;
        ActionText = mine is null ? string.Empty : Loc.Format(ActionKey(mine.Phase), string.IsNullOrEmpty(mine.AppName) ? app!.Name : mine.AppName);
        HasActionText = mine is not null;
        CanEndAndRestart = CanUseActions && mine is { Phase: AppActionPhase.NotClosed } && !_actionSending;
    }

    private static string ActionKey(AppActionPhase phase) => phase switch
    {
        AppActionPhase.Closing or AppActionPhase.Ending => "Memory_RestartClosing",
        AppActionPhase.Restarted => "Memory_RestartDone",
        AppActionPhase.NotClosed => "Memory_RestartNotClosed",
        AppActionPhase.StartFailed => "Memory_RestartStartFailed",
        _ => "Memory_RestartFailed",
    };

    private AppMemoryItemViewModel? SelectedApp()
    {
        string? id = SelectedAppId;
        // A selected app that the search or filter hides has no actions.
        return string.IsNullOrWhiteSpace(id)
            ? null
            : VisibleApps.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.Ordinal));
    }

    /// <summary>
    /// Sends the user's change of the focus switch. The view calls it from the switch's Toggled event only when the
    /// new value differs from <see cref="FocusOn"/>, so a change from a poll never sends a request.
    /// </summary>
    [RelayCommand]
    private async Task ToggleFocusAsync(bool on)
    {
        if (!CanUseActions || _focusSending)
        {
            // No agent, or a request is still on its way: put the switch back. FocusOn has not changed, so raise
            // the change by hand for the switch to read it again.
            FocusOn = _focusRequest ?? _polledFocusOn;
            OnPropertyChanged(nameof(FocusOn));
            return;
        }

        _focusSending = true;
        CanToggleFocus = false;
        _focusRequest = on;
        FocusOn = on;
        try
        {
            FocusStatus? answer = await actions.SetFocusAsync(on, CancellationToken.None);
            if (answer is null)
            {
                // No agent answered: show the polled state again.
                _focusRequest = null;
                FocusOn = _polledFocusOn;
            }
            else
            {
                // The agent queued the change; the polls show it. Keep the new value for a short time meanwhile.
                _focusRequestUntil = Environment.TickCount64 + (long)FocusRequestHold.TotalMilliseconds;
            }
        }
        finally
        {
            _focusSending = false;
            CanToggleFocus = CanUseActions;
        }

        await TickAsync();
    }

    [RelayCommand(CanExecute = nameof(CanRestart))]
    private async Task RestartAsync()
    {
        if (SelectedApp() is not { } app)
        {
            return;
        }

        bool confirmed = await dialogs.ConfirmAsync(
            Loc.Format("Memory_RestartTitle", app.Name),
            Loc.Format("Memory_RestartText", app.Name),
            Loc.Get("Memory_Restart"));
        if (confirmed)
        {
            await SendActionAsync(() => actions.RestartAsync(app.Id, CancellationToken.None));
        }
    }

    [RelayCommand(CanExecute = nameof(CanEndAndRestart))]
    private async Task EndAndRestartAsync()
    {
        if (SelectedApp() is not { } app)
        {
            return;
        }

        bool confirmed = await dialogs.ConfirmAsync(
            Loc.Format("Memory_EndTitle", app.Name),
            Loc.Get("Memory_EndText"),
            Loc.Get("Memory_EndAndRestart"),
            Loc.Get("Memory_EndAck"));
        if (confirmed)
        {
            await SendActionAsync(() => actions.EndAndRestartAsync(app.Id, CancellationToken.None));
        }
    }

    /// <summary>
    /// Sends one app request. The result is not used: when the agent refuses a request that it got, the next poll shows
    /// Failed. When the request does not reach the agent, nothing shows for the action (the poll falls back to live-only).
    /// </summary>
    private async Task SendActionAsync(Func<Task<bool>> send)
    {
        _actionSending = true;
        UpdateAppActions();
        try
        {
            await send();
        }
        finally
        {
            _actionSending = false;
            UpdateAppActions();
        }

        await TickAsync();
    }

    /// <summary>The list needs the agent: without it nothing is listed.</summary>
    private void ClearStartup()
    {
        StartupApps.Clear();
        _startupListed = false;
        ApplyStartupView(resort: false);
    }

    /// <summary>Updates the startup list by id, like the apps: existing items in place, new ones inserted, missing ones removed.</summary>
    private void UpdateStartup(IReadOnlyList<StartupAppView> list)
    {
        _startupListed = true;
        var ids = new HashSet<string>(list.Select(a => a.Id), StringComparer.Ordinal);
        for (int i = StartupApps.Count - 1; i >= 0; i--)
        {
            if (!ids.Contains(StartupApps[i].Id))
            {
                StartupApps.RemoveAt(i);
            }
        }

        for (int i = 0; i < list.Count; i++)
        {
            StartupAppView entry = list[i];
            int current = -1;
            for (int j = i; j < StartupApps.Count; j++)
            {
                if (string.Equals(StartupApps[j].Id, entry.Id, StringComparison.Ordinal))
                {
                    current = j;
                    break;
                }
            }

            if (current < 0)
            {
                StartupApps.Insert(i, new StartupAppItemViewModel(entry, shell.IsElevated));
                continue;
            }

            if (current != i)
            {
                StartupApps.Move(current, i);
            }

            if (StartupApps[i].Update(entry))
            {
                // The agent did not carry the change out in time: the switch went back.
                StartupChangeFailedText = Loc.Format("Memory_StartupChangeFailed", StartupApps[i].Name);
                HasStartupChangeFailed = true;
            }
        }

        // A poll keeps the rows where they are: only the default order follows the agent.
        ApplyStartupView(resort: false);
    }

    private void RaiseStartupVisibility()
    {
        OnPropertyChanged(nameof(ShowsStartupList));
        OnPropertyChanged(nameof(ShowsStartupEmpty));
        OnPropertyChanged(nameof(ShowsStartupNeedsAgent));
        OnPropertyChanged(nameof(ShowsStartupAdminHint));
    }

    /// <summary>
    /// Sends the user's change of a startup switch. The view calls it from the switch's Toggled event only when the new
    /// value differs from the item's, so a change from a poll never sends. A user entry goes through the agent; an
    /// all-users entry is written here, in an elevated window. A scheduled task is never changed.
    /// </summary>
    /// <returns>True when the change was done; false when the switch has to go back.</returns>
    public async Task<bool> ChangeStartupAsync(StartupAppItemViewModel item, bool on)
    {
        if (!CanUseActions || item.IsBusy || item.ShowsTask || (item.IsAllUsers && !shell.IsElevated))
        {
            item.RaiseIsOn();
            return false;
        }

        HasStartupChangeFailed = false;
        item.BeginChange(on);
        bool done = false;
        try
        {
            if (item.IsAllUsers)
            {
                done = await ChangeMachineEntryAsync(item.Id, on);
                if (done)
                {
                    await actions.RefreshStartupAsync(CancellationToken.None);
                }
            }
            else
            {
                done = await actions.SetStartupAppAsync(item.Id, on, CancellationToken.None);
            }
        }
        catch
        {
            item.EndChange(sent: false);
            throw;
        }

        item.EndChange(done);
        if (!done)
        {
            StartupChangeFailedText = Loc.Format("Memory_StartupChangeFailed", item.Name);
            HasStartupChangeFailed = true;
        }

        await TickAsync();
        return done;
    }

    /// <summary>
    /// Writes a machine entry off the UI thread. The catalog writes only an entry that its own read gives as all-users
    /// (not a scheduled task): the agent's scope label is not trusted. An error of the registry counts as a failed change.
    /// </summary>
    private async Task<bool> ChangeMachineEntryAsync(string id, bool on)
    {
        try
        {
            return await Task.Run(() => createStartupCatalog().TrySetEnabled(id, on, StartupChange.MachineOnly));
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            return false;
        }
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

        // A poll keeps the rows where they are: only the default order follows the agent's order at every sample.
        ApplyAppView(resort: false);
    }
}
