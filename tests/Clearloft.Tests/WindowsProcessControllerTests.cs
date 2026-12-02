using System.Diagnostics;
using Clearloft.Memory;
using Clearloft.Memory.Windows;

namespace Clearloft.Tests;

public sealed class WindowsProcessControllerTests
{
    [Fact]
    public void The_reader_fills_the_create_time()
    {
        using var reader = new WindowsMemoryReader();
        ProcessMemory self = Assert.Single(reader.ReadProcesses().Processes, p => p.Id == Environment.ProcessId);

        using Process me = Process.GetCurrentProcess();
        Assert.NotEqual(0, self.CreateTime);
        Assert.Equal(me.StartTime.ToFileTime(), self.CreateTime);
        Assert.Equal(new ProcessKey(self.Id, self.CreateTime), self.Key);
    }

    [Fact]
    public void Reads_and_sets_the_memory_priority_of_a_child()
    {
        using Process child = StartChild();
        try
        {
            ProcessKey key = KeyOf(child);
            var controller = new WindowsProcessController();

            Assert.True(controller.TryGetMemoryPriority(key, out int before));
            // A child inherits its parent's memory priority: 5 on a desktop, lower on some CI runners.
            Assert.InRange(before, 1, 5);
            int target = before == 2 ? 1 : 2;
            Assert.True(controller.TrySetMemoryPriority(key, target));
            Assert.True(controller.TryGetMemoryPriority(key, out int after));
            Assert.Equal(target, after);
        }
        finally
        {
            Kill(child);
        }
    }

    [Fact]
    public void A_wrong_create_time_is_refused()
    {
        using Process child = StartChild();
        try
        {
            ProcessKey key = KeyOf(child);
            ProcessKey wrong = key with { CreateTime = key.CreateTime + 1 };
            var controller = new WindowsProcessController();

            Assert.False(controller.TryGetMemoryPriority(wrong, out _));
            Assert.False(controller.TrySetMemoryPriority(wrong, 2));
            Assert.False(controller.TryTrimWorkingSet(wrong));
        }
        finally
        {
            Kill(child);
        }
    }

    [Fact]
    public void An_exited_process_is_refused()
    {
        using Process child = StartChild();
        ProcessKey key = KeyOf(child);
        Kill(child);
        var controller = new WindowsProcessController();

        Assert.False(controller.TryGetMemoryPriority(key, out _));
        Assert.False(controller.TrySetMemoryPriority(key, 2));
        Assert.False(controller.TryTrimWorkingSet(key));
    }

    [Fact]
    public void Trims_the_working_set_of_a_child()
    {
        using Process child = StartChild();
        try
        {
            Assert.True(new WindowsProcessController().TryTrimWorkingSet(KeyOf(child)));
        }
        finally
        {
            Kill(child);
        }
    }

    private static Process StartChild() => Process.Start(new ProcessStartInfo("ping", "-n 30 127.0.0.1")
    {
        CreateNoWindow = true,
        UseShellExecute = false,
    })!;

    private static ProcessKey KeyOf(Process process) => new(process.Id, process.StartTime.ToFileTime());

    private static void Kill(Process child)
    {
        try
        {
            child.Kill();
        }
        catch (InvalidOperationException)
        {
        }

        child.WaitForExit();
    }
}
