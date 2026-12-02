using System.Globalization;
using System.Text;
using Clearloft.Localization;
using static Clearloft.Agent.NativeMethods;

namespace Clearloft.Agent;

/// <summary>
/// Writes one diagnostics file at start when <see cref="Variable"/> is "1": the GC settings that apply, whether ICU
/// is loaded, and the tray text in each language. For checks of the published agent; off by default.
/// </summary>
internal static class AgentDiagnostics
{
    /// <summary>The environment variable that turns the diagnostics on.</summary>
    public const string Variable = "CLEARLOFT_AGENT_DIAG";

    /// <summary>
    /// For measurements only, like <see cref="Variable"/>: when this environment variable holds an image name at
    /// start (for example "ClearloftFocusProbe.exe"), focus mode changes only processes with that image name, so it
    /// can be tried on a real PC without touching the user's apps. Empty or missing means no limit.
    /// </summary>
    public const string FocusScopeVariable = "CLEARLOFT_AGENT_FOCUS_SCOPE";

    private const string FileName = "agent-diag.txt";

    /// <summary>Writes the file when the variable is set. Never throws.</summary>
    public static void WriteIfEnabled()
    {
        if (Environment.GetEnvironmentVariable(Variable) != "1")
        {
            return;
        }

        try
        {
            var text = new StringBuilder();
            text.AppendLine(CultureInfo.InvariantCulture, $"Clearloft.Agent {AgentHost.AgentVersion} at {DateTime.UtcNow:O}");
            text.AppendLine("GC configuration:");
            foreach (KeyValuePair<string, object> setting in GC.GetConfigurationVariables().OrderBy(static s => s.Key, StringComparer.Ordinal))
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"  {setting.Key} = {setting.Value}");
            }

            CultureInfo previous = CultureInfo.CurrentUICulture;
            try
            {
                foreach (string language in AppLanguages.Supported)
                {
                    CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
                    text.AppendLine(CultureInfo.InvariantCulture, $"Tray_Open [{language}]: {Loc.Get("Tray_Open")}");
                }
            }
            finally
            {
                CultureInfo.CurrentUICulture = previous;
            }

            // After the culture lookups, which would have loaded it.
            text.AppendLine(CultureInfo.InvariantCulture, $"ICU loaded: {IsLoaded("icu.dll") || IsLoaded("icuuc.dll")}");

            Directory.CreateDirectory(AgentCrashLog.Folder);
            File.WriteAllText(Path.Combine(AgentCrashLog.Folder, FileName), text.ToString());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CultureNotFoundException)
        {
            // Diagnostics must never stop the agent.
        }
    }

    private static unsafe bool IsLoaded(string module)
    {
        fixed (char* name = module)
        {
            return GetModuleHandle(name) != 0;
        }
    }
}
