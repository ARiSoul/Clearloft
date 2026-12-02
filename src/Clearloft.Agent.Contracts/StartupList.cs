using Clearloft.Memory;
using Clearloft.Memory.Startup;

namespace Clearloft.Agent.Contracts;

/// <summary>
/// The apps that start with Windows, joined with the memory of the running apps, for the Memory view. Reads the
/// catalog only when <see cref="Views"/> asks and the last read is older than <see cref="RefreshInterval"/>.
/// Not thread-safe: the agent uses it from the window thread.
/// </summary>
public sealed class StartupList(StartupCatalog catalog, TimeProvider time)
{
    /// <summary>How long a catalog read stays valid.</summary>
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30);

    /// <summary>The entries of the last read, in the order set at that read.</summary>
    private List<StartupEntry>? _entries;
    private DateTimeOffset _readAt;

    /// <summary>The catalog reads so far, for tests and diagnostics.</summary>
    internal int ReadCount { get; private set; }

    /// <summary>True when the last <see cref="Views"/> read the catalog: the agent then gives that memory back.</summary>
    public bool LastViewsRead { get; private set; }

    /// <summary>
    /// The entries, each with the private bytes of the app group whose id is its lower-case executable path. The order
    /// is set at each catalog read: running apps first by memory (highest first), then the others by name. Between
    /// reads the order stays and only the memory changes, so a row does not move under the pointer.
    /// </summary>
    public IReadOnlyList<StartupAppView>? Views(IReadOnlyList<AppGroup> apps)
    {
        Dictionary<string, long>? memory = null;
        foreach (var app in apps)
        {
            (memory ??= new Dictionary<string, long>(StringComparer.Ordinal))[app.Id] = app.PrivateBytes;
        }

        var now = time.GetUtcNow();
        LastViewsRead = _entries is null || now - _readAt >= RefreshInterval;
        if (LastViewsRead)
        {
            _entries = Ordered(catalog.Read(), memory);
            _readAt = now;
            ReadCount++;
        }

        var views = new List<StartupAppView>(_entries!.Count);
        foreach (var entry in _entries)
        {
            views.Add(new StartupAppView(
                entry.Id, entry.Name, entry.Scope, entry.Source, entry.Publisher, entry.Enabled, Memory(entry, memory)));
        }

        return views;
    }

    /// <summary>Drops the entries: the next <see cref="Views"/> reads the catalog again, the logon tasks included.</summary>
    public void Invalidate()
    {
        _entries = null;
        catalog.ForgetTasks();
    }

    /// <summary>
    /// Turns a user entry on or off. Only an id of the last list counts: an id that was never listed, or any id while
    /// the list holds no entries, is refused without a catalog call. Machine entries are refused. False when it changes
    /// nothing. A write error escapes. The next <see cref="Views"/> reads the catalog again in every case.
    /// </summary>
    public bool TrySetEnabled(string id, bool enabled)
    {
        if (!IsListed(id))
        {
            return false;
        }

        try
        {
            return catalog.TrySetEnabled(id, enabled, StartupChange.UserOnly);
        }
        finally
        {
            Invalidate();
        }
    }

    private bool IsListed(string id)
    {
        if (_entries is null)
        {
            return false;
        }

        foreach (var entry in _entries)
        {
            if (string.Equals(entry.Id, id, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Running apps first by memory (highest first), then the others by name.</summary>
    private static List<StartupEntry> Ordered(IReadOnlyList<StartupEntry> entries, Dictionary<string, long>? memory)
    {
        var keyed = new List<(StartupEntry Entry, long? Bytes)>(entries.Count);
        foreach (var entry in entries)
        {
            keyed.Add((entry, Memory(entry, memory)));
        }

        keyed.Sort(static (a, b) =>
        {
            if (a.Bytes is { } x && b.Bytes is { } y && x != y)
            {
                return y.CompareTo(x);
            }

            if (a.Bytes.HasValue != b.Bytes.HasValue)
            {
                return a.Bytes.HasValue ? -1 : 1;
            }

            return StringComparer.OrdinalIgnoreCase.Compare(a.Entry.Name, b.Entry.Name);
        });

        var ordered = new List<StartupEntry>(keyed.Count);
        foreach (var (entry, _) in keyed)
        {
            ordered.Add(entry);
        }

        return ordered;
    }

    private static long? Memory(StartupEntry entry, Dictionary<string, long>? memory) =>
        entry.ExecutablePath is { } path && memory is not null && memory.TryGetValue(path.ToLowerInvariant(), out var sum)
            ? sum
            : null;
}
