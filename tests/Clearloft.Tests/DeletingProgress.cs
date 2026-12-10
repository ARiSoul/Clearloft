using Clearloft.Core;

namespace Clearloft.Tests;

/// <summary>Deletes a folder in the first report of a scan, on the thread of the scan.</summary>
internal sealed class DeletingProgress(string path) : IProgress<ScanProgress>
{
    /// <summary>The files that the scan had read when the folder was deleted.</summary>
    public long FilesRead { get; private set; }

    public void Report(ScanProgress value)
    {
        FilesRead = value.Files;
        Directory.Delete(path, recursive: true);
    }
}
