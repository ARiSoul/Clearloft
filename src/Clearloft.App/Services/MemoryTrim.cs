namespace Clearloft.App.Services;

/// <summary>
/// A scan creates hundreds of megabytes of short-lived data (paths, queue items, the previous
/// tree). The garbage collector frees it, but keeps the memory reserved for later. After a scan
/// the app is idle for a long time, so it is worth one full, compacting collection that also
/// returns the free memory to Windows.
/// </summary>
public static class MemoryTrim
{
    public static void ReleaseUnused() =>
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
}
