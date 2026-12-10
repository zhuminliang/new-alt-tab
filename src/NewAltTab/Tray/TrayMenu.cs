using System;
using System.IO;
using System.Runtime.InteropServices;
using NewAltTab.Native;
using NewAltTab.Overlay;

namespace NewAltTab.Tray;

internal sealed class TrayMenu : IDisposable
{
    private readonly nint hwnd;
    private readonly Action exit;
    private readonly SwitchOverlay overlay;
    private readonly Win32.WindowProc callback;
    private readonly uint taskbarCreated;
    private readonly nint previous;
    private NotifyData data;

    internal TrayMenu(nint hwnd, Action exit, SwitchOverlay overlay)
    {
        this.hwnd = hwnd;
        this.exit = exit;
        this.overlay = overlay;
        callback = WindowProc;
        previous = Win32.SetWindowLongPtr(hwnd, -4, Marshal.GetFunctionPointerForDelegate(callback));
        taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        var icon = LoadImage(0, Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"),
            1, GetSystemMetrics(49), GetSystemMetrics(50), 0x10);
        data = new NotifyData
        {
            Size = (uint)Marshal.SizeOf<NotifyData>(), Window = hwnd, Id = 1,
            Flags = 7, Callback = 0x8001, Icon = icon, Tip = "New Alt+Tab",
            Info = "", InfoTitle = ""
        };
        Shell_NotifyIcon(0, ref data);
    }

    private nint WindowProc(nint window, uint message, nint wParam, nint lParam)
    {
        if (message == taskbarCreated)
            Shell_NotifyIcon(0, ref data);
        if (message == 0x8001 && (int)lParam is 0x205 or 0x7b)
        {
            ShowMenu();
            return 0;
        }
        return CallWindowProc(previous, window, message, wParam, lParam);
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        var opacityMenu = CreatePopupMenu();
        try
        {
            bool? startupEnabled = null;
            try { startupEnabled = StartupRegistration.IsEnabled(); }
            catch (Exception error) when (StartupRegistration.IsRegistrationError(error))
            { ShowMessage("无法读取登录自启动设置。"); }
            AppendMenu(menu, startupEnabled switch { true => 8u, false => 0u, null => 1u }, 1, "登录时启动");
            foreach (var level in OpacityPreference.Levels)
                AppendMenu(opacityMenu, overlay.Opacity == level ? 8u : 0u, (nuint)level, $"{level}%");
            AppendMenu(menu, 0x10, (nuint)opacityMenu, "透明度");
            AppendMenu(menu, 0, 2, "退出");
            Win32.GetCursorPos(out var point);
            Win32.SetForegroundWindow(hwnd);
            var command = TrackPopupMenu(menu, 0x102, point.X, point.Y, 0, hwnd, 0);
            if (command == 1 && startupEnabled is { } enabled)
            {
                try { StartupRegistration.SetEnabled(!enabled); }
                catch (Exception error) when (StartupRegistration.IsRegistrationError(error))
                { ShowMessage("无法更新登录自启动设置。"); }
            }
            else if (OpacityPreference.Levels.Contains(command))
            {
                SetOpacity(command);
            }
            if (command == 2)
                exit();
        }
        finally { DestroyMenu(menu); }
    }

    /// <summary>透明度低于 100% 依赖系统的亚克力材质，系统没开「透明效果」时切了也没用，直接拦下。</summary>
    private void SetOpacity(int level)
    {
        if (level < 100 && !TransparencyEnabled())
        {
            Win32.MessageBox(hwnd, "需要先在 设置 > 个性化 > 颜色 里打开「透明效果」。",
                "New Alt+Tab", 0x40);
            return;
        }
        overlay.SetOpacity(level);
        try { OpacityPreference.Save(level); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { ShowMessage("透明度已应用，但无法保存到本地。"); }
    }

    private static bool TransparencyEnabled()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("EnableTransparency") is not 0;
    }

    internal void ShowMessage(string message)
    {
        data.Flags = 0x10;
        data.Info = message;
        data.InfoTitle = "New Alt+Tab";
        data.InfoFlags = 1;
        Shell_NotifyIcon(1, ref data);
        data.Flags = 7;
    }

    public void Dispose()
    {
        Shell_NotifyIcon(2, ref data);
        Win32.SetWindowLongPtr(hwnd, -4, previous);
        DestroyIcon(data.Icon);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Callback;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(uint action, ref NotifyData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string message);
    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")] private static extern nint CallWindowProc(nint proc, nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint LoadImage(nint instance, string name, uint type, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(nint menu, uint flags, nuint id, string text);
    [DllImport("user32.dll")] private static extern int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint owner, nint rect);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
}
