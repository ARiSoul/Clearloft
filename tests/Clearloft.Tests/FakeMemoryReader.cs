using Clearloft.Memory;

namespace Clearloft.Tests;

/// <summary>Returns whatever the test sets, or a value computed by a function.</summary>
internal sealed class FakeMemoryReader : IMemoryReader
{
    public SystemMemory System { get; set; } = new(
        TotalPhysicalBytes: 16L << 30, AvailablePhysicalBytes: 8L << 30,
        CommitChargeBytes: 8L << 30, CommitLimitBytes: 24L << 30,
        KernelPagedBytes: 0, KernelNonPagedBytes: 0,
        StandbyBytes: null, ModifiedBytes: null, FreeBytes: null, CompressedBytes: null, HardFaultsPerSecond: null);

    public ProcessReadResult Processes { get; set; } = new([], 0);

    /// <summary>When set, replaces <see cref="Processes"/>.</summary>
    public Func<ProcessReadResult>? ProcessesFactory { get; set; }

    public SystemMemory ReadSystem() => System;

    public ProcessReadResult ReadProcesses() => ProcessesFactory?.Invoke() ?? Processes;
}

/// <summary>A clock that the test moves by hand.</summary>
internal sealed class FakeTimeProvider : TimeProvider
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => UtcNow;

    public void Advance(TimeSpan by) => UtcNow += by;
}
