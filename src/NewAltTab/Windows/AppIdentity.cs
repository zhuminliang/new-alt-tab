using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using NewAltTab.Native;

namespace NewAltTab.Windows;

internal static class AppIdentity
{
    internal static (string Key, string? Executable) Resolve(nint hwnd, uint processId)
    {
        var id = WindowAppId(hwnd);
        var (processAppId, executable) = ReadProcess(processId);
        if (Path.GetFileName(executable) is { } file &&
            file.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            var hostedProcess = FindHostedProcess(hwnd, processId);
            (processAppId, executable) = hostedProcess == 0 ? (null, null) : ReadProcess(hostedProcess);
        }

        id ??= processAppId;
        if (!string.IsNullOrEmpty(id))
            return ($"app:{id}", executable);
        if (executable is not null && !IsSharedHost(Path.GetFileName(executable)))
            return ($"exe:{executable}", executable);
        return ($"window:{processId}:{hwnd}", executable);
    }

    private static bool IsSharedHost(string file) => file.ToLowerInvariant() is
        "applicationframehost.exe" or "wwahost.exe" or "dllhost.exe" or "rundll32.exe" or "runtimebroker.exe";

    private static uint FindHostedProcess(nint frame, uint frameProcess)
    {
        uint hostedProcess = 0;
        Win32.EnumChildWindows(frame, (child, _) =>
        {
            Win32.GetWindowThreadProcessId(child, out var childProcess);
            if (childProcess == frameProcess || Win32.WindowClass(child) != "Windows.UI.Core.CoreWindow")
                return true;
            hostedProcess = childProcess;
            return false;
        }, 0);
        return hostedProcess;
    }

    private static (string? Id, string? Executable) ReadProcess(uint processId)
    {
        var process = Win32.OpenProcess(0x1000, false, processId);
        if (process == 0)
            return (null, null);
        try
        {
            var id = new StringBuilder(130);
            var idLength = (uint)id.Capacity;
            var name = new StringBuilder(32768);
            var nameLength = name.Capacity;
            return (
                Win32.GetApplicationUserModelId(process, ref idLength, id) == 0 ? id.ToString() : null,
                Win32.QueryFullProcessImageName(process, 0, name, ref nameLength) ? name.ToString() : null);
        }
        finally
        {
            Win32.CloseHandle(process);
        }
    }

    private static string? WindowAppId(nint hwnd)
    {
        var iid = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(hwnd, in iid, out var store) < 0)
            return null;
        try
        {
            var key = new PropertyKey(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
            if (store.GetValue(in key, out var value) < 0)
                return null;
            try
            {
                return value.Type == 31 ? Marshal.PtrToStringUni(value.Text) : null;
            }
            finally
            {
                PropVariantClear(ref value);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly record struct PropertyKey(Guid Format, uint Id);

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public nint Text;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(in PropertyKey key, out PropVariant value);
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetPropertyStoreForWindow(nint hwnd, in Guid iid, out IPropertyStore store);
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int PropVariantClear(ref PropVariant value);
}
