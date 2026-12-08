using System.Runtime.InteropServices;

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

        // Like AltTaber: an empty keyboard input grants foreground permission
        // without changing Alt or delivering a real shortcut to the current app.
        SendInput(1, [new Input { Type = 1 }], Marshal.SizeOf<Input>());
        Win32.SetForegroundWindow(hwnd);
    }

    [StructLayout(LayoutKind.Sequential, Size = 40)]
    private struct Input
    {
        public uint Type;
    }

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, Input[] inputs, int size);
}
