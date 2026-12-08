using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

namespace NewAltTab.Native;

internal sealed class MouseHook : IDisposable
{
    private const int Wheel = 0x020a;

    private readonly HookProc callback;
    private readonly ManualResetEventSlim ready = new();
    private Func<bool> isActive = null!;
    private Action<int> onWheel = null!;
    private Thread? thread;
    private uint threadId;
    private int startupError;
    private nint hook;

    internal MouseHook() => callback = OnMouse;

    internal void Start(Func<bool> isActive, Action<int> onWheel)
    {
        this.isActive = isActive;
        this.onWheel = onWheel;
        thread = new Thread(Run) { IsBackground = true, Name = "Mouse hook" };
        thread.Start();
        ready.Wait();
        if (startupError != 0)
            throw new Win32Exception(startupError);
    }

    private void Run()
    {
        threadId = Win32.GetCurrentThreadId();
        PeekMessage(out _, 0, 0, 0, 0);
        hook = SetWindowsHookEx(14, callback, GetModuleHandle(null), 0);
        if (hook == 0)
            startupError = Marshal.GetLastWin32Error();
        ready.Set();
        if (hook == 0)
            return;

        while (GetMessage(out var message, 0, 0, 0) > 0)
            DispatchMessage(in message);
        UnhookWindowsHookEx(hook);
        hook = 0;
    }

    private nint OnMouse(int code, nint message, nint data)
    {
        if (code < 0 || (int)message != Wheel || !isActive())
            return CallNextHookEx(hook, code, message, data);

        var info = Marshal.PtrToStructure<MouseHookStruct>(data);
        var delta = (short)((info.MouseData >> 16) & 0xffff);
        if (delta != 0)
            onWheel(delta);
        return 1;
    }

    public void Dispose()
    {
        if (hook != 0)
            PostThreadMessage(threadId, 0x12, 0, 0);
        thread?.Join();
        ready.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseHookStruct
    {
        public Win32.Point Point;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public Win32.Point Position;
        public uint Private;
    }

    private delegate nint HookProc(int code, nint message, nint data);

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int type, HookProc callback, nint module, uint thread);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll", EntryPoint = "PeekMessageW")]
    private static extern bool PeekMessage(out Message message, nint hwnd, uint first, uint last, uint remove);
    [DllImport("user32.dll", EntryPoint = "GetMessageW")]
    private static extern int GetMessage(out Message message, nint hwnd, uint first, uint last);
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static extern nint DispatchMessage(in Message message);
    [DllImport("user32.dll", EntryPoint = "PostThreadMessageW")]
    private static extern bool PostThreadMessage(uint thread, uint message, nuint wParam, nint lParam);
}
