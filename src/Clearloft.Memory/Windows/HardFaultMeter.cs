using static Clearloft.Memory.Windows.NativeMethods;

namespace Clearloft.Memory.Windows;

/// <summary>
/// Measures the system-wide hard page faults (<c>\Memory\Pages Input/sec</c>) between two moments, with its own PDH
/// query. The query is open only between <see cref="Start"/> and <see cref="Stop"/>, so it costs no memory otherwise.
/// Nothing here throws.
/// </summary>
/// <remarks>Not thread-safe: use it from one thread.</remarks>
public sealed class HardFaultMeter : IDisposable
{
    /// <summary>The English counter path, which works on every Windows display language.</summary>
    private const string CounterPath = @"\Memory\Pages Input/sec";

    private nint _query;
    private nint _counter;
    private bool _started;

    /// <summary>True between <see cref="Start"/> and <see cref="Stop"/>.</summary>
    public bool IsMeasuring => _query != 0;

    /// <summary>Opens the query and collects once. A measure in progress starts again.</summary>
    public void Start()
    {
        Close();
        if (PdhOpenQuery(null, 0, out _query) != 0)
        {
            _query = 0;
            return;
        }

        if (PdhAddEnglishCounter(_query, CounterPath, 0, out _counter) != 0)
        {
            Close();
            return;
        }

        _started = PdhCollectQueryData(_query) == 0;
    }

    /// <summary>Collects again, closes the query and returns the average rate since <see cref="Start"/>.</summary>
    /// <returns>Pages read from disk per second, or null when the counter could not be read or nothing was started.</returns>
    public double? Stop()
    {
        try
        {
            if (_query == 0 || !_started || PdhCollectQueryData(_query) != 0)
            {
                return null;
            }

            // A rate counter formats the change between the last two collections: here, Start and now.
            return PdhGetFormattedCounterValue(_counter, PDH_FMT_DOUBLE, out _, out PDH_FMT_COUNTERVALUE value) == 0
                && value.CStatus is PDH_CSTATUS_VALID_DATA or PDH_CSTATUS_NEW_DATA
                    ? value.DoubleValue
                    : null;
        }
        finally
        {
            Close();
        }
    }

    public void Dispose() => Close();

    private void Close()
    {
        if (_query != 0)
        {
            _ = PdhCloseQuery(_query);
            _query = 0;
        }

        _counter = 0;
        _started = false;
    }
}
