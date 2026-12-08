using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using NewAltTab.Native;

namespace NewAltTab.Windows;

internal sealed class WindowCatalog : IDisposable
{
    private const uint ForegroundEvent = 3;
    private const uint DestroyEvent = 0x8001;
    private const uint HideEvent = 0x8003;
    private readonly IVirtualDesktopManager desktops = (IVirtualDesktopManager)new VirtualDesktopManager();
    private readonly Win32.WinEventProc events;
    private readonly nint foregroundHook;
    private readonly nint destroyHook;
    private readonly Dictionary<nint, WindowRef> known = [];
    private readonly Dictionary<nint, long> activity = [];
    private long generation;
    private long sequence;

    internal event Action? WindowsChanged;
    internal event Action? ForegroundChanged;

    internal WindowCatalog()
    {
        events = OnWindowEvent;
        foregroundHook = Win32.SetWinEventHook(ForegroundEvent, ForegroundEvent, 0, events, 0, 0, 2);
        destroyHook = Win32.SetWinEventHook(DestroyEvent, HideEvent, 0, events, 0, 0, 2);
    }

    internal WindowSnapshot Capture()
    {
        var foreground = Win32.GetForegroundWindow();
        var windows = new List<WindowRef>();
        Win32.EnumWindows((hwnd, _) =>
        {
            if (GetCandidate(hwnd) is { } window)
                windows.Add(window);
            return true;
        }, 0);

        var currentHandle = windows.Any(window => window.Handle == foreground)
            ? foreground : Win32.GetAncestor(foreground, 3);
        var current = windows.Find(window => window.Handle == currentHandle);
        if (current is not null)
            activity[current.Handle] = ++sequence;

        return new WindowSnapshot(foreground, current,
            windows.OrderByDescending(window => activity.GetValueOrDefault(window.Handle)).ToArray());
    }

    internal bool IsCurrent(WindowRef window) =>
        IsAvailable(window) &&
        StringComparer.OrdinalIgnoreCase.Equals(window.Identity,
            AppIdentity.Resolve(window.Handle, window.ProcessId).Key);

    internal bool IsAvailable(WindowRef window) =>
        known.TryGetValue(window.Handle, out var live) && live.Generation == window.Generation &&
        Win32.GetWindowThreadProcessId(window.Handle, out var processId) != 0 && processId == window.ProcessId &&
        IsEligible(window.Handle);

    private WindowRef? GetCandidate(nint hwnd)
    {
        if (!IsEligible(hwnd))
            return null;
        var title = new StringBuilder(Win32.GetWindowTextLength(hwnd) + 1);
        if (Win32.GetWindowText(hwnd, title, title.Capacity) == 0)
            return null;

        Win32.GetWindowThreadProcessId(hwnd, out var processId);
        if (processId == 0 || processId == Environment.ProcessId)
            return null;

        var (identity, executable) = AppIdentity.Resolve(hwnd, processId);
        var sameWindow = known.TryGetValue(hwnd, out var existing) && existing.ProcessId == processId &&
            StringComparer.OrdinalIgnoreCase.Equals(existing.Identity, identity);
        if (!sameWindow && existing is not null)
            activity.Remove(hwnd);
        var window = new WindowRef(hwnd, processId, identity, title.ToString(), executable,
            sameWindow ? existing!.Generation : ++generation);
        known[hwnd] = window;
        return window;
    }

    private bool IsEligible(nint hwnd)
    {
        if (!Win32.IsWindowVisible(hwnd) || hwnd == Win32.GetDesktopWindow() || hwnd == Win32.GetShellWindow())
            return false;
        var style = (long)Win32.GetWindowLongPtr(hwnd, -20);
        var forceApp = (style & 0x40000) != 0;
        if (!forceApp && ((style & 0x08000080) != 0 || Win32.GetWindow(hwnd, 4) != 0))
            return false;
        if (Win32.WindowClass(hwnd) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW")
            return false;
        if (Win32.DwmGetWindowAttribute(hwnd, 14, out var cloaked, sizeof(int)) >= 0 && cloaked != 0)
            return false;

        return desktops.IsWindowOnCurrentVirtualDesktop(hwnd, out var isCurrent) < 0 || isCurrent;
    }

    private void OnWindowEvent(nint hook, uint kind, nint hwnd, int objectId, int childId, uint thread, uint time)
    {
        if (hwnd == 0 || objectId != 0 || childId != 0)
            return;
        if (kind == ForegroundEvent)
        {
            if (!known.ContainsKey(hwnd) && !IsEligible(hwnd))
                hwnd = Win32.GetAncestor(hwnd, 3);
            if (hwnd != 0)
                activity[hwnd] = ++sequence;
            ForegroundChanged?.Invoke();
        }
        else if (kind == DestroyEvent)
        {
            activity.Remove(hwnd);
            if (known.Remove(hwnd))
                WindowsChanged?.Invoke();
        }
        else if (kind == HideEvent && known.ContainsKey(hwnd))
            WindowsChanged?.Invoke();
    }

    public void Dispose()
    {
        Win32.UnhookWinEvent(foregroundHook);
        Win32.UnhookWinEvent(destroyHook);
        Marshal.ReleaseComObject(desktops);
    }

    [ComImport, Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A")]
    private class VirtualDesktopManager { }

    [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(nint hwnd, [MarshalAs(UnmanagedType.Bool)] out bool current);
    }
}
