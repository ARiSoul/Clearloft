using Clearloft.Agent.Contracts;
using Clearloft.Core;
using Clearloft.Localization;
using Clearloft.Memory.Startup;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Clearloft.App.ViewModels;

/// <summary>
/// One app of the Start with Windows list. The view model updates the same item in place from each new view, so a
/// switch does not jump while the list refreshes. This type has no UI dependency: the tests compile it directly.
/// </summary>
public sealed partial class StartupAppItemViewModel : ObservableObject
{
    private readonly bool _isElevated;

    public StartupAppItemViewModel(StartupAppView view, bool isElevated)
    {
        _isElevated = isElevated;
        Id = view.Id;
        Name = view.Name;
        PublisherText = string.Empty;
        MemoryText = string.Empty;
        ToggleName = string.Empty;
        Update(view);
    }

    public string Id { get; }

    /// <summary>The scope of the entry, as the agent lists it.</summary>
    public StartupScope Scope { get; private set; }

    /// <summary>Where the entry comes from.</summary>
    public StartupSource Source { get; private set; }

    [ObservableProperty]
    public partial string Name { get; private set; }

    /// <summary>The publisher, or an empty text when the entry has none.</summary>
    [ObservableProperty]
    public partial string PublisherText { get; private set; }

    /// <summary>The private bytes of the running app, or that it does not run.</summary>
    [ObservableProperty]
    public partial string MemoryText { get; private set; }

    /// <summary>The accessible name of the switch.</summary>
    [ObservableProperty]
    public partial string ToggleName { get; private set; }

    /// <summary>True when the entry starts with Windows.</summary>
    [ObservableProperty]
    public partial bool IsOn { get; set; }

    /// <summary>True while a change of this entry is on its way.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggle))]
    public partial bool IsBusy { get; set; }

    /// <summary>True for an entry of all users that is not a scheduled task.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsNeedsAdmin), nameof(ShowsSwitch), nameof(CanToggle))]
    public partial bool IsAllUsers { get; private set; }

    /// <summary>True for a scheduled task: the user changes it in Task Scheduler, not here.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSwitch), nameof(CanToggle))]
    public partial bool ShowsTask { get; private set; }

    /// <summary>True when the entry is for all users and this window is not elevated.</summary>
    public bool ShowsNeedsAdmin => IsAllUsers && !_isElevated;

    /// <summary>True when the row has a switch (it can be disabled while a change is on its way).</summary>
    public bool ShowsSwitch => !ShowsTask && !ShowsNeedsAdmin;

    /// <summary>True when the user can change the entry now.</summary>
    public bool CanToggle => ShowsSwitch && !IsBusy;

    /// <summary>The app name: the list item's name for screen readers and UI Automation.</summary>
    public override string ToString() => Name;

    /// <summary>Raises <see cref="IsOn"/> again, so a switch that the user moved shows the item's value.</summary>
    public void RaiseIsOn() => OnPropertyChanged(nameof(IsOn));

    /// <summary>Copies the state of a new view into this item. While a change is on its way, the switch keeps its value.</summary>
    public void Update(StartupAppView view)
    {
        Name = view.Name;
        Scope = view.Scope;
        Source = view.Source;
        PublisherText = view.Publisher ?? string.Empty;
        MemoryText = view.PrivateBytes is long bytes ? ByteSize.Format(bytes) : Loc.Get("Memory_StartupNotRunning");
        ToggleName = Loc.Format("Memory_StartupToggleName", view.Name);
        ShowsTask = view.Source == StartupSource.ScheduledTask;
        IsAllUsers = view.Scope == StartupScope.Machine && view.Source != StartupSource.ScheduledTask;
        if (!IsBusy)
        {
            IsOn = view.Enabled;
        }
    }
}
