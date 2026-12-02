using System.Runtime.InteropServices;

namespace Clearloft.Memory;

/// <summary>
/// A read-only view of samples in time order, in at most two parts (the two halves of a wrapped ring), so a ring
/// is read in place, without a copy.
/// </summary>
internal readonly ref struct SampleSpan
{
    private readonly ReadOnlySpan<MemorySample> _first;
    private readonly ReadOnlySpan<MemorySample> _second;

    public SampleSpan(ReadOnlySpan<MemorySample> first, ReadOnlySpan<MemorySample> second)
    {
        _first = first;
        _second = second;
    }

    /// <summary>The number of samples.</summary>
    public int Count => _first.Length + _second.Length;

    /// <summary>The sample at <paramref name="index"/>, oldest first.</summary>
    public MemorySample this[int index] => index < _first.Length ? _first[index] : _second[index - _first.Length];

    /// <summary>A view of <paramref name="series"/>: in place for an array or a list, otherwise of a copy.</summary>
    public static SampleSpan Of(IReadOnlyList<MemorySample> series) => series switch
    {
        MemorySample[] array => new SampleSpan(array, default),
        List<MemorySample> list => new SampleSpan(CollectionsMarshal.AsSpan(list), default),
        _ => new SampleSpan(series.ToArray(), default),
    };
}
