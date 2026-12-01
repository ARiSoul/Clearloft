using System.Runtime.CompilerServices;

namespace Clearloft.Memory;

/// <summary>Groups processes into applications by executable path.</summary>
public static class AppGrouper
{
    /// <summary>The group id and display name of a path or of a name, kept as long as that string instance lives.</summary>
    private sealed record Key(string Id, string DisplayName);

    // Keyed by string instance: the reader hands out the same path and name strings for a live process, so a
    // steady-state sample finds its key here and creates no strings. Two tables, because a name and a path can be equal text.
    private static readonly ConditionalWeakTable<string, Key> PathKeys = new();
    private static readonly ConditionalWeakTable<string, Key> NameKeys = new();

    /// <summary>
    /// Groups processes by executable path (ignoring case), or by process name when the path is unknown.
    /// The largest group by private bytes comes first.
    /// </summary>
    public static IReadOnlyList<AppGroup> Group(IEnumerable<ProcessMemory> processes)
    {
        return processes
            .GroupBy(p => KeyOf(p).Id)
            .Select(g =>
            {
                ProcessMemory first = g.First();
                return new AppGroup(g.Key, KeyOf(first).DisplayName, first.ExecutablePath, g.ToList());
            })
            .OrderByDescending(g => g.PrivateBytes)
            .ThenBy(g => g.Id, StringComparer.Ordinal)
            .ToList();
    }

    private static Key KeyOf(ProcessMemory p) =>
        string.IsNullOrEmpty(p.ExecutablePath)
            ? NameKeys.GetValue(p.Name, name => new Key("name:" + name.ToLowerInvariant(), Path.GetFileNameWithoutExtension(name)))
            : PathKeys.GetValue(p.ExecutablePath, path => new Key(path.ToLowerInvariant(), Path.GetFileNameWithoutExtension(path)));
}
