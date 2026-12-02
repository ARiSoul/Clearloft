using static Clearloft.Memory.Windows.NativeMethods;

namespace Clearloft.Memory.Windows;

/// <summary>
/// The memory performance counters that no other API reports, read through one PDH query.
/// A counter that cannot be added or read gives null; nothing here throws. The query can be closed to release
/// its memory and opened again.
/// </summary>
internal sealed class PdhCounters : IDisposable
{
    private nint _query;
    private nint _standbyCore;
    private nint _standbyNormal;
    private nint _standbyReserve;
    private nint _modified;
    private nint _free;
    private nint _pagesInput;

    /// <summary>Successful collections in a row; a rate counter needs two.</summary>
    private int _collections;

    public PdhCounters() => Open();

    /// <summary>True while the query is open.</summary>
    public bool IsOpen => _query != 0;

    /// <summary>Opens the query and adds the counters. Does nothing when it is open.</summary>
    public void Open()
    {
        if (_query != 0)
        {
            return;
        }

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

    /// <summary>Closes the query; every value is null until <see cref="Open"/>. Does nothing when it is closed.</summary>
    public void Close()
    {
        if (_query != 0)
        {
            _ = PdhCloseQuery(_query);
            _query = 0;
        }

        _standbyCore = _standbyNormal = _standbyReserve = _modified = _free = _pagesInput = 0;
        _collections = 0;
    }

    public void Dispose() => Close();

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
