using System.Collections.Specialized;
using Clearloft.Core.Lists;

namespace Clearloft.Tests;

public sealed class FilteredListTests
{
    private sealed class Item(string name, int value)
    {
        public string Name { get; } = name;

        public int Value { get; set; } = value;
    }

    private static readonly IComparer<Item> ByValue = Comparer<Item>.Create((a, b) => a.Value.CompareTo(b.Value));

    private static string[] Names(FilteredList<Item> list) => [.. list.Items.Select(i => i.Name)];

    [Fact]
    public void Sync_keeps_the_source_order_without_a_comparer()
    {
        var list = new FilteredList<Item>();
        Item[] source = [new("c", 3), new("a", 1), new("b", 2)];

        list.Sync(source, _ => true, order: null, resort: true);
        Assert.Equal(["c", "a", "b"], Names(list));

        list.Sync(source, i => i.Name != "a", order: null, resort: false);
        Assert.Equal(["c", "b"], Names(list));

        list.Sync(source, _ => true, order: null, resort: false);
        Assert.Equal(["c", "a", "b"], Names(list));
    }

    [Fact]
    public void Sync_drops_items_that_stop_matching()
    {
        var list = new FilteredList<Item>();
        Item[] source = [new("a", 1), new("b", 2), new("c", 3)];
        list.Sync(source, _ => true, ByValue, resort: true);

        list.Sync(source, i => i.Value != 2, ByValue, resort: true);

        Assert.Equal(["a", "c"], Names(list));
    }

    [Fact]
    public void Resort_orders_every_item()
    {
        var list = new FilteredList<Item>();
        Item[] source = [new("c", 3), new("a", 1), new("b", 2)];

        list.Sync(source, _ => true, ByValue, resort: true);

        Assert.Equal(["a", "b", "c"], Names(list));
    }

    [Fact]
    public void Without_resort_existing_items_keep_their_place()
    {
        var list = new FilteredList<Item>();
        var a = new Item("a", 1);
        var b = new Item("b", 2);
        var c = new Item("c", 5);
        list.Sync([a, b, c], _ => true, ByValue, resort: true);

        // The values change, but the order stays. The new item goes to its sorted place.
        a.Value = 10;
        b.Value = 0;
        c.Value = 20;
        var d = new Item("d", 15);
        list.Sync([a, b, c, d], _ => true, ByValue, resort: false);

        // a(10), b(0), c(20) keep their order. d(15) goes before the first item larger than it: c.
        Assert.Equal(["a", "b", "d", "c"], Names(list));
    }

    [Fact]
    public void Sync_never_clears_the_collection()
    {
        var list = new FilteredList<Item>();
        var actions = new List<NotifyCollectionChangedAction>();
        list.Items.CollectionChanged += (_, e) => actions.Add(e.Action);
        Item[] source = [new("c", 3), new("a", 1), new("b", 2)];

        list.Sync(source, _ => true, ByValue, resort: true);
        list.Sync(source.Reverse().ToArray(), i => i.Value != 1, ByValue, resort: true);
        list.Sync(source, _ => true, null, resort: true);

        Assert.NotEmpty(actions);
        Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, actions);
        Assert.DoesNotContain(NotifyCollectionChangedAction.Replace, actions);
    }
}
