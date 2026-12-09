namespace Clearloft.Core;

/// <summary>What a read of one folder found.</summary>
public enum FolderReadOutcome
{
    /// <summary>The folder was read. <see cref="FolderRead.Fresh"/> holds its new tree.</summary>
    Updated,

    /// <summary>
    /// The folder is not part of the scanned tree any more: it is gone and its parent folder is still there, or it is
    /// now behind a junction or a symbolic link.
    /// </summary>
    Removed,

    /// <summary>The folder could not be read now. Its old numbers stay.</summary>
    Unreadable,
}

/// <summary>The result of a read of one folder. <paramref name="Fresh"/> is set only for <see cref="FolderReadOutcome.Updated"/>.</summary>
public sealed record FolderRead(FolderReadOutcome Outcome, DirectoryNode? Fresh);
