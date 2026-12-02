using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Security.Principal;
using static Clearloft.Memory.Windows.NativeMethods;

namespace Clearloft.Memory.Windows;

/// <summary>
/// Reads the scheduled tasks that start at logon with the Task Scheduler 2.0 COM API (<c>taskschd.h</c>). Read only:
/// it never registers, changes or runs a task, and the interfaces below do not even declare those methods by name
/// (their vtable slots are placeholders that this code never calls). The COM wrappers come from the source
/// generator, so it works in NativeAOT.
/// </summary>
internal static partial class LogonTasks
{
    /// <summary>TASK_TRIGGER_LOGON.</summary>
    private const int TASK_TRIGGER_LOGON = 9;

    /// <summary>TASK_ACTION_EXEC.</summary>
    private const int TASK_ACTION_EXEC = 0;

    /// <summary>TASK_ENUM_HIDDEN: hidden tasks start at logon too.</summary>
    private const int TASK_ENUM_HIDDEN = 1;

    private const short VARIANT_FALSE = 0;
    private const ushort VT_I4 = 3;
    private const string RootFolder = @"\";
    private const char Quote = '"';

    private static readonly Guid ClassId = new("0F87369F-A4E5-4CFC-BD3E-73E6154572DD");
    private static readonly Guid TaskServiceId = new("2FABA4C7-4DA9-4013-9697-20CC3FD40F85");

    /// <summary>The step and HRESULT of the last failed <see cref="Read"/>, or null.</summary>
    public static string? LastError { get; private set; }

    /// <summary>The logon tasks of the current user or a group. Any COM failure gives an empty list (see <see cref="LastError"/>).</summary>
    public static IReadOnlyList<(string Path, string Name, string? ExecutablePath, bool Enabled)> Read()
    {
        LastError = null;
        if (!EnsureCom(out int comResult))
        {
            LastError = $"CoInitializeEx failed: 0x{comResult:X8}";
            return [];
        }

        int created = CoCreateInstance(ClassId, 0, CLSCTX_INPROC_SERVER, TaskServiceId, out nint pointer);
        if (created < 0 || pointer == 0)
        {
            LastError = $"CoCreateInstance failed: 0x{created:X8}";
            return [];
        }

        var reader = new Reader(CurrentUserNames());
        object? wrapper = null;
        try
        {
            wrapper = new StrategyBasedComWrappers().GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.UniqueInstance);
            var service = (ITaskService)wrapper;
            Check(service.Connect(default, default, default, default), "Connect");
            Check(service.GetFolder(RootFolder, out var root), "GetFolder");
            reader.ReadFolder(reader.Keep(root));
            return reader.Tasks;
        }
        catch (Exception e)
        {
            LastError = e is StepException step ? step.Message : $"{e.GetType().Name}: 0x{e.HResult:X8}";
            return [];
        }
        finally
        {
            reader.ReleaseAll();
            Marshal.Release(pointer);
            (wrapper as ComObject)?.FinalRelease();
        }
    }

    /// <summary>The names a task principal may give for the current user: name, domain\name and SID.</summary>
    private static string[] CurrentUserNames()
    {
        using var identity = WindowsIdentity.GetCurrent();
        string[] names = [Environment.UserName, $@"{Environment.UserDomainName}\{Environment.UserName}", identity.Name];
        return identity.User is { } sid ? [.. names, sid.Value] : names;
    }

    private static void Check(int result, string step)
    {
        if (result < 0)
        {
            throw new StepException($"{step} failed: 0x{result:X8}");
        }
    }

    private static Variant Index(int oneBased) => new() { Type = VT_I4, Value = oneBased };

    private sealed class StepException(string message) : Exception(message);

    /// <summary>Walks the folders and keeps every COM object it gets, to release them all at the end.</summary>
    private sealed class Reader(string[] userNames)
    {
        private readonly HashSet<object> _objects = new(ReferenceEqualityComparer.Instance);

        public List<(string Path, string Name, string? ExecutablePath, bool Enabled)> Tasks { get; } = [];

        public T Keep<T>(T? value)
            where T : class
        {
            var kept = value ?? throw new StepException($"{typeof(T).Name} is null");
            _objects.Add(kept);
            return kept;
        }

        public void ReleaseAll()
        {
            foreach (var item in _objects)
            {
                (item as ComObject)?.FinalRelease();
            }

            _objects.Clear();
        }

        public void ReadFolder(ITaskFolder folder)
        {
            Check(folder.GetTasks(TASK_ENUM_HIDDEN, out var tasksValue), "GetTasks");
            var tasks = Keep(tasksValue);
            Check(tasks.GetCount(out int taskCount), "Tasks.Count");
            for (var i = 1; i <= taskCount; i++)
            {
                Check(tasks.GetItem(Index(i), out var task), "Tasks.Item");
                ReadTask(Keep(task));
            }

            Check(folder.GetFolders(0, out var foldersValue), "GetFolders");
            var folders = Keep(foldersValue);
            Check(folders.GetCount(out int folderCount), "Folders.Count");
            for (var i = 1; i <= folderCount; i++)
            {
                Check(folders.GetItem(Index(i), out var child), "Folders.Item");
                ReadFolder(Keep(child));
            }
        }

        private void ReadTask(IRegisteredTask task)
        {
            Check(task.GetDefinition(out var definitionValue), "Definition");
            var definition = Keep(definitionValue);
            if (!HasLogonTrigger(definition) || !RunsForThisUser(definition))
            {
                return;
            }

            Check(task.GetPath(out var path), "Task.Path");
            Check(task.GetName(out var name), "Task.Name");
            Check(task.GetEnabled(out short enabled), "Task.Enabled");
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            Tasks.Add((path, name, FirstExecutable(definition), enabled != VARIANT_FALSE));
        }

        private bool HasLogonTrigger(ITaskDefinition definition)
        {
            Check(definition.GetTriggers(out var triggersValue), "Triggers");
            var triggers = Keep(triggersValue);
            Check(triggers.GetCount(out int count), "Triggers.Count");
            for (var i = 1; i <= count; i++)
            {
                Check(triggers.GetItem(i, out var trigger), "Triggers.Item");
                Check(Keep(trigger).GetTriggerType(out int type), "Trigger.Type");
                if (type == TASK_TRIGGER_LOGON)
                {
                    return true;
                }
            }

            return false;
        }

        private bool RunsForThisUser(ITaskDefinition definition)
        {
            Check(definition.GetPrincipal(out var principalValue), "Principal");
            var principal = Keep(principalValue);
            Check(principal.GetGroupId(out var groupId), "Principal.GroupId");
            if (!string.IsNullOrWhiteSpace(groupId))
            {
                return true;
            }

            Check(principal.GetUserId(out var userId), "Principal.UserId");
            return !string.IsNullOrWhiteSpace(userId)
                && userNames.Contains(userId.Trim(), StringComparer.OrdinalIgnoreCase);
        }

        private string? FirstExecutable(ITaskDefinition definition)
        {
            Check(definition.GetActions(out var actionsValue), "Actions");
            var actions = Keep(actionsValue);
            Check(actions.GetCount(out int count), "Actions.Count");
            for (var i = 1; i <= count; i++)
            {
                Check(actions.GetItem(i, out var actionValue), "Actions.Item");
                var action = Keep(actionValue);
                Check(action.GetActionType(out int type), "Action.Type");
                if (type != TASK_ACTION_EXEC)
                {
                    continue;
                }

                Check(((IExecAction)action).GetPath(out var path), "ExecAction.Path");
                var expanded = Environment.ExpandEnvironmentVariables(path ?? "").Trim().Trim(Quote).Trim();
                return expanded.Length == 0 ? null : expanded;
            }

            return null;
        }
    }

    /// <summary>A VARIANT as the x64 ABI lays it out (24 bytes; 16 on x86). Only VT_EMPTY and VT_I4 are used.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Variant
    {
        public ushort Type;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
        public nint Value;
        public nint Extra;
    }

    /// <summary>The four IDispatch slots that every Task Scheduler interface starts with. This code never calls them.</summary>
    [GeneratedComInterface]
    [Guid("00020400-0000-0000-C000-000000000046")]
    internal partial interface IDispatch
    {
        [PreserveSig]
        int GetTypeInfoCount(out uint count);

        [PreserveSig]
        int GetTypeInfo(uint index, uint locale, out nint typeInfo);

        [PreserveSig]
        int GetIDsOfNames(in Guid interfaceId, nint names, uint count, uint locale, nint dispatchIds);

        [PreserveSig]
        int Invoke(int dispatchId, in Guid interfaceId, uint locale, ushort flags, nint parameters, nint result, nint exceptionInfo, nint argumentError);
    }

    /// <summary>ITaskService, in vtable order up to Connect.</summary>
    [GeneratedComInterface]
    [Guid("2FABA4C7-4DA9-4013-9697-20CC3FD40F85")]
    internal partial interface ITaskService : IDispatch
    {
        [PreserveSig]
        int GetFolder([MarshalAs(UnmanagedType.BStr)] string path, out ITaskFolder? folder);

        [PreserveSig]
        int UnusedGetRunningTasks();

        [PreserveSig]
        int UnusedNewTask();

        [PreserveSig]
        int Connect(Variant serverName, Variant user, Variant domain, Variant password);
    }

    /// <summary>ITaskFolder, in vtable order up to GetTasks.</summary>
    [GeneratedComInterface]
    [Guid("8CFAC062-A080-4C15-9A88-AA7C2AF80DFC")]
    internal partial interface ITaskFolder : IDispatch
    {
        [PreserveSig]
        int UnusedGetName();

        [PreserveSig]
        int UnusedGetPath();

        [PreserveSig]
        int UnusedGetFolder();

        [PreserveSig]
        int GetFolders(int flags, out ITaskFolderCollection? folders);

        [PreserveSig]
        int UnusedCreateFolder();

        [PreserveSig]
        int UnusedDeleteFolder();

        [PreserveSig]
        int UnusedGetTask();

        [PreserveSig]
        int GetTasks(int flags, out IRegisteredTaskCollection? tasks);
    }

    /// <summary>ITaskFolderCollection, in vtable order up to Item.</summary>
    [GeneratedComInterface]
    [Guid("79184A66-8664-423F-97F1-637356A5D812")]
    internal partial interface ITaskFolderCollection : IDispatch
    {
        [PreserveSig]
        int GetCount(out int count);

        [PreserveSig]
        int GetItem(Variant index, out ITaskFolder? folder);
    }

    /// <summary>IRegisteredTaskCollection, in vtable order up to Item.</summary>
    [GeneratedComInterface]
    [Guid("86627EB4-42A7-41E4-A4D9-AC33A72F2D52")]
    internal partial interface IRegisteredTaskCollection : IDispatch
    {
        [PreserveSig]
        int GetCount(out int count);

        [PreserveSig]
        int GetItem(Variant index, out IRegisteredTask? task);
    }

    /// <summary>IRegisteredTask, in vtable order up to Definition. The slots that change or run a task are placeholders.</summary>
    [GeneratedComInterface]
    [Guid("9C86F320-DEE3-4DD1-B972-A303F26B061E")]
    internal partial interface IRegisteredTask : IDispatch
    {
        [PreserveSig]
        int GetName([MarshalAs(UnmanagedType.BStr)] out string? name);

        [PreserveSig]
        int GetPath([MarshalAs(UnmanagedType.BStr)] out string? path);

        [PreserveSig]
        int UnusedGetState();

        [PreserveSig]
        int GetEnabled(out short enabled);

        [PreserveSig]
        int UnusedPutEnabled();

        [PreserveSig]
        int UnusedRun();

        [PreserveSig]
        int UnusedRunEx();

        [PreserveSig]
        int UnusedGetInstances();

        [PreserveSig]
        int UnusedGetLastRunTime();

        [PreserveSig]
        int UnusedGetLastTaskResult();

        [PreserveSig]
        int UnusedGetNumberOfMissedRuns();

        [PreserveSig]
        int UnusedGetNextRunTime();

        [PreserveSig]
        int GetDefinition(out ITaskDefinition? definition);
    }

    /// <summary>ITaskDefinition, in vtable order up to Actions.</summary>
    [GeneratedComInterface]
    [Guid("F5BC8FC5-536D-4F77-B852-FBC1356FDEB6")]
    internal partial interface ITaskDefinition : IDispatch
    {
        [PreserveSig]
        int UnusedGetRegistrationInfo();

        [PreserveSig]
        int UnusedPutRegistrationInfo();

        [PreserveSig]
        int GetTriggers(out ITriggerCollection? triggers);

        [PreserveSig]
        int UnusedPutTriggers();

        [PreserveSig]
        int UnusedGetSettings();

        [PreserveSig]
        int UnusedPutSettings();

        [PreserveSig]
        int UnusedGetData();

        [PreserveSig]
        int UnusedPutData();

        [PreserveSig]
        int GetPrincipal(out IPrincipal? principal);

        [PreserveSig]
        int UnusedPutPrincipal();

        [PreserveSig]
        int GetActions(out IActionCollection? actions);
    }

    /// <summary>ITriggerCollection, in vtable order up to Item.</summary>
    [GeneratedComInterface]
    [Guid("85DF5081-1B24-4F32-878A-D9D14DF4CB77")]
    internal partial interface ITriggerCollection : IDispatch
    {
        [PreserveSig]
        int GetCount(out int count);

        [PreserveSig]
        int GetItem(int index, out ITrigger? trigger);
    }

    /// <summary>ITrigger, in vtable order up to Type.</summary>
    [GeneratedComInterface]
    [Guid("09941815-EA89-4B5B-89E0-2A773801FAC3")]
    internal partial interface ITrigger : IDispatch
    {
        [PreserveSig]
        int GetTriggerType(out int type);
    }

    /// <summary>IPrincipal, in vtable order up to GroupId.</summary>
    [GeneratedComInterface]
    [Guid("D98D51E5-C9B4-496A-A9C1-18980261CF0F")]
    internal partial interface IPrincipal : IDispatch
    {
        [PreserveSig]
        int UnusedGetId();

        [PreserveSig]
        int UnusedPutId();

        [PreserveSig]
        int UnusedGetDisplayName();

        [PreserveSig]
        int UnusedPutDisplayName();

        [PreserveSig]
        int GetUserId([MarshalAs(UnmanagedType.BStr)] out string? userId);

        [PreserveSig]
        int UnusedPutUserId();

        [PreserveSig]
        int UnusedGetLogonType();

        [PreserveSig]
        int UnusedPutLogonType();

        [PreserveSig]
        int GetGroupId([MarshalAs(UnmanagedType.BStr)] out string? groupId);
    }

    /// <summary>IActionCollection, in vtable order up to Item.</summary>
    [GeneratedComInterface]
    [Guid("02820E19-7B98-4ED2-B2E8-FDCCCEFF619B")]
    internal partial interface IActionCollection : IDispatch
    {
        [PreserveSig]
        int GetCount(out int count);

        [PreserveSig]
        int GetItem(int index, out IAction? action);
    }

    /// <summary>IAction, in vtable order.</summary>
    [GeneratedComInterface]
    [Guid("BAE54997-48B1-4CBE-9965-D6BE263EBEA4")]
    internal partial interface IAction : IDispatch
    {
        [PreserveSig]
        int UnusedGetId();

        [PreserveSig]
        int UnusedPutId();

        [PreserveSig]
        int GetActionType(out int type);
    }

    /// <summary>IExecAction, after the IAction slots, up to Path.</summary>
    [GeneratedComInterface]
    [Guid("4C3D624D-FD6B-49A3-B9B7-09CB3CD3F047")]
    internal partial interface IExecAction : IAction
    {
        [PreserveSig]
        int GetPath([MarshalAs(UnmanagedType.BStr)] out string? path);
    }
}
