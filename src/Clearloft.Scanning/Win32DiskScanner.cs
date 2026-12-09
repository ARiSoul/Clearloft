using System.Diagnostics;
using System.Runtime.Versioning;
using Clearloft.Core;

namespace Clearloft.Scanning;

/// <summary>
/// Scans a folder tree with GetFileInformationByHandleEx (FILE_FULL_DIR_INFO), several folders
/// in parallel. Works without administrator rights. Gives the logical size and the space on
/// disk of each file in one call per buffer, without opening the files themselves, so cloud
/// placeholders (OneDrive) are never downloaded. Does not follow junctions or symbolic links.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class Win32DiskScanner : IDiskScanner
{
    public async Task<ScanResult> ScanAsync(
        string rootPath,
        ScanOptions? options = null,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        options ??= ScanOptions.Default;

        string root = PathUtil.NormalizeRoot(rootPath);
        ThrowIfMissing(root);

        var session = new ScanSession(new DirectoryNode(root, parent: null), options, cancellationToken);
        var stopwatch = Stopwatch.StartNew();

        using var reporterStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task reporter = progress is null
            ? Task.CompletedTask
            : ReportProgressAsync(session, progress, options.ProgressInterval, stopwatch, reporterStop.Token);

        try
        {
            await session.RunAsync().ConfigureAwait(false);
        }
        finally
        {
            await reporterStop.CancelAsync().ConfigureAwait(false);
            await reporter.ConfigureAwait(false);
        }

        TreeAggregator.ComputeTotals(session.Root);
        stopwatch.Stop();
        progress?.Report(session.Snapshot(stopwatch.Elapsed));

        // A drive that was removed during the scan gives errors only in the folders that were not read yet. The rest
        // looks like a good result with less space in use.
        ThrowIfMissing(root);

        return new ScanResult(
            session.Root,
            session.GetLargestFiles(),
            session.GetStatistics(),
            stopwatch.Elapsed)
        {
            LargeFiles = session.GetLargeFiles(),
        };
    }

    private static void ThrowIfMissing(string root)
    {
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"The folder '{root}' does not exist.");
        }
    }

    private static async Task ReportProgressAsync(
        ScanSession session,
        IProgress<ScanProgress> progress,
        TimeSpan interval,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                progress.Report(session.Snapshot(stopwatch.Elapsed));
            }
        }
        catch (OperationCanceledException)
        {
            // The scan ended or was cancelled.
        }
    }
}
