namespace Clearloft.Agent;

/// <summary>Switches for agent features that are built but not turned on yet.</summary>
internal static class AgentFeatures
{
    /// <summary>On since part 3: a leak notice opens the Memory view on the app (<c>Clearloft.exe --memory</c>).</summary>
    public const bool LeakNotices = true;
}
