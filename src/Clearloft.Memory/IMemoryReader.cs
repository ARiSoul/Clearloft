namespace Clearloft.Memory;

/// <summary>Reads memory data from the machine, so the diagnosis can be tested with fakes.</summary>
public interface IMemoryReader
{
    /// <summary>Reads the system-wide memory counters.</summary>
    SystemMemory ReadSystem();

    /// <summary>Reads the memory use of all processes that the caller can open.</summary>
    ProcessReadResult ReadProcesses();
}
