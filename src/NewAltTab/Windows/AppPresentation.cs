using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NewAltTab.Windows;

internal sealed class AppPresentation
{
    private readonly Dictionary<string, (string Name, BitmapSource Icon)> cache = new(StringComparer.OrdinalIgnoreCase);

    internal (string Name, BitmapSource Icon) Get(WindowRef window)
    {
        if (cache.TryGetValue(window.Identity, out var presentation))
            return presentation;
        var isAppId = window.Identity.StartsWith("app:", StringComparison.Ordinal);
        var registered = isAppId ? RegisteredApp(window.Identity[4..]) : null;
        var executable = window.Executable;
        var name = registered?.Name ?? (isAppId || executable is null ? window.Title : ProgramName(executable));
        var icon = isAppId
            ? registered?.Icon ?? WindowIcon(window.Handle) ?? ProgramIcon(executable)
            : ProgramIcon(executable) ?? WindowIcon(window.Handle);
        presentation = (name, icon ??
            Bitmap(System.Drawing.SystemIcons.Application.Handle));
        cache[window.Identity] = presentation;
        return presentation;
    }

    private static (string Name, BitmapSource? Icon)? RegisteredApp(string appId)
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

    private static BitmapSource? ProgramIcon(string? executable)
    {
        if (executable is null ||
            SHGetFileInfo(executable, 0, out var info, (uint)Marshal.SizeOf<ShellFileInfo>(), 0x4000) == 0)
            return null;
        return ShellIcon(info.Index);
    }

    private static BitmapSource? ShellIcon(int index)
    {
        var jumbo = ImageListIcon(index, 4);
        if (jumbo is not null && HasLowerRightContent(jumbo))
            return jumbo;
        return ImageListIcon(index, 2) ?? jumbo;
    }

    private static BitmapSource? ImageListIcon(int index, int size)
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

    private static bool HasLowerRightContent(BitmapSource icon)
    {
        var pixels = new FormatConvertedBitmap(icon, PixelFormats.Bgra32, null, 0);
        var x = pixels.PixelWidth / 2;
        var y = pixels.PixelHeight / 2;
        var width = pixels.PixelWidth - x;
        var height = pixels.PixelHeight - y;
        var data = new byte[width * height * 4];
        pixels.CopyPixels(new Int32Rect(x, y, width, height), data, width * 4, 0);
        for (var alpha = 3; alpha < data.Length; alpha += 4)
        {
            if (data[alpha] != 0)
                return true;
        }
        return false;
    }

    private static BitmapSource? UseShellIcon(nint icon)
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

    private static BitmapSource? WindowIcon(nint hwnd)
    {
        SendMessageTimeout(hwnd, 0x7f, 1, 0, 2, 30, out var icon);
        if (icon == 0)
            SendMessageTimeout(hwnd, 0x7f, 2, 0, 2, 30, out icon);
        return icon == 0 ? null : Bitmap(icon);
    }

    private static BitmapSource Bitmap(nint icon)
    {
        var result = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        result.Freeze();
        return result;
    }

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
