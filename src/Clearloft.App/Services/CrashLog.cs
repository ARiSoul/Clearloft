using System.Globalization;

namespace Clearloft.App.Services;

/// <summary>Writes unhandled errors to %LOCALAPPDATA%\Clearloft\logs, so a crash can be diagnosed.</summary>
public static class CrashLog
{
    private const int KeepFiles = 20;

    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Clearloft",
        "logs");

    public static void Write(Exception? exception)
    {
        if (exception is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Folder);
            string name = $"crash-{DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)}.txt";
            File.WriteAllText(
                Path.Combine(Folder, name),
                $"Clearloft {typeof(CrashLog).Assembly.GetName().Version}{Environment.NewLine}" +
                $"{Environment.OSVersion} · .NET {Environment.Version} · elevated: {Environment.IsPrivilegedProcess}{Environment.NewLine}{Environment.NewLine}" +
                exception);

            foreach (FileInfo old in new DirectoryInfo(Folder).GetFiles("crash-*.txt")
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
