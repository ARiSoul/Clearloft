namespace Clearloft.Memory.Startup;

/// <summary>Lists the apps that start with Windows and turns one on or off through <c>StartupApproved</c>.</summary>
public sealed class StartupCatalog(IStartupSources sources, TimeProvider time)
{
    private const string OwnRunValue = "Clearloft";
    private const string TaskPrefix = "task:";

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

    /// <summary>Writes only the <c>StartupApproved</c> value of the entry. Returns false when it changes nothing.</summary>
    public bool TrySetEnabled(string id, bool enabled, bool canChangeMachine)
    {
        var found = ReadAll().FirstOrDefault(item => item.Entry.Id == id);
        if (found.Location is null)
        {
            return false;
        }

        if (found.Entry.Scope == StartupScope.Machine && !canChangeMachine)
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
            foreach (var (path, name, executable, enabled) in sources.LogonTasks())
            {
                var entry = new StartupEntry(
                    (TaskPrefix + path).ToLowerInvariant(), name, StartupScope.Machine, StartupSource.ScheduledTask,
                    executable, executable is null ? null : SafePublisher(executable), enabled);
                items.Add((entry, null));
            }
        });

        return items;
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
