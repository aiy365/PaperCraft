using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PaperCraft.App.Services.Files;

public sealed class WindowsShellContextMenu
{
    private const uint CommandIdFirst = 1;
    private const uint CommandIdLast = 0x7FFF;
    private const uint TrackPopupReturnCommand = 0x0100;
    private const uint TrackPopupRightButton = 0x0002;
    private const uint InvokeUnicode = 0x00004000;
    private const uint InvokePoint = 0x20000000;
    private const int ShowNormal = 1;
    private const int WindowMessageNull = 0x0000;
    private const int WindowMessageDrawItem = 0x002B;
    private const int WindowMessageMeasureItem = 0x002C;
    private const int WindowMessageInitMenuPopup = 0x0117;

    public bool Show(
        Window owner,
        string sourcePath,
        Point screenPosition,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);

        if (!OperatingSystem.IsWindows())
        {
            error = "Windows Shell 菜单仅能在 Windows 上使用。";
            return false;
        }

        if (!File.Exists(sourcePath))
        {
            error = "源文件已不存在；账套内副本仍可继续使用。";
            return false;
        }

        var fullPath = Path.GetFullPath(sourcePath);
        var ownerHandle = new WindowInteropHelper(owner).Handle;
        if (ownerHandle == IntPtr.Zero)
        {
            error = "窗口尚未准备好，无法打开文件菜单。";
            return false;
        }

        IntPtr absoluteItemIdList = IntPtr.Zero;
        IntPtr parentFolderPointer = IntPtr.Zero;
        IntPtr contextMenuPointer = IntPtr.Zero;
        IntPtr popupMenu = IntPtr.Zero;
        IShellFolder? parentFolder = null;
        IContextMenu? contextMenu = null;
        HwndSource? windowSource = null;
        HwndSourceHook? menuHook = null;
        try
        {
            ThrowIfFailed(SHParseDisplayName(
                fullPath,
                IntPtr.Zero,
                out absoluteItemIdList,
                0,
                out _));

            var shellFolderId = typeof(IShellFolder).GUID;
            ThrowIfFailed(SHBindToParent(
                absoluteItemIdList,
                ref shellFolderId,
                out parentFolderPointer,
                out var childItemIdList));
            parentFolder = (IShellFolder)Marshal.GetObjectForIUnknown(
                parentFolderPointer);
            Marshal.Release(parentFolderPointer);
            parentFolderPointer = IntPtr.Zero;

            var contextMenuId = typeof(IContextMenu).GUID;
            ThrowIfFailed(parentFolder.GetUIObjectOf(
                ownerHandle,
                1,
                [childItemIdList],
                ref contextMenuId,
                IntPtr.Zero,
                out contextMenuPointer));
            contextMenu = (IContextMenu)Marshal.GetObjectForIUnknown(
                contextMenuPointer);
            Marshal.Release(contextMenuPointer);
            contextMenuPointer = IntPtr.Zero;

            popupMenu = CreatePopupMenu();
            if (popupMenu == IntPtr.Zero)
            {
                throw new System.ComponentModel.Win32Exception(
                    Marshal.GetLastWin32Error());
            }

            ThrowIfFailed(contextMenu.QueryContextMenu(
                popupMenu,
                0,
                CommandIdFirst,
                CommandIdLast,
                0));

            var contextMenu3 = contextMenu as IContextMenu3;
            var contextMenu2 = contextMenu as IContextMenu2;
            windowSource = HwndSource.FromHwnd(ownerHandle);
            if (windowSource is not null &&
                (contextMenu3 is not null || contextMenu2 is not null))
            {
                menuHook = MenuMessageHook;
                windowSource.AddHook(menuHook);
            }

            _ = SetForegroundWindow(ownerHandle);
            var command = TrackPopupMenuEx(
                popupMenu,
                TrackPopupReturnCommand | TrackPopupRightButton,
                checked((int)Math.Round(screenPosition.X)),
                checked((int)Math.Round(screenPosition.Y)),
                ownerHandle,
                IntPtr.Zero);
            _ = PostMessage(
                ownerHandle,
                WindowMessageNull,
                IntPtr.Zero,
                IntPtr.Zero);
            if (command == 0)
            {
                error = null;
                return true;
            }

            var commandOffset = command - CommandIdFirst;
            var invoke = new ContextMenuInvokeCommandInfo
            {
                Size = Marshal.SizeOf<ContextMenuInvokeCommandInfo>(),
                Mask = InvokeUnicode | InvokePoint,
                Owner = ownerHandle,
                Verb = (IntPtr)commandOffset,
                VerbUnicode = (IntPtr)commandOffset,
                Show = ShowNormal,
                InvokePoint = new NativePoint(
                    checked((int)Math.Round(screenPosition.X)),
                    checked((int)Math.Round(screenPosition.Y))),
            };
            ThrowIfFailed(contextMenu.InvokeCommand(ref invoke));
            error = null;
            return true;

            IntPtr MenuMessageHook(
                IntPtr window,
                int message,
                IntPtr wordParameter,
                IntPtr longParameter,
                ref bool handled)
            {
                if (message is not (
                    WindowMessageInitMenuPopup or
                    WindowMessageDrawItem or
                    WindowMessageMeasureItem))
                {
                    return IntPtr.Zero;
                }

                if (contextMenu3 is not null)
                {
                    var result = contextMenu3.HandleMenuMessage(
                        (uint)message,
                        wordParameter,
                        longParameter,
                        out var messageResult);
                    handled = result >= 0;
                    return messageResult;
                }

                if (contextMenu2 is not null)
                {
                    handled = contextMenu2.HandleMenuMessage(
                        (uint)message,
                        wordParameter,
                        longParameter) >= 0;
                }

                return IntPtr.Zero;
            }
        }
        catch (Exception exception) when (
            exception is COMException
            or ExternalException
            or IOException
            or UnauthorizedAccessException
            or ArgumentException
            or System.ComponentModel.Win32Exception
            or OverflowException)
        {
            error = exception.Message;
            return false;
        }
        finally
        {
            if (windowSource is not null && menuHook is not null)
            {
                windowSource.RemoveHook(menuHook);
            }

            if (popupMenu != IntPtr.Zero)
            {
                _ = DestroyMenu(popupMenu);
            }

            if (contextMenu is not null)
            {
                _ = Marshal.FinalReleaseComObject(contextMenu);
            }

            if (contextMenuPointer != IntPtr.Zero)
            {
                Marshal.Release(contextMenuPointer);
            }

            if (parentFolder is not null)
            {
                _ = Marshal.FinalReleaseComObject(parentFolder);
            }

            if (parentFolderPointer != IntPtr.Zero)
            {
                Marshal.Release(parentFolderPointer);
            }

            if (absoluteItemIdList != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(absoluteItemIdList);
            }
        }
    }

    private static void ThrowIfFailed(int result)
    {
        if (result < 0)
        {
            Marshal.ThrowExceptionForHR(result);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativePoint
    {
        public NativePoint(int x, int y)
        {
            X = x;
            Y = y;
        }

        public readonly int X;

        public readonly int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ContextMenuInvokeCommandInfo
    {
        public int Size;
        public uint Mask;
        public IntPtr Owner;
        public IntPtr Verb;

        [MarshalAs(UnmanagedType.LPStr)]
        public string? Parameters;

        [MarshalAs(UnmanagedType.LPStr)]
        public string? Directory;

        public int Show;
        public uint HotKey;
        public IntPtr Icon;

        [MarshalAs(UnmanagedType.LPStr)]
        public string? Title;

        public IntPtr VerbUnicode;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string? ParametersUnicode;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string? DirectoryUnicode;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string? TitleUnicode;

        public NativePoint InvokePoint;
    }

    [ComImport]
    [Guid("000214E6-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder
    {
        [PreserveSig]
        int ParseDisplayName(
            IntPtr owner,
            IntPtr bindContext,
            [MarshalAs(UnmanagedType.LPWStr)] string displayName,
            ref uint eaten,
            out IntPtr itemIdList,
            ref uint attributes);

        [PreserveSig]
        int EnumObjects(
            IntPtr owner,
            uint flags,
            out IntPtr enumItemIdList);

        [PreserveSig]
        int BindToObject(
            IntPtr itemIdList,
            IntPtr bindContext,
            ref Guid interfaceId,
            out IntPtr result);

        [PreserveSig]
        int BindToStorage(
            IntPtr itemIdList,
            IntPtr bindContext,
            ref Guid interfaceId,
            out IntPtr result);

        [PreserveSig]
        int CompareIds(
            IntPtr parameter,
            IntPtr firstItemIdList,
            IntPtr secondItemIdList);

        [PreserveSig]
        int CreateViewObject(
            IntPtr owner,
            ref Guid interfaceId,
            out IntPtr result);

        [PreserveSig]
        int GetAttributesOf(
            uint count,
            [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)]
            IntPtr[] itemIdLists,
            ref uint attributes);

        [PreserveSig]
        int GetUIObjectOf(
            IntPtr owner,
            uint count,
            [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)]
            IntPtr[] itemIdLists,
            ref Guid interfaceId,
            IntPtr reserved,
            out IntPtr result);
    }

    [ComImport]
    [Guid("000214E4-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig]
        int QueryContextMenu(
            IntPtr menu,
            uint indexMenu,
            uint commandIdFirst,
            uint commandIdLast,
            uint flags);

        [PreserveSig]
        int InvokeCommand(ref ContextMenuInvokeCommandInfo command);

        [PreserveSig]
        int GetCommandString(
            nuint commandOffset,
            uint type,
            IntPtr reserved,
            IntPtr name,
            uint nameLength);
    }

    [ComImport]
    [Guid("000214F4-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2 : IContextMenu
    {
        [PreserveSig]
        int HandleMenuMessage(
            uint message,
            IntPtr wordParameter,
            IntPtr longParameter);
    }

    [ComImport]
    [Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu3 : IContextMenu2
    {
        [PreserveSig]
        int HandleMenuMessage(
            uint message,
            IntPtr wordParameter,
            IntPtr longParameter,
            out IntPtr result);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(
        string name,
        IntPtr bindContext,
        out IntPtr itemIdList,
        uint attributesIn,
        out uint attributesOut);

    [DllImport("shell32.dll")]
    private static extern int SHBindToParent(
        IntPtr itemIdList,
        ref Guid interfaceId,
        out IntPtr parent,
        out IntPtr childItemIdList);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(
        IntPtr menu,
        uint flags,
        int x,
        int y,
        IntPtr owner,
        IntPtr parameters);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(
        IntPtr window,
        int message,
        IntPtr wordParameter,
        IntPtr longParameter);
}
