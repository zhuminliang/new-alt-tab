using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using NewAltTab.Switching;

namespace NewAltTab.Native;

internal enum SwitchInputKind { Trigger, Move, MoveVertical, Cancel, End }
internal readonly record struct SwitchInput(SwitchMode Mode, SwitchInputKind Kind, bool Reverse = false);

internal sealed class KeyboardHook : IDisposable
{
    private const int Tab = 0x09;
    private const int Backtick = 0xC0;
    private const int Escape = 0x1b;
    private const int LeftAlt = 0xa4;
    private const int RightAlt = 0xa5;
    private const int A = 0x41;
    private const int D = 0x44;
    private const int S = 0x53;
    private const int W = 0x57;

    private readonly HookProc callback;
    private readonly ManualResetEventSlim ready = new();
    private Action<SwitchInput> onInput = null!;
    private Thread? thread;
    private uint threadId;
    private int startupError;
    private nint hook;
    private bool leftAlt;
    private bool rightAlt;
    private bool physicalLeftAlt;
    private bool physicalRightAlt;
    private bool capturedTab;
    private bool capturedBacktick;
    private bool capturedEscape;
    private int capturedNavigation;
    private bool cancelled;
    private SwitchMode? mode;

    internal KeyboardHook() => callback = OnKey;

    internal void Start(Action<SwitchInput> onInput)
    {
        this.onInput = onInput;
        thread = new Thread(Run) { IsBackground = true, Name = "Keyboard hook" };
        thread.Start();
        ready.Wait();
        if (startupError != 0)
            throw new Win32Exception(startupError);
    }

    private void Run()
    {
        threadId = Win32.GetCurrentThreadId();
        PeekMessage(out _, 0, 0, 0, 0);
        hook = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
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

    private nint OnKey(int code, nint message, nint data)
    {
        if (code < 0)
            return CallNextHookEx(hook, code, message, data);

        var key = Marshal.ReadInt32(data);
        var flags = Marshal.ReadInt32(data, 8);
        var keyUp = (flags & 0x80) != 0;
        if (key is LeftAlt or RightAlt && !keyUp)
        {
            if (key == LeftAlt)
                physicalLeftAlt |= (flags & 0x10) == 0;
            else
                physicalRightAlt |= (flags & 0x10) == 0;
        }
        // Input utilities may release Alt synthetically before forwarding a mouse click.
        // Keep the physical hold active until its real release arrives.
        if (key is LeftAlt or RightAlt && keyUp && (flags & 0x10) != 0 && mode is not null &&
            (key == LeftAlt ? physicalLeftAlt : physicalRightAlt))
            return CallNextHookEx(hook, code, message, data);
        if (key is LeftAlt or RightAlt && keyUp)
        {
            if (key == LeftAlt)
                physicalLeftAlt = false;
            else
                physicalRightAlt = false;
        }
        return Handle(key, keyUp) ? 1 : CallNextHookEx(hook, code, message, data);
    }

    private bool Handle(int key, bool keyUp)
    {
        if (key is LeftAlt or RightAlt)
        {
            if (key == LeftAlt)
                leftAlt = !keyUp;
            else
                rightAlt = !keyUp;

            if (!leftAlt && !rightAlt && mode is { } active)
            {
                onInput(new SwitchInput(active, SwitchInputKind.End));
                mode = null;
                cancelled = false;
            }
            return false;
        }

        if (key is Tab or Backtick)
        {
            ref var captured = ref (key == Tab ? ref capturedTab : ref capturedBacktick);
            if (keyUp)
            {
                var handled = captured;
                captured = false;
                return handled;
            }

            if (!leftAlt && !rightAlt)
                return captured;
            // AltGr arrives as Ctrl+right Alt on layouts that use it.
            if (mode is null && (Win32.GetAsyncKeyState(0x11) & 0x8000) != 0)
                return captured;

            captured = true;
            var trigger = key == Tab ? SwitchMode.Apps : SwitchMode.Windows;
            mode ??= trigger;
            if (!cancelled && mode == trigger)
                onInput(new SwitchInput(trigger, SwitchInputKind.Trigger, (Win32.GetAsyncKeyState(0x10) & 0x8000) != 0));
            return true;
        }

        if (key is A or D or W or S)
        {
            var mask = 1 << (key - A);
            var captured = (capturedNavigation & mask) != 0;
            if (keyUp)
            {
                capturedNavigation &= ~mask;
                return captured;
            }

            var vertical = key is W or S;
            if (mode is not { } navigationMode || cancelled || (vertical && navigationMode != SwitchMode.Windows))
                return captured;

            capturedNavigation |= mask;
            onInput(new SwitchInput(navigationMode, vertical ? SwitchInputKind.MoveVertical : SwitchInputKind.Move,
                key is A or W));
            return true;
        }

        if (key != Escape)
            return false;
        if (keyUp)
        {
            var handled = capturedEscape;
            capturedEscape = false;
            return handled;
        }
        if (mode is not { } current)
            return capturedEscape;

        if (!cancelled)
            onInput(new SwitchInput(current, SwitchInputKind.Cancel));
        cancelled = true;
        capturedEscape = true;
        return true;
    }

    public void Dispose()
    {
        if (hook != 0)
            PostThreadMessage(threadId, 0x12, 0, 0);
        thread?.Join();
        ready.Dispose();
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
