namespace Clearloft.Agent;

/// <summary>Switches for agent features that are built but not turned on yet.</summary>
internal static class AgentFeatures
{
    /// <summary>Off in part 2: there is no Memory view to open from a leak notice yet (part 3).</summary>
    public const bool LeakNotices = false;
}
