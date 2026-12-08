namespace NewAltTab.Native;

internal static class WindowActivation
{
    internal static void Activate(nint hwnd)
    {
        if (Win32.IsIconic(hwnd))
            Win32.ShowWindowAsync(hwnd, 9);

        var popup = Win32.GetLastActivePopup(hwnd);
        if (popup != hwnd && Win32.IsWindowVisible(popup) && Win32.IsWindowEnabled(popup))
            hwnd = popup;

        if (Win32.SetForegroundWindow(hwnd))
            return;

        // Share the foreground input queue for this activation only.
        var foregroundThread = Win32.GetWindowThreadProcessId(Win32.GetForegroundWindow(), out _);
        var callingThread = Win32.GetCurrentThreadId();
        if (foregroundThread == 0 || foregroundThread == callingThread ||
            !Win32.AttachThreadInput(callingThread, foregroundThread, true))
            return;
        try
        {
            Win32.SetForegroundWindow(hwnd);
        }
        finally
        {
            Win32.AttachThreadInput(callingThread, foregroundThread, false);
        }
    }
}
