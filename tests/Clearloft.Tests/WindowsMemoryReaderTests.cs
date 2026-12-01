using Clearloft.Memory;
using System.Runtime.InteropServices;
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
    public void List_counters_are_null_while_closed()
    {
        using var reader = new WindowsMemoryReader { IncludeListCounters = false };
        SystemMemory closed = reader.ReadSystem();
        Assert.Null(closed.StandbyBytes);
        Assert.Null(closed.ModifiedBytes);
        Assert.Null(closed.FreeBytes);
        Assert.Null(reader.ReadSystem().HardFaultsPerSecond);

        reader.IncludeListCounters = true;
        Assert.Null(reader.ReadSystem().HardFaultsPerSecond);     // the first rate after reopening
        SystemMemory open = reader.ReadSystem();
        Assert.NotNull(open.StandbyBytes);
        Assert.NotNull(open.ModifiedBytes);
        Assert.NotNull(open.FreeBytes);
        Assert.NotNull(open.HardFaultsPerSecond);

        reader.IncludeListCounters = false;
        Assert.Null(reader.ReadSystem().StandbyBytes);
    }

    [Fact]
    public void Reuses_cached_paths_on_the_next_read()
    {
        using var reader = new WindowsMemoryReader();
        _ = reader.ReadProcesses();
        Assert.True(reader.PathLookups > 0);

        ProcessReadResult result = reader.ReadProcesses();

        // New processes may start between the two reads, so allow a few lookups.
        Assert.True(
            reader.PathLookups < result.Processes.Count / 10.0,
            $"{reader.PathLookups} path lookups for {result.Processes.Count} processes.");
    }

    [Fact]
    public void A_second_read_creates_almost_no_name_strings()
    {
        using var reader = new WindowsMemoryReader();
        _ = reader.ReadProcesses();
        Assert.True(reader.NameAllocations > 0);

        ProcessReadResult result = reader.ReadProcesses();

        Assert.True(
            reader.NameAllocations < result.Processes.Count / 10.0,
            $"{reader.NameAllocations} name strings for {result.Processes.Count} processes.");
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

    [Fact]
    public void Reads_services_and_memory_compression_without_elevation()
    {
        using var reader = new WindowsMemoryReader();
        ProcessReadResult result = reader.ReadProcesses();
        SystemMemory system = reader.ReadSystem();

        // Services run in session 0 under other accounts; the reader must see their numbers anyway.
        Assert.Contains(result.Processes, p => p.SessionId == 0 && p.PrivateBytes > 0);
        Assert.Equal(0, result.UnreadableProcesses);

        // "Memory Compression" exists only while memory compression is on; an independent oracle
        // (System.Diagnostics.Process, fine in a test) says whether it runs now.
        if (System.Diagnostics.Process.GetProcessesByName("Memory Compression").Length > 0)
        {
            Assert.Contains(result.Processes, p => p.Name == "Memory Compression" && p.WorkingSetBytes > 0);
            Assert.NotNull(system.CompressedBytes);
        }
    }

    [Fact]
    public void Process_information_matches_the_64_bit_layout()
    {
        // Offsets of SYSTEM_PROCESS_INFORMATION on 64-bit Windows (x64 and ARM64), from ntexapi.h.
        static int Offset(string field) => (int)Marshal.OffsetOf<NativeMethods.SYSTEM_PROCESS_INFORMATION>(field);

        Assert.Equal(8, IntPtr.Size);
        Assert.Equal(256, Marshal.SizeOf<NativeMethods.SYSTEM_PROCESS_INFORMATION>());
        Assert.Equal(40, Offset("UserTime"));
        Assert.Equal(48, Offset("KernelTime"));
        Assert.Equal(56, Offset("ImageName"));
        Assert.Equal(80, Offset("UniqueProcessId"));
        Assert.Equal(88, Offset("InheritedFromUniqueProcessId"));
        Assert.Equal(100, Offset("SessionId"));
        Assert.Equal(144, Offset("WorkingSetSize"));
        Assert.Equal(200, Offset("PrivatePageCount"));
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
