using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Streams;
using WinRT;
using Microsoft.UI.Xaml.Media.Imaging;

namespace NewAltTab.Windows;

internal sealed class AppPresentation
{
    private readonly Dictionary<string, (string Name, ImageSource Icon)> cache = new(StringComparer.OrdinalIgnoreCase);

    internal (string Name, ImageSource Icon) Get(WindowRef window)
    {
        if (cache.TryGetValue(window.Identity, out var presentation))
            return presentation;
        var isAppId = window.Identity.StartsWith("app:", StringComparison.Ordinal);
        var registered = isAppId ? RegisteredApp(window.Identity[4..]) : null;
        var executable = window.Executable;
        // 便携版应用可能有 AUMID，却没有在 AppsFolder 注册。此时仍可从可执行文件取应用名。
        var name = registered?.Name;
        if (string.IsNullOrWhiteSpace(name))
            name = executable is null ? "未知应用" : ProgramName(executable);
        var icon = isAppId
            ? registered?.Icon ?? WindowIcon(window.Handle) ?? ProgramIcon(executable)
            : ProgramIcon(executable) ?? WindowIcon(window.Handle);
        presentation = (name, icon ??
            Bitmap(LoadIcon(0, (nint)32512)));
        cache[window.Identity] = presentation;
        return presentation;
    }

    private static (string Name, ImageSource? Icon)? RegisteredApp(string appId)
    {
        if (SHParseDisplayName($@"shell:AppsFolder\{appId}", 0, out var item, 0, out _) < 0)
            return null;
        try
        {
            return SHGetItemInfo(item, 0, out var info, (uint)Marshal.SizeOf<ShellFileInfo>(), 0x4208) == 0
                ? null : (info.DisplayName, ShellIcon(info.Index));
        }
        finally
        {
            Marshal.FreeCoTaskMem(item);
        }
    }

    private static string ProgramName(string executable)
    {
        try
        {
            var description = FileVersionInfo.GetVersionInfo(executable).FileDescription;
            if (!string.IsNullOrWhiteSpace(description))
                return description;
        }
        catch (FileNotFoundException)
        {
            // The executable may have moved since the process was started.
        }
        return Path.GetFileNameWithoutExtension(executable);
    }

    private static ImageSource? ProgramIcon(string? executable)
    {
        if (executable is null ||
            SHGetFileInfo(executable, 0, out var info, (uint)Marshal.SizeOf<ShellFileInfo>(), 0x4000) == 0)
            return null;
        return ShellIcon(info.Index);
    }

    private static ImageSource? ShellIcon(int index)
    {
        var jumbo = ImageListIcon(index, 4);
        if (jumbo is not null && HasLowerRightContent(jumbo))
            return jumbo;
        return ImageListIcon(index, 2) ?? jumbo;
    }

    private static ImageSource? ImageListIcon(int index, int size)
    {
        var iid = typeof(IImageList).GUID;
        if (SHGetImageList(size, in iid, out var images) < 0)
            return null;
        try
        {
            return images.GetIcon(index, 1, out var icon) < 0 ? null : UseShellIcon(icon);
        }
        finally
        {
            Marshal.ReleaseComObject(images);
        }
    }

    private static bool HasLowerRightContent(ImageSource icon)
    {
        if (icon is not WriteableBitmap pixels)
            return true;
        var x = pixels.PixelWidth / 2;
        var y = pixels.PixelHeight / 2;
        var data = new byte[pixels.PixelWidth * pixels.PixelHeight * 4];
        pixels.PixelBuffer.As<IBufferByteAccess>().Buffer(out var bytes);
        Marshal.Copy(bytes, data, 0, data.Length);
        for (var alpha = (y * pixels.PixelWidth + x) * 4 + 3; alpha < data.Length; alpha += 4)
        {
            if ((alpha / 4) % pixels.PixelWidth >= x && data[alpha] != 0)
                return true;
        }
        return false;
    }

    private static ImageSource? UseShellIcon(nint icon)
    {
        if (icon == 0)
            return null;
        try
        {
            return Bitmap(icon);
        }
        finally
        {
            DestroyIcon(icon);
        }
    }

    private static ImageSource? WindowIcon(nint hwnd)
    {
        SendMessageTimeout(hwnd, 0x7f, 1, 0, 2, 30, out var icon);
        if (icon == 0)
            SendMessageTimeout(hwnd, 0x7f, 2, 0, 2, 30, out icon);
        return icon == 0 ? null : Bitmap(icon);
    }

    private static ImageSource Bitmap(nint icon)
    {
        GetIconInfo(icon, out var info);
        try
        {
            GetObject(info.Color, Marshal.SizeOf<NativeBitmap>(), out var bitmap);
            var width = bitmap.Width;
            var height = Math.Abs(bitmap.Height);
            var dc = CreateCompatibleDC(0);
            var header = new BitmapInfo
            {
                Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32
            };
            var dib = CreateDIBSection(dc, ref header, 0, out var bits, 0, 0);
            var previous = SelectObject(dc, dib);
            try
            {
                DrawIconEx(dc, 0, 0, icon, width, height, 0, 0, 3);
                var data = new byte[width * height * 4];
                Marshal.Copy(bits, data, 0, data.Length);
                var result = new WriteableBitmap(width, height);
                result.PixelBuffer.As<IBufferByteAccess>().Buffer(out var target);
                Marshal.Copy(data, 0, target, data.Length);
                result.Invalidate();
                return result;
            }
            finally
            {
                SelectObject(dc, previous);
                DeleteObject(dib);
                DeleteDC(dc);
            }
        }
        finally
        {
            DeleteObject(info.Color);
            DeleteObject(info.Mask);
        }
    }

    [ComImport, Guid("905A0FEF-BC53-11DF-8C49-001E4FC686DA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IBufferByteAccess
    {
        void Buffer(out nint data);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public int IsIcon;
        public uint X, Y;
        public nint Mask, Color;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBitmap
    {
        public int Type, Width, Height, WidthBytes;
        public ushort Planes, BitsPixel;
        public nint Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPels, YPels;
        public uint Used, Important;
    }

    [DllImport("user32.dll")] private static extern bool GetIconInfo(nint icon, out IconInfo info);
    [DllImport("user32.dll", EntryPoint = "LoadIconW")] private static extern nint LoadIcon(nint instance, nint name);
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")] private static extern int GetObject(nint value, int size, out NativeBitmap bitmap);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint value);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint value);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, uint step, nint brush, uint flags);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public nint Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IImageList
    {
        // Slots before GetIcon in the native IImageList interface.
        void Add();
        void ReplaceIcon();
        void SetOverlayImage();
        void Replace();
        void AddMasked();
        void Draw();
        void Remove();
        [PreserveSig] int GetIcon(int index, uint flags, out nint icon);
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetImageList(int size, in Guid iid, out IImageList images);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SHGetFileInfo(
        string path, uint attributes, out ShellFileInfo info, uint size, uint flags);
    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint SHGetItemInfo(
        nint item, uint attributes, out ShellFileInfo info, uint size, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(
        string name, nint bindingContext, out nint item, uint requestedAttributes, out uint attributes);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeout(
        nint hwnd, uint message, nint wParam, nint lParam, uint flags, uint timeout, out nint result);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
}
