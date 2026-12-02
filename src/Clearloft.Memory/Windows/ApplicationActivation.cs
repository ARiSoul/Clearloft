using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using static Clearloft.Memory.Windows.NativeMethods;

namespace Clearloft.Memory.Windows;

/// <summary>
/// Starts a packaged app through its app user model id with <c>IApplicationActivationManager</c> (plain COM, no
/// Windows App SDK). The COM wrapper comes from the source generator, so it works in NativeAOT.
/// </summary>
internal static partial class ApplicationActivation
{
    private const uint COINIT_APARTMENTTHREADED = 0x2;
    private const uint CLSCTX_LOCAL_SERVER = 0x4;
    private const int S_OK = 0;
    private const int S_FALSE = 1;
    private const int RPC_E_CHANGED_MODE = unchecked((int)0x8001_0106);

    /// <summary>ACTIVATEOPTIONS.AO_NONE.</summary>
    private const int AO_NONE = 0;

    private static readonly Guid ClassId = new("45BA127D-10A8-46EA-8AB7-56EA9078943C");
    private static readonly Guid InterfaceId = new("2E941141-7F97-4756-BA1D-9DECDE894A3D");

    private static int _lastComResult;

    /// <summary>True on a thread that called CoInitializeEx (or found COM ready in another mode).</summary>
    [ThreadStatic]
    private static bool t_comReady;

    /// <summary>The step and HRESULT of the last failed <see cref="Activate"/>, or null.</summary>
    public static string? LastError { get; private set; }

    /// <summary>Starts the app; the new process id, or null when Windows could not start it (see <see cref="LastError"/>).</summary>
    public static int? Activate(string appUserModelId)
    {
        LastError = null;
        if (!EnsureCom())
        {
            LastError = $"CoInitializeEx failed: 0x{_lastComResult:X8}";
            return null;
        }

        int created = CoCreateInstance(ClassId, 0, CLSCTX_LOCAL_SERVER, InterfaceId, out nint pointer);
        if (created < 0 || pointer == 0)
        {
            LastError = $"CoCreateInstance failed: 0x{created:X8}";
            return null;
        }

        object? wrapper = null;
        try
        {
            wrapper = new StrategyBasedComWrappers().GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.UniqueInstance);
            var manager = (IApplicationActivationManager)wrapper;
            int result = manager.ActivateApplication(appUserModelId, null, AO_NONE, out uint processId);
            if (result >= 0 && processId != 0)
            {
                return (int)processId;
            }

            LastError = $"ActivateApplication failed: 0x{result:X8}, process id {processId}";
            return null;
        }
        catch (COMException e)
        {
            LastError = $"ActivateApplication threw: 0x{e.HResult:X8}";
            return null;
        }
        finally
        {
            // The wrapper holds its own reference: release ours, then the wrapper's at once.
            Marshal.Release(pointer);
            (wrapper as ComObject)?.FinalRelease();
        }
    }

    /// <summary>Initialises COM on this thread once. COM already set up in the other apartment mode works too.</summary>
    private static bool EnsureCom()
    {
        if (t_comReady)
        {
            return true;
        }

        int result = CoInitializeEx(0, COINIT_APARTMENTTHREADED);
        _lastComResult = result;
        t_comReady = result is S_OK or S_FALSE or RPC_E_CHANGED_MODE;
        return t_comReady;
    }

    /// <summary>IApplicationActivationManager from shobjidl_core.h, with its methods in vtable order.</summary>
    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D")]
    internal partial interface IApplicationActivationManager
    {
        [PreserveSig]
        int ActivateApplication(string appUserModelId, string? arguments, int options, out uint processId);

        [PreserveSig]
        int ActivateForFile(string appUserModelId, nint itemArray, string? verb, out uint processId);

        [PreserveSig]
        int ActivateForProtocol(string appUserModelId, nint itemArray, out uint processId);
    }
}
