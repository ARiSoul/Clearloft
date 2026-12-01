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
        using var reader = new WindowsMemoryReader();
        ProcessReadResult result = reader.ReadProcesses();

        ProcessMemory self = Assert.Single(result.Processes, p => p.Id == Environment.ProcessId);
        Assert.True(self.PrivateBytes > 0);
        Assert.True(self.WorkingSetBytes > 0);
        Assert.Equal(Environment.ProcessPath, self.ExecutablePath, ignoreCase: true);
        Assert.True(self.CpuTime > TimeSpan.Zero);
        Assert.True(result.Processes.Count > 10);
    }
}
