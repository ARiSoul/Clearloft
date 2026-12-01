using Clearloft.Memory;
using Clearloft.Memory.Windows;

namespace Clearloft.Tests;

public sealed class WindowsMemoryReaderTests
{
    [Fact]
    public void Reads_sane_system_numbers()
    {
        using var reader = new WindowsMemoryReader();
        SystemMemory system = reader.ReadSystem();

        Assert.True(system.TotalPhysicalBytes > 0);
        Assert.InRange(system.AvailablePhysicalBytes, 0, system.TotalPhysicalBytes);
        Assert.InRange(system.CommitChargeBytes, 1, system.CommitLimitBytes);
        Assert.True(system.KernelNonPagedBytes > 0);
        Assert.Null(system.HardFaultsPerSecond);               // a rate needs two reads
        Assert.NotNull(reader.ReadSystem().HardFaultsPerSecond);
    }

    [Fact]
    public void Reads_this_test_process()
    {
        // Windows charges CPU time per clock tick (15.6 ms), so a young test process
        // with its work spread over many threads can still report zero. Burn CPU until
        // the independent oracle sees some, then read: the reader must see at least that.
        TimeSpan oracle = SpinUntilCpuTimeIsCharged();

        using var reader = new WindowsMemoryReader();
        ProcessReadResult result = reader.ReadProcesses();

        ProcessMemory self = Assert.Single(result.Processes, p => p.Id == Environment.ProcessId);
        Assert.True(self.PrivateBytes > 0);
        Assert.True(self.WorkingSetBytes > 0);
        Assert.Equal(Environment.ProcessPath, self.ExecutablePath, ignoreCase: true);
        Assert.True(
            self.CpuTime > TimeSpan.Zero && self.CpuTime >= oracle,
            $"Reader CPU time {self.CpuTime}, Environment.CpuUsage.TotalTime before the read {oracle}.");
        Assert.True(result.Processes.Count > 10);
    }

    /// <summary>Spins (at most 5 s) until the OS reports CPU time for this process; returns that time.</summary>
    private static TimeSpan SpinUntilCpuTimeIsCharged()
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        TimeSpan charged;
        while ((charged = Environment.CpuUsage.TotalTime) == TimeSpan.Zero && DateTime.UtcNow < deadline)
        {
            Thread.SpinWait(100_000);
        }

        return charged;
    }
}
