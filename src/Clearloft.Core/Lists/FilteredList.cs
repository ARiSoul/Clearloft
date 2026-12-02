using System.Collections.ObjectModel;

namespace Clearloft.Core.Lists;

/// <summary>
/// A list for a ListView that follows a source list through a filter and an order. <see cref="Sync"/>
/// changes <see cref="Items"/> with Move, Insert and RemoveAt only (never Clear), so the ListView
/// keeps its selection and scroll position.
/// </summary>
public sealed class FilteredList<T>
    where T : class
{
    public ObservableCollection<T> Items { get; } = [];

    /// <summary>
    /// Makes <see cref="Items"/> match the items of <paramref name="source"/> that pass <paramref name="keep"/>.
    /// </summary>
    /// <param name="order">The order. Null keeps the source order.</param>
    /// <param name="resort">
    /// True orders every kept item. False keeps the relative order of the items already shown and puts
    /// new items at their sorted place (their source place when <paramref name="order"/> is null).
    /// </param>
    public void Sync(IReadOnlyList<T> source, Func<T, bool> keep, IComparer<T>? order, bool resort)
    {
        var wanted = new List<T>(source.Count);
        var wantedSet = new HashSet<T>(ReferenceEqualityComparer.Instance);
        foreach (T item in source)
        {
            if (keep(item) && wantedSet.Add(item))
            {
                wanted.Add(item);
            }
        }

        for (int i = Items.Count - 1; i >= 0; i--)
        {
            if (!wantedSet.Contains(Items[i]))
            {
                Items.RemoveAt(i);
            }
        }

        // Without a comparer the source order is the only order, so it always applies.
        if (resort || order is null)
        {
            Arrange(order is null ? wanted : [.. wanted.Order(order)]);
        }
        else
        {
            InsertNew(wanted, order);
        }
    }

    private void Arrange(List<T> target)
    {
        for (int i = 0; i < target.Count; i++)
        {
            T item = target[i];
            if (i < Items.Count && ReferenceEquals(Items[i], item))
            {
                continue;
            }

            int current = IndexOf(item, i + 1);
            if (current >= 0)
            {
                Items.Move(current, i);
            }
            else
            {
                Items.Insert(i, item);
            }
        }
    }

    private void InsertNew(List<T> wanted, IComparer<T> order)
    {
        var shown = new HashSet<T>(Items, ReferenceEqualityComparer.Instance);
        foreach (T item in wanted)
        {
            if (shown.Contains(item))
            {
                continue;
            }

            int position = Items.Count;
            for (int i = 0; i < Items.Count; i++)
            {
                if (order.Compare(Items[i], item) > 0)
                {
                    position = i;
                    break;
                }
            }

            Items.Insert(position, item);
        }
    }

    private int IndexOf(T item, int from)
    {
        for (int i = from; i < Items.Count; i++)
        {
            if (ReferenceEquals(Items[i], item))
            {
                return i;
            }
        }

        return -1;
    }
}
