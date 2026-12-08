using System;
using System.Runtime.InteropServices;

namespace NewAltTab.Native;

internal sealed class DwmThumbnails : IDisposable
{
    private readonly nint handle;
    private Properties? previous;

    private DwmThumbnails(nint handle) => this.handle = handle;

    internal static DwmThumbnails? TryRegister(nint destination, nint source) =>
        DwmRegisterThumbnail(destination, source, out var handle) == 0 ? new DwmThumbnails(handle) : null;

    internal bool Draw(Win32.Rect bounds, Win32.Rect viewport)
    {
        if (!TryGetSize(out var size))
            return false;
        var scale = Math.Min((double)bounds.Width / size.X, (double)bounds.Height / size.Y);
        var width = Math.Max(1, (int)Math.Round(size.X * scale));
        var height = Math.Max(1, (int)Math.Round(size.Y * scale));
        var x = bounds.Left + (bounds.Width - width) / 2;
        var y = bounds.Top + (bounds.Height - height) / 2;
        var clipped = new Win32.Rect(Math.Max(x, viewport.Left), Math.Max(y, viewport.Top),
            Math.Min(x + width, viewport.Right), Math.Min(y + height, viewport.Bottom));
        if (clipped.Width <= 0 || clipped.Height <= 0)
            return false;

        var source = new Win32.Rect(
            (clipped.Left - x) * size.X / width, (clipped.Top - y) * size.Y / height,
            (clipped.Right - x) * size.X / width, (clipped.Bottom - y) * size.Y / height);
        var properties = new Properties(0x0f, clipped, source, 255, true, false);
        if (properties == previous)
            return true;
        if (DwmUpdateThumbnailProperties(handle, in properties) != 0)
            return false;
        previous = properties;
        return true;
    }

    internal bool TryGetSize(out Win32.Point size) =>
        DwmQueryThumbnailSourceSize(handle, out size) == 0 && size.X > 0 && size.Y > 0;

    public void Dispose() => DwmUnregisterThumbnail(handle);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Properties(uint Flags, Win32.Rect Destination, Win32.Rect Source,
        byte Opacity, [field: MarshalAs(UnmanagedType.Bool)] bool Visible,
        [field: MarshalAs(UnmanagedType.Bool)] bool SourceClientOnly);

    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(nint destination, nint source, out nint handle);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(nint handle);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(nint handle, out Win32.Point size);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(nint handle, in Properties properties);
}
