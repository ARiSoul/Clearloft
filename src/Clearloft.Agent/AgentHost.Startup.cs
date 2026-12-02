using Clearloft.Agent.Contracts;
using Clearloft.Memory;
using Clearloft.Memory.Startup;
using Clearloft.Memory.Windows;

namespace Clearloft.Agent;

/// <summary>
/// The startup apps wiring of the host: the setStartupApp and refreshStartup requests, and the list in the view.
/// The list is read only while the Memory view is open; the logic lives in <see cref="StartupList"/>.
/// </summary>
internal sealed partial class AgentHost
{
    /// <summary>The list and its sources exist only in the 2-second mode: <see cref="CreateStartup"/> and <see cref="DropStartup"/>.</summary>
    private StartupList? _startupList;

    /// <summary>The most characters of a pipe-supplied id that a crash note keeps.</summary>
    private const int MaxNoteIdLength = 100;

    private bool _startupFailureLogged;

    /// <summary>
    /// Turns a user startup entry on or off through its <c>StartupApproved</c> value. A refused change or a write
    /// error writes one note; the next view carries the state as Windows has it.
    /// </summary>
    private void SetStartupApp(string id, bool enable)
    {
        if (_shutDown)
        {
            return;
        }

        bool changed;
        string? error = null;
        try
        {
            changed = _startupList?.TrySetEnabled(id, enable) ?? false;
        }
        catch (Exception e)
        {
            changed = false;
            error = $"{e.GetType().Name}: {e.Message}";
        }

        if (!changed)
        {
            AgentCrashLog.WriteNote($"A startup app was not changed: {NoteId(id)}, enable {enable}: {error ?? "refused, not listed or not found"}.");
        }

        PublishStartup();
    }

    /// <summary>Reads the startup apps again for the open view.</summary>
    private void RefreshStartup()
    {
        if (_shutDown)
        {
            return;
        }

        _startupList?.Invalidate();
        PublishStartup();
    }

    /// <summary>Re-publishes the current view with a new startup list, without a new sample. Only while the view is open.</summary>
    private void PublishStartup()
    {
        if (_viewMode && _state.Memory is { } view)
        {
            _state.PublishMemory(view with { Startup = StartupViews(_lastApps) });
        }
    }

    /// <summary>The startup list for a view; null when it cannot be read (logged once, the agent keeps running).</summary>
    private IReadOnlyList<StartupAppView>? StartupViews(IReadOnlyList<AppGroup> apps)
    {
        if (_startupList is not { } list)
        {
            return null;
        }

        try
        {
            var views = list.Views(apps);
            if (list.LastViewsRead)
            {
                CompactAfterStartupRead();
            }

            return views;
        }
        catch (Exception e)
        {
            if (!_startupFailureLogged)
            {
                _startupFailureLogged = true;
                AgentCrashLog.Write(e, "The apps that start with Windows could not be listed. The agent keeps running.");
            }

            return null;
        }
    }

    /// <summary>
    /// A catalog read leaves garbage and finalizable COM wrappers (released already, but still queued for their
    /// finalizers): collect, run the finalizers, then compact, so the memory goes back to Windows at once.
    /// </summary>
    private void CompactAfterStartupRead()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        Compact();
    }

    /// <summary>When the view opens: a new list with new sources, so nothing of a former view session is kept.</summary>
    private void CreateStartup() =>
        _startupList ??= new StartupList(new StartupCatalog(new WindowsStartupSources(), TimeProvider.System), TimeProvider.System);

    /// <summary>When the view closes: the agent holds no startup list until it opens again.</summary>
    private void DropStartup()
    {
        _startupList = null;
        if (_state.Memory is { Startup: not null } view)
        {
            _state.PublishMemory(view with { Startup = null });
        }
    }

    /// <summary>A pipe-supplied id as a crash note shows it: without control characters, at most <see cref="MaxNoteIdLength"/> characters.</summary>
    internal static string NoteId(string id)
    {
        var clean = new string(id.Where(c => !char.IsControl(c)).ToArray());
        return clean.Length <= MaxNoteIdLength ? clean : clean[..MaxNoteIdLength];
    }
}
