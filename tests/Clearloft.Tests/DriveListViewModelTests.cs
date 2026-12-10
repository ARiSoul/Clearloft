using System.Collections.Specialized;
using Clearloft.App.ViewModels;
using Clearloft.Core;

namespace Clearloft.Tests;

public sealed class DriveListViewModelTests
{
    private sealed class FakeDrives : IDriveService, IDisposable
    {
        private int _calls;

        public IReadOnlyList<DriveSummary> Drives { get; set; } = [];

        /// <summary>Closed, it holds a query like a drive that is away.</summary>
        public ManualResetEventSlim Gate { get; } = new(initialState: true);

        public Exception? Error { get; set; }

        public int Calls => _calls;

        public IReadOnlyList<DriveSummary> GetDrives()
        {
            Interlocked.Increment(ref _calls);
            Gate.Wait(TestContext.Current.CancellationToken);
            return Error is null ? Drives : throw Error;
        }

        public void Dispose() => Gate.Dispose();
    }

    private static DriveSummary Drive(string root, long free) => new(root, "Data", "NTFS", DriveKind.Fixed, 1_000_000, free);

    [Fact]
    public async Task A_refresh_updates_the_items_in_place()
    {
        using var service = new FakeDrives { Drives = [Drive(@"C:\", 10_000), Drive(@"D:\", 20_000)] };
        var list = new DriveListViewModel(service);
        list.Load();
        DriveItemViewModel[] before = [.. list.Items];
        var events = new List<string>();
        var changes = new List<NotifyCollectionChangedAction>();
        before[0].PropertyChanged += (_, e) => events.Add("C:" + e.PropertyName);
        before[1].PropertyChanged += (_, e) => events.Add("D:" + e.PropertyName);
        list.Items.CollectionChanged += (_, e) => changes.Add(e.Action);

        service.Drives = [Drive(@"C:\", 10_000), Drive(@"D:\", 900_000)];
        await list.RefreshAsync();

        Assert.Equal(before, list.Items);
        Assert.Empty(changes);
        Assert.Equal(["D:Subtitle", "D:UsedPercent"], events.Order());
        Assert.Equal(10, list.Items[1].UsedPercent, precision: 6);
    }

    [Fact]
    public void Drives_come_and_go_without_a_change_of_the_others()
    {
        using var service = new FakeDrives { Drives = [Drive(@"C:\", 1), Drive(@"E:\", 1)] };
        var list = new DriveListViewModel(service);
        list.Load();
        DriveItemViewModel e = list.Items[1];

        service.Drives = [Drive(@"D:\", 1), Drive(@"E:\", 2), Drive(@"F:\", 1)];
        list.Load();

        Assert.Equal([@"D:\", @"E:\", @"F:\"], list.Items.Select(static d => d.RootPath));
        Assert.Same(e, list.Items[1]);
    }

    [Fact]
    public async Task One_query_runs_at_a_time_and_a_late_one_is_not_shown()
    {
        using var service = new FakeDrives { Drives = [Drive(@"C:\", 1)] };
        var list = new DriveListViewModel(service);
        service.Gate.Reset();
        Task slow = list.RefreshAsync();
        Assert.True(list.RefreshAsync().IsCompletedSuccessfully);
        Assert.False(slow.IsCompleted);

        list.Discard();
        service.Gate.Set();
        await slow;

        Assert.Empty(list.Items);
        Assert.Equal(1, service.Calls);
        await list.RefreshAsync();
        Assert.Single(list.Items);
    }

    [Fact]
    public async Task A_failed_query_keeps_the_items_and_the_next_one_runs()
    {
        using var service = new FakeDrives { Drives = [Drive(@"C:\", 1)] };
        var list = new DriveListViewModel(service);
        list.Load();

        service.Error = new IOException("The device is not ready.");
        await list.RefreshAsync();
        Assert.Single(list.Items);

        service.Error = null;
        service.Drives = [];
        await list.RefreshAsync();
        Assert.Empty(list.Items);
    }
}
