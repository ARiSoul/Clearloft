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

    private IReadOnlyList<StartupEntry>? _entries;
    private DateTimeOffset _readAt;

    /// <summary>The catalog reads so far, for tests and diagnostics.</summary>
    internal int ReadCount { get; private set; }

    /// <summary>
    /// The entries, each with the private bytes of the app group whose id is its lower-case executable path: running
    /// apps first by memory (highest first), then the others by name.
    /// </summary>
    public IReadOnlyList<StartupAppView>? Views(IReadOnlyList<AppGroup> apps)
    {
        var now = time.GetUtcNow();
        if (_entries is null || now - _readAt >= RefreshInterval)
        {
            _entries = catalog.Read();
            _readAt = now;
            ReadCount++;
        }

        Dictionary<string, long>? memory = null;
        foreach (var app in apps)
        {
            (memory ??= new Dictionary<string, long>(StringComparer.Ordinal))[app.Id] = app.PrivateBytes;
        }

        var views = new List<StartupAppView>(_entries.Count);
        foreach (var entry in _entries)
        {
            long? bytes = entry.ExecutablePath is { } path && memory is not null
                && memory.TryGetValue(path.ToLowerInvariant(), out var sum)
                ? sum
                : null;
            views.Add(new StartupAppView(entry.Id, entry.Name, entry.Scope, entry.Source, entry.Publisher, entry.Enabled, bytes));
        }

        views.Sort(static (a, b) =>
        {
            if (a.PrivateBytes is { } x && b.PrivateBytes is { } y && x != y)
            {
                return y.CompareTo(x);
            }

            if (a.PrivateBytes.HasValue != b.PrivateBytes.HasValue)
            {
                return a.PrivateBytes.HasValue ? -1 : 1;
            }

            return StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
        });
        return views;
    }

    /// <summary>Drops the entries: the next <see cref="Views"/> reads the catalog again.</summary>
    public void Invalidate() => _entries = null;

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
            return catalog.TrySetEnabled(id, enabled, canChangeMachine: false);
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
}
