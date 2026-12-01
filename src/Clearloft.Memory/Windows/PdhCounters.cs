using static Clearloft.Memory.Windows.NativeMethods;

namespace Clearloft.Memory.Windows;

/// <summary>
/// The memory performance counters that no other API reports, read through one PDH query.
/// A counter that cannot be added or read gives null; nothing here throws.
/// </summary>
internal sealed class PdhCounters : IDisposable
{
    private nint _query;
    private readonly nint _standbyCore;
    private readonly nint _standbyNormal;
    private readonly nint _standbyReserve;
    private readonly nint _modified;
    private readonly nint _free;
    private readonly nint _pagesInput;

    /// <summary>Successful collections in a row; a rate counter needs two.</summary>
    private int _collections;

    public PdhCounters()
    {
        if (PdhOpenQuery(null, 0, out _query) != 0)
        {
            _query = 0;
            return;
        }

        // English paths work on every Windows display language.
        _standbyCore = Add(@"\Memory\Standby Cache Core Bytes");
        _standbyNormal = Add(@"\Memory\Standby Cache Normal Priority Bytes");
        _standbyReserve = Add(@"\Memory\Standby Cache Reserve Bytes");
        _modified = Add(@"\Memory\Modified Page List Bytes");
        _free = Add(@"\Memory\Free & Zero Page List Bytes");
        _pagesInput = Add(@"\Memory\Pages Input/sec");
    }

    /// <summary>Standby list bytes (core, normal priority and reserve), or null.</summary>
    public long? StandbyBytes
    {
        get
        {
            long? core = ReadLarge(_standbyCore);
            long? normal = ReadLarge(_standbyNormal);
            long? reserve = ReadLarge(_standbyReserve);
            return core is null || normal is null || reserve is null ? null : core + normal + reserve;
        }
    }

    /// <summary>Modified page list bytes, or null.</summary>
    public long? ModifiedBytes => ReadLarge(_modified);

    /// <summary>Free and zero page list bytes, or null.</summary>
    public long? FreeBytes => ReadLarge(_free);

    /// <summary>Pages read from disk per second since the previous collection; null until two collections.</summary>
    public double? HardFaultsPerSecond
    {
        get
        {
            if (_collections < 2 || _pagesInput == 0)
            {
                return null;
            }

            return PdhGetFormattedCounterValue(_pagesInput, PDH_FMT_DOUBLE, out _, out PDH_FMT_COUNTERVALUE value) == 0
                && IsValid(value.CStatus)
                    ? value.DoubleValue
                    : null;
        }
    }

    /// <summary>Takes a new sample of all counters. Call it before reading the values.</summary>
    public void Collect()
    {
        if (_query == 0)
        {
            return;
        }

        _collections = PdhCollectQueryData(_query) == 0 ? _collections + 1 : 0;
    }

    public void Dispose()
    {
        if (_query != 0)
        {
            _ = PdhCloseQuery(_query);
            _query = 0;
            _collections = 0;
        }
    }

    private nint Add(string path) =>
        PdhAddEnglishCounter(_query, path, 0, out nint counter) == 0 ? counter : 0;

    private long? ReadLarge(nint counter)
    {
        if (_collections < 1 || counter == 0)
        {
            return null;
        }

        return PdhGetFormattedCounterValue(counter, PDH_FMT_LARGE, out _, out PDH_FMT_COUNTERVALUE value) == 0
            && IsValid(value.CStatus)
                ? value.LargeValue
                : null;
    }

    private static bool IsValid(uint status) => status is PDH_CSTATUS_VALID_DATA or PDH_CSTATUS_NEW_DATA;
}
