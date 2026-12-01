namespace Clearloft.Scanning;

internal static class PathUtil
{
    private const string LongPrefix = @"\\?\";
    private const string DevicePrefix = @"\\.\";
    private const string UncPrefix = @"\\";

    /// <summary>Full path without a trailing separator, except for drive roots such as C:\.</summary>
    public static string NormalizeRoot(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    public static string Combine(string parent, string name) =>
        parent.EndsWith(Path.DirectorySeparatorChar)
            ? string.Concat(parent, name)
            : string.Concat(parent, @"\", name);

    /// <summary>Adds the \\?\ prefix so Win32 accepts paths longer than 260 characters.</summary>
    public static string ToLongPath(string path)
    {
        if (path.StartsWith(LongPrefix, StringComparison.Ordinal) ||
            path.StartsWith(DevicePrefix, StringComparison.Ordinal))
        {
            return path;
        }

        if (path.StartsWith(UncPrefix, StringComparison.Ordinal))
        {
            return string.Concat(@"\\?\UNC\", path.AsSpan(2));
        }

        return string.Concat(LongPrefix, path);
    }
}
