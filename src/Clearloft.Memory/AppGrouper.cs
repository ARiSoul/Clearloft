namespace Clearloft.Memory;

/// <summary>Groups processes into applications by executable path.</summary>
public static class AppGrouper
{
    /// <summary>
    /// Groups processes by executable path (ignoring case), or by process name when the path is unknown.
    /// The largest group by private bytes comes first.
    /// </summary>
    public static IReadOnlyList<AppGroup> Group(IEnumerable<ProcessMemory> processes)
    {
        return processes
            .GroupBy(KeyOf)
            .Select(g =>
            {
                ProcessMemory first = g.First();
                return new AppGroup(g.Key, DisplayNameOf(first), first.ExecutablePath, g.ToList());
            })
            .OrderByDescending(g => g.PrivateBytes)
            .ThenBy(g => g.Id, StringComparer.Ordinal)
            .ToList();
    }

    private static string KeyOf(ProcessMemory p) =>
        string.IsNullOrEmpty(p.ExecutablePath)
            ? "name:" + p.Name.ToLowerInvariant()
            : p.ExecutablePath.ToLowerInvariant();

    private static string DisplayNameOf(ProcessMemory p) =>
        Path.GetFileNameWithoutExtension(string.IsNullOrEmpty(p.ExecutablePath) ? p.Name : p.ExecutablePath);
}
