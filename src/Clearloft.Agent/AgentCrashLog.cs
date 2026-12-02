using System.Globalization;

namespace Clearloft.Agent;

/// <summary>Writes the agent's unhandled errors to %LOCALAPPDATA%\Clearloft\logs, so a crash can be diagnosed.</summary>
internal static class AgentCrashLog
{
    private const int KeepFiles = 20;
    private const string Prefix = "agent-crash-";

    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Clearloft",
        "logs");

    /// <summary>Writes one log file, then keeps only the newest <see cref="KeepFiles"/>. Never throws.</summary>
    /// <param name="exception">The error to write. Nothing is written when it is null.</param>
    /// <param name="context">An optional first line that says what failed.</param>
    public static void Write(Exception? exception, string? context = null)
    {
        if (exception is null)
        {
            return;
        }

        WriteFile(context, exception.ToString());
    }

    /// <summary>Writes one log file with <paramref name="text"/> and no error, for an event worth keeping. Never throws.</summary>
    public static void WriteNote(string text) => WriteFile(text, null);

    private static void WriteFile(string? context, string? details)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string name = $"{Prefix}{DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)}.txt";
            File.WriteAllText(
                Path.Combine(Folder, name),
                (context is null ? "" : context + Environment.NewLine) +
                $"Clearloft.Agent {AgentHost.AgentVersion}{Environment.NewLine}" +
                $"{Environment.OSVersion} · .NET {Environment.Version}{Environment.NewLine}{Environment.NewLine}" +
                details);

            foreach (FileInfo old in new DirectoryInfo(Folder).GetFiles(Prefix + "*.txt")
                         .OrderByDescending(static f => f.Name)
                         .Skip(KeepFiles))
            {
                old.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Logging must never cause a second failure.
        }
    }
}
