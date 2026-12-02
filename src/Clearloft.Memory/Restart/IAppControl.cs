namespace Clearloft.Memory.Restart;

/// <summary>
/// Closes, ends and starts apps for a restart. Every method that takes a key does nothing (0, false or null) when the
/// process has exited or has a different create time than the key (the id was reused).
/// </summary>
public interface IAppControl
{
    /// <summary>Posts <c>WM_CLOSE</c> to the visible, unowned top-level windows of the process.</summary>
    /// <returns>How many windows got the message.</returns>
    int CloseWindows(ProcessKey key);

    /// <summary>True while the process runs. A process that cannot be checked counts as running.</summary>
    bool IsRunning(ProcessKey key);

    /// <summary>Ends the process at once. Unsaved work is lost.</summary>
    bool End(ProcessKey key);

    /// <summary>The app user model id of a packaged process ("Publisher.App_hash!App"), or null for a desktop app.</summary>
    string? PackagedAppId(ProcessKey key);

    /// <summary>Starts the executable at the user's normal level, without arguments, in its own folder.</summary>
    /// <returns>The new process id, or null when it could not start.</returns>
    int? StartDesktop(string path);

    /// <summary>Starts a packaged app through its app user model id.</summary>
    /// <returns>The new process id, or null when it could not start.</returns>
    int? StartPackaged(string appUserModelId);

    /// <summary>The reason the last start failed (an HRESULT or a Win32 error, with the target), or null. For the log.</summary>
    string? LastStartError { get; }
}
