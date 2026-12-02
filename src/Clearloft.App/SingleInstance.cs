using System.Runtime.InteropServices;
using Clearloft.Agent.Contracts;
using Clearloft.App.Services;
using Microsoft.Windows.AppLifecycle;

namespace Clearloft.App;

/// <summary>
/// Keeps one Clearloft window. A second start (from the tray agent's "Open Clearloft", a
/// shortcut or the command line) hands its activation to the running window and exits.
/// </summary>
internal static partial class SingleInstance
{
    private const string Key = "Clearloft.Main";
    private const uint Infinite = 0xFFFFFFFF;

    /// <summary>
    /// True when this process is the main instance and must start the app. False when the
    /// activation went to the running window and this process must exit.
    /// </summary>
    public static bool TryBecomeMain()
    {
        AppInstance main;
        try
        {
            main = AppInstance.FindOrRegisterForKey(Key);
        }
        catch (Exception ex)
        {
            // Without the instance registry, behave as before: open a window.
            CrashLog.Write(ex);
            return true;
        }

        if (main.IsCurrent)
        {
            return true;
        }

        try
        {
            // This process was just started by the user, so it may bring a window to the front.
            // Pass that right on, so the running window can come to the front itself.
            _ = AllowSetForegroundWindow((int)main.ProcessId);
            RedirectAndWait(main, AppInstance.GetCurrent().GetActivatedEventArgs());
            return false;
        }
        catch (Exception ex)
        {
            // For example, the running window is elevated and this one is not. Open a second
            // window rather than nothing.
            CrashLog.Write(ex);
            return true;
        }
    }

    /// <summary>
    /// In the main instance: when another start hands over its activation, bring the window to
    /// the front (restored if it was minimized), then pass the arguments of that start to
    /// <paramref name="onArguments"/>. The event arrives on a background thread; both steps run on the UI thread.
    /// </summary>
    public static void BringToFrontOnActivation(Microsoft.UI.Xaml.Window window, Action<IReadOnlyList<string>> onArguments)
    {
        try
        {
            AppInstance.GetCurrent().Activated += (_, e) =>
            {
                // Read the arguments here: the event object is only valid for this call.
                IReadOnlyList<string> arguments = [];
                try
                {
                    if (e.Kind == ExtendedActivationKind.Launch
                        && e.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch)
                    {
                        // The redirected arguments start with the program path: drop it, like the first launch.
                        arguments = LaunchArguments.WithoutProgram(
                            LaunchArguments.Split(launch.Arguments ?? string.Empty), Environment.ProcessPath);
                    }
                }
                catch (Exception ex)
                {
                    CrashLog.Write(ex);
                }

                window.DispatcherQueue.TryEnqueue(() =>
                {
                    if (window.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter
                        {
                            State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized,
                        } presenter)
                    {
                        presenter.Restore();
                    }

                    window.Activate();
                    _ = SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(window));
                    if (arguments.Count > 0)
                    {
                        onArguments(arguments);
                    }
                });
            };
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
        }
    }

    /// <summary>
    /// Gives up the key, so a new process can become the main instance (restart, restart as
    /// administrator). Call <see cref="Reclaim"/> if that new process does not start.
    /// </summary>
    public static void Release()
    {
        try
        {
            AppInstance.GetCurrent().UnregisterKey();
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
        }
    }

    /// <summary>Takes the key back after a <see cref="Release"/> whose restart did not happen.</summary>
    public static void Reclaim()
    {
        try
        {
            _ = AppInstance.FindOrRegisterForKey(Key);
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
        }
    }

    /// <summary>
    /// The redirect is asynchronous COM; the STA thread must keep pumping while it waits
    /// (the documented Windows App SDK pattern), so it waits with CoWaitForMultipleObjects.
    /// </summary>
    private static void RedirectAndWait(AppInstance target, AppActivationArguments arguments)
    {
        nint done = CreateEventW(0, bManualReset: true, bInitialState: false, null);
        if (done == 0)
        {
            throw new InvalidOperationException("Could not create the redirect event.");
        }

        try
        {
            Exception? failure = null;
            _ = Task.Run(() =>
            {
                try
                {
                    target.RedirectActivationToAsync(arguments).AsTask().Wait();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    _ = SetEvent(done);
                }
            });

            nint[] handles = [done];
            int hr = CoWaitForMultipleObjects(0, Infinite, 1, handles, out _);
            Marshal.ThrowExceptionForHR(hr);
            if (failure is not null)
            {
                throw failure;
            }
        }
        finally
        {
            _ = CloseHandle(done);
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateEventW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateEventW(nint lpEventAttributes, [MarshalAs(UnmanagedType.Bool)] bool bManualReset, [MarshalAs(UnmanagedType.Bool)] bool bInitialState, string? lpName);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetEvent(nint hEvent);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);

    [LibraryImport("ole32.dll")]
    private static partial int CoWaitForMultipleObjects(uint dwFlags, uint dwTimeout, uint cHandles, [In] nint[] pHandles, out uint lpdwindex);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int dwProcessId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hWnd);
}
