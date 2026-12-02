namespace Clearloft.Memory;

/// <summary>Names one process for its whole life: a reused process id has a different create time.</summary>
public readonly record struct ProcessKey(int Id, long CreateTime);

/// <summary>
/// Changes how Windows treats one process. Every method returns false when the process cannot be opened,
/// has exited, or has a different create time than the key (the id was reused).
/// </summary>
public interface IProcessController
{
    /// <summary>Reads the memory priority (1 to 7; 5 is normal).</summary>
    bool TryGetMemoryPriority(ProcessKey key, out int priority);

    /// <summary>Sets the memory priority (2 is low).</summary>
    bool TrySetMemoryPriority(ProcessKey key, int priority);

    /// <summary>Moves the pages of the working set to the standby list.</summary>
    bool TryTrimWorkingSet(ProcessKey key);
}
