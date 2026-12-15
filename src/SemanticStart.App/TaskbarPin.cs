using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32;

namespace SemanticStart.App;

internal enum TaskbarPinStatus
{
    Pinned,
    AlreadyPinned,
    PinnedElsewhere,
    NotAllowed,
    Unsupported,
    Error,
}

/// <summary>
/// The outcome of a pin, worded for the user. Index is the button's position among pinned apps
/// (0 is first), or -1 when there is no button to point at.
/// </summary>
internal sealed record TaskbarPinResult(TaskbarPinStatus Status, string Message, int Index = -1);

/// <summary>
/// Pins SemanticStart to the taskbar, where it can stand in for the Windows Search button.
///
/// Windows' public request for an app to pin itself needs a Start menu entry and a confirmation
/// prompt, and SemanticStart adds nothing to the Start menu. So this uses the shell's own pinned
/// list, which pins an in-memory shortcut for the current user: no administrator rights, no Start
/// menu entry, and nothing done to explorer.exe. That list is undocumented, so its layout below was
/// checked on Windows 11 builds 22000 through 28000; Windows has shipped changed layouts under new
/// interface ids, which fail the cast and come back as Unsupported rather than calling the wrong
/// method.
///
/// It can only append. There is no safe way to move the new button to the front without rewriting
/// the user's other pins, so the result says where it landed and the user drags it.
///
/// Call only from the UI thread (the list refuses other apartments) and only from an explicit click.
/// </summary>
internal static class TaskbarPin
{
    /// <summary>
    /// The id Windows groups taskbar buttons by. The process and the pinned shortcut share it, so
    /// SemanticStart's windows land on the pinned button instead of opening a second one. Windows
    /// also files the tray icon's notifications under it, and with no Start menu entry to name the
    /// app it may show the id itself, hence the bare product name. It must never change: every pin
    /// ever made carries it, whatever version, folder or architecture made it.
    /// </summary>
    public const string AppUserModelId = "SemanticStart";

    private const string DisplayName = "SemanticStart";
    private const string DragHint = "Drag it to the first spot on the taskbar, right after the Windows buttons where Search sits.";
    private const string ManualHint = "Right-click the SemanticStart Settings button on the taskbar and choose Pin to taskbar instead.";
    private const int ClassNotRegistered = unchecked((int)0x80040154);
    private const int NoInterface = unchecked((int)0x80004002);
    private const uint SigdnFileSysPath = 0x80058000;
    private const int SlgpRawPath = 4;
    private const ushort VtLpwstr = 31;

    private static readonly PropertyKey AppUserModelIdKey = new() { Format = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };

    internal enum PinOwner
    {
        None,
        ThisCopy,
        OtherCopy,
    }

    /// <summary>
    /// Windows reads the id when the app first shows UI, so this runs before any window exists.
    /// </summary>
    public static void SetIdentity()
    {
        var hr = SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
        if (hr != 0)
            Log.Info($"Could not set the taskbar identity (0x{hr:X8}); windows will not group with a pinned button.");
    }

    /// <summary>Pins unless a SemanticStart button is already there. Never throws.</summary>
    public static TaskbarPinResult Pin()
    {
        TaskbarPinResult result;
        try
        {
            result = TryPin();
        }
        catch (Exception ex) when (ex is InvalidCastException or NotSupportedException
            || ex.HResult is ClassNotRegistered or NoInterface)
        {
            Log.Info($"Pinning to the taskbar is not available: {ex.Message}");
            result = Result(TaskbarPinStatus.Unsupported);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Pinning to the taskbar failed");
            result = Result(TaskbarPinStatus.Error, error: ex.HResult);
        }

        Log.Info($"Taskbar pin: {result.Status}, index {result.Index}.");
        return result;
    }

    private static TaskbarPinResult TryPin()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)
            || Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            return Result(TaskbarPinStatus.Unsupported);

        var (owner, index) = Find();
        if (owner == PinOwner.ThisCopy)
            return Result(TaskbarPinStatus.AlreadyPinned, index);
        if (owner == PinOwner.OtherCopy)
            return Result(TaskbarPinStatus.PinnedElsewhere, index);
        if (Blocked())
            return Result(TaskbarPinStatus.NotAllowed);

        Marshal.ThrowExceptionForHR(((IPinnedList3)new TaskbandPin()).PinShellLink(DisplayName, MakeLink()));

        // The shell's other pinning routes report success and pin nothing, so a pin only counts
        // once the list shows it as ours.
        (owner, index) = Find();
        return owner switch
        {
            PinOwner.ThisCopy => Result(TaskbarPinStatus.Pinned, index),
            PinOwner.OtherCopy => Result(TaskbarPinStatus.PinnedElsewhere, index),
            _ => Result(TaskbarPinStatus.Unsupported),
        };
    }

    private static TaskbarPinResult Result(TaskbarPinStatus status, int index = -1, int error = 0) => new(status, status switch
    {
        TaskbarPinStatus.Pinned when index == 0 => "Pinned as the first app on the taskbar.",
        TaskbarPinStatus.Pinned => $"Pinned. {DragHint}",
        TaskbarPinStatus.AlreadyPinned when index == 0 => "Already pinned as the first app on the taskbar.",
        TaskbarPinStatus.AlreadyPinned => $"Already pinned. {DragHint}",
        TaskbarPinStatus.PinnedElsewhere => "A different SemanticStart button is already pinned. To avoid two buttons, right-click it on the taskbar, choose Unpin from taskbar, then pin again here.",
        TaskbarPinStatus.NotAllowed => "Pinning to the taskbar is turned off by a policy on this PC.",
        TaskbarPinStatus.Unsupported => $"Windows didn't let SemanticStart pin itself. {ManualHint}",
        _ => $"Couldn't pin SemanticStart (error 0x{error:X8}). {ManualHint}",
    }, index);

    /// <summary>
    /// Decides whose pin this is. Ours carries our id (on the pinned entry or its shortcut) and
    /// starts this executable. One with our id that starts another path, or with no id at all and
    /// the same file name, belongs to another or older copy (a portable build unpacked somewhere
    /// else, or a pin made by hand): pinning beside it would leave two buttons, and removing it is
    /// the user's call. A shortcut with some other app's id is never ours, whatever its file is called.
    /// </summary>
    internal static PinOwner Owner(string? pinnedId, string? linkId, string? linkTarget, string exe)
    {
        if (linkTarget is null)
            return IsOurs(pinnedId) ? PinOwner.ThisCopy : PinOwner.None;

        if (IsOurs(pinnedId) || IsOurs(linkId))
            return linkTarget.Equals(exe, StringComparison.OrdinalIgnoreCase) ? PinOwner.ThisCopy : PinOwner.OtherCopy;

        return string.IsNullOrEmpty(linkId)
            && Path.GetFileName(linkTarget).Equals(Path.GetFileName(exe), StringComparison.OrdinalIgnoreCase)
                ? PinOwner.OtherCopy
                : PinOwner.None;
    }

    private static bool IsOurs(string? id) => string.Equals(id, AppUserModelId, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The first pinned button that belongs to any copy of SemanticStart, in the shell's own order,
    /// which is the order on screen.
    /// </summary>
    private static (PinOwner Owner, int Index) Find()
    {
        var exe = Environment.ProcessPath ?? string.Empty;
        var list = (IPinnedList3)new TaskbandPin();
        list.EnumObjects(out var items);
        for (var index = 0; ; index++)
        {
            Marshal.ThrowExceptionForHR(items.Next(1, out var item, out var fetched));
            if (fetched == 0)
                return (PinOwner.None, -1);

            try
            {
                var pinnedId = list.GetAppIDForPinnedItem(item, out var id) == 0 ? id : null;
                string? linkId = null, linkTarget = null;
                if (SHGetNameFromIDList(item, SigdnFileSysPath, out var file) == 0 && file is not null
                    && file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(file))
                    (linkId, linkTarget) = ReadLink(file);

                var owner = Owner(pinnedId, linkId, linkTarget, exe);
                if (owner != PinOwner.None)
                    return (owner, index);
            }
            finally
            {
                Marshal.FreeCoTaskMem(item);
            }
        }
    }

    /// <summary>
    /// Reads a pinned shortcut without resolving it, so nothing is repaired or launched. One that
    /// cannot be read is treated as unknown rather than failing the pin over someone else's button.
    /// </summary>
    private static (string? Id, string? Target) ReadLink(string path)
    {
        try
        {
            var link = (IShellLinkW)new ShellLink();
            ((IPersistFile)link).Load(path, 0);
            var target = new StringBuilder(32768);
            link.GetPath(target, target.Capacity, 0, SlgpRawPath);
            ((IPropertyStore)link).GetValue(in AppUserModelIdKey, out var value);
            try
            {
                var id = value.Type == VtLpwstr ? Marshal.PtrToStringUni(value.Pointer) : null;
                return (id, Environment.ExpandEnvironmentVariables(target.ToString()));
            }
            finally
            {
                PropVariantClear(ref value);
            }
        }
        catch (Exception)
        {
            return (null, null);
        }
    }

    private static IShellLinkW MakeLink()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("The executable path is unknown.");

        // Run through `dotnet SemanticStart.App.dll`, the process is the .NET host, and a pin to
        // that would start nothing useful.
        if (Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("SemanticStart is running under dotnet.exe.");

        var link = (IShellLinkW)new ShellLink();
        link.SetPath(exe);
        link.SetWorkingDirectory(Path.GetDirectoryName(exe)!);
        link.SetIconLocation(exe, 0);
        link.SetDescription(DisplayName);

        var store = (IPropertyStore)link;
        var value = new PropVariant { Type = VtLpwstr, Pointer = Marshal.StringToCoTaskMemUni(AppUserModelId) };
        try
        {
            store.SetValue(in AppUserModelIdKey, in value);
        }
        finally
        {
            PropVariantClear(ref value);
        }

        store.Commit();
        return link;
    }

    private static bool Blocked()
    {
        const string policy = @"\Software\Policies\Microsoft\Windows\Explorer";
        return Registry.GetValue("HKEY_CURRENT_USER" + policy, "NoPinningToTaskbar", 0) is not (null or 0)
            || Registry.GetValue("HKEY_LOCAL_MACHINE" + policy, "NoPinningToTaskbar", 0) is not (null or 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid Format;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Type;
        private ushort _reserved1;
        private ushort _reserved2;
        private ushort _reserved3;
        public nint Pointer;
        private nint _tail;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string id);

    [DllImport("shell32.dll")]
    private static extern int SHGetNameFromIDList(nint pidl, uint sigdn, [MarshalAs(UnmanagedType.LPWStr)] out string? name);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink
    {
    }

    // Only the methods called here have real signatures; the rest hold their vtable slots.
    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder buffer, int size, nint findData, int flags);
        void GetIDList();
        void SetIDList();
        void GetDescription();
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
        void GetWorkingDirectory();
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);
        void GetArguments();
        void SetArguments();
        void GetHotkey();
        void SetHotkey();
        void GetShowCmd();
        void SetShowCmd();
        void GetIconLocation();
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath();
        void Resolve();
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount();
        void GetAt();
        void GetValue(in PropertyKey key, out PropVariant value);
        void SetValue(in PropertyKey key, in PropVariant value);
        void Commit();
    }

    [ComImport]
    [Guid("D0191542-7954-4908-BC06-B2360BBE45BA")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumFullIDList
    {
        [PreserveSig]
        int Next(uint count, out nint pidl, out uint fetched);
    }

    [ComImport]
    [Guid("90AA3A4E-1CBA-4233-B8BB-535773D48449")]
    private class TaskbandPin
    {
    }

    // Undocumented. The placeholders keep the slots in the verified order and must never be called.
    [ComImport]
    [Guid("0DD79AE2-D156-45D4-9EEB-3B549769E940")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPinnedList3
    {
        void EnumObjects(out IEnumFullIDList items);
        void GetPinnableInfo();
        void IsPinnable();
        void Resolve();
        void LegacyModify();
        void GetChangeCount();
        void IsPinned();
        void GetPinnedItem();

        [PreserveSig]
        int GetAppIDForPinnedItem(nint pidl, [MarshalAs(UnmanagedType.LPWStr)] out string? id);

        void ItemChangeNotify();
        void UpdateForRemovedItemsAsNecessary();

        [PreserveSig]
        int PinShellLink([MarshalAs(UnmanagedType.LPWStr)] string displayName, IShellLinkW link);
    }
}
