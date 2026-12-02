namespace Clearloft.Memory.Startup;

/// <summary>Which entries a change may write.</summary>
public enum StartupChange
{
    /// <summary>Only the current user's entries: the agent.</summary>
    UserOnly,

    /// <summary>Only all-users entries (not scheduled tasks): an elevated window.</summary>
    MachineOnly,
}

/// <summary>
/// Lists the apps that start with Windows and turns one on or off through <c>StartupApproved</c>. The logon tasks are
/// read at most every <see cref="TaskRefreshInterval"/> (or again after <see cref="ForgetTasks"/>): they are slow to
/// read and read only here. Not thread-safe.
/// </summary>
public sealed class StartupCatalog(IStartupSources sources, TimeProvider time)
{
    /// <summary>How long a read of the logon tasks stays valid.</summary>
    public static readonly TimeSpan TaskRefreshInterval = TimeSpan.FromMinutes(5);

    private const string OwnRunValue = "Clearloft";
    private const string TaskPrefix = "task:";

    private List<StartupEntry>? _tasks;
    private DateTimeOffset _tasksReadAt;

    private static readonly (StartupScope Scope, StartupSource Source, string Prefix)[] RunSources =
    [
        (StartupScope.User, StartupSource.Run, "run:user:"),
        (StartupScope.Machine, StartupSource.Run, "run:machine:"),
        (StartupScope.Machine, StartupSource.Run32, "run32:machine:"),
    ];

    private static readonly (StartupScope Scope, string Prefix)[] FolderSources =
    [
        (StartupScope.User, "folder:user:"),
        (StartupScope.Machine, "folder:common:"),
    ];

    public IReadOnlyList<StartupEntry> Read() => ReadAll().Select(item => item.Entry).ToList();

    /// <summary>The next read reads the logon tasks again.</summary>
    public void ForgetTasks() => _tasks = null;

    /// <summary>
    /// Writes only the <c>StartupApproved</c> value of the entry, when this catalog's own read gives it the scope that
    /// <paramref name="change"/> allows. A scheduled task is never written. Returns false when it changes nothing.
    /// </summary>
    public bool TrySetEnabled(string id, bool enabled, StartupChange change)
    {
        var found = ReadAll().FirstOrDefault(item => item.Entry.Id == id);
        if (found.Location is null || found.Entry.Source == StartupSource.ScheduledTask)
        {
            return false;
        }

        var allowed = change == StartupChange.MachineOnly ? StartupScope.Machine : StartupScope.User;
        if (found.Entry.Scope != allowed || found.Location.Scope != allowed)
        {
            return false;
        }

        var value = enabled ? StartupApproved.Enabled() : StartupApproved.Disabled(time.GetUtcNow().UtcDateTime);
        sources.WriteApproved(found.Location, value);
        return true;
    }

    private List<(StartupEntry Entry, StartupLocation? Location)> ReadAll()
    {
        var items = new List<(StartupEntry, StartupLocation?)>();

        foreach (var (scope, source, prefix) in RunSources)
        {
            Collect(items, () =>
            {
                foreach (var (name, command) in sources.RunValues(scope, source))
                {
                    if (scope == StartupScope.User && source == StartupSource.Run
                        && name.Equals(OwnRunValue, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var location = new StartupLocation(scope, source, name);
                    var path = CommandLinePath.Executable(command, File.Exists);
                    items.Add((Build(prefix + name, name, location, path), location));
                }
            });
        }

        foreach (var (scope, prefix) in FolderSources)
        {
            Collect(items, () =>
            {
                foreach (var (fileName, target) in sources.StartupFolder(scope))
                {
                    var location = new StartupLocation(scope, StartupSource.StartupFolder, fileName);
                    var name = Path.GetFileNameWithoutExtension(fileName);
                    items.Add((Build(prefix + fileName, name, location, target), location));
                }
            });
        }

        Collect(items, () =>
        {
            foreach (var entry in TaskEntries())
            {
                items.Add((entry, null));
            }
        });

        return items;
    }

    /// <summary>The logon tasks, from the last read while it is newer than <see cref="TaskRefreshInterval"/>.</summary>
    private List<StartupEntry> TaskEntries()
    {
        var now = time.GetUtcNow();
        if (_tasks is not null && now - _tasksReadAt < TaskRefreshInterval)
        {
            return _tasks;
        }

        var tasks = new List<StartupEntry>();
        foreach (var (path, name, executable, enabled) in sources.LogonTasks())
        {
            tasks.Add(new StartupEntry(
                (TaskPrefix + path).ToLowerInvariant(), name, StartupScope.Machine, StartupSource.ScheduledTask,
                executable, executable is null ? null : SafePublisher(executable), enabled));
        }

        _tasks = tasks;
        _tasksReadAt = now;
        return tasks;
    }

    private static void Collect(List<(StartupEntry, StartupLocation?)> items, Action read)
    {
        var before = items.Count;
        try
        {
            read();
        }
        catch (Exception)
        {
            // A source that fails gives no entries. The other sources still count.
            items.RemoveRange(before, items.Count - before);
        }
    }

    private StartupEntry Build(string id, string name, StartupLocation location, string? path)
    {
        var enabled = StartupApproved.IsEnabled(SafeApproved(location));
        return new StartupEntry(
            id.ToLowerInvariant(), name, location.Scope, location.Source, path,
            path is null ? null : SafePublisher(path), enabled);
    }

    private byte[]? SafeApproved(StartupLocation location)
    {
        try
        {
            return sources.ReadApproved(location);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private string? SafePublisher(string path)
    {
        try
        {
            return sources.Publisher(path);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
