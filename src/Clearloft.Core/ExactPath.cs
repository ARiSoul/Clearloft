namespace Clearloft.Core;

/// <summary>
/// Paths as the file system names them. Win32 drops a dot or a space at the end of each name unless the path starts
/// with \\?\, so "Photos." reaches "Photos". Code that changes the disk uses the \\?\ form.
/// </summary>
public static class ExactPath
{
    private const string ExtendedPrefix = @"\\?\";
    private const string DevicePrefix = @"\\.\";
    private const string NtPrefix = @"\??\";

    /// <summary>The \\?\ form of a full path. Windows then takes every name as it is.</summary>
    public static string ToExtended(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (IsPrefixed(path))
        {
            return path;
        }

        return path.StartsWith(@"\\", StringComparison.Ordinal)
            ? string.Concat(@"\\?\UNC\", path.AsSpan(2))
            : string.Concat(ExtendedPrefix, path);
    }

    /// <summary>
    /// True for a full path in the form the scan gives: no \\?\ or \\.\ prefix, backslashes only, no empty name, no
    /// "." or ".." name, no ':' after the root (an NTFS stream), and no separator at the end except after a drive root.
    /// </summary>
    public static bool IsPlain(string path)
    {
        if (string.IsNullOrEmpty(path) || IsPrefixed(path) || path.Contains('/') || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        string? root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root))
        {
            return false;
        }

        string rest = path[root.Length..];
        if (rest.Contains(':'))
        {
            return false;
        }

        if (rest.Length == 0)
        {
            return true;
        }

        if (rest.StartsWith('\\'))
        {
            rest = rest[1..]; // A UNC root such as \\server\share has no separator at its end.
        }

        foreach (string name in rest.Split('\\'))
        {
            if (name.Length == 0 || name is "." or "..")
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>True when a name in the path ends in a dot or a space. Without \\?\, Windows would drop it.</summary>
    public static bool HasTrimmedName(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        string? root = Path.GetPathRoot(path);
        string rest = path[(root?.Length ?? 0)..];
        foreach (string name in rest.Split('\\'))
        {
            if (name.Length > 0 && name[^1] is '.' or ' ')
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// What to show in File Explorer for a path. Explorer has no exact form: for "twin." it would show "twin". When a
    /// name in the path would be trimmed, this gives the nearest folder above it with no such name, to open without
    /// selecting anything.
    /// </summary>
    public static (string Path, bool Select) ForExplorer(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!HasTrimmedName(path))
        {
            return (path, true);
        }

        string? current = Path.GetDirectoryName(path);
        while (current is not null && HasTrimmedName(current))
        {
            current = Path.GetDirectoryName(current);
        }

        return (current ?? Path.GetPathRoot(path) ?? path, false);
    }

    private static bool IsPrefixed(string path) =>
        path.StartsWith(ExtendedPrefix, StringComparison.Ordinal) ||
        path.StartsWith(DevicePrefix, StringComparison.Ordinal) ||
        path.StartsWith(NtPrefix, StringComparison.Ordinal);
}
