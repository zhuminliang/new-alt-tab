using System;
using System.Runtime.InteropServices;

namespace NewAltTab.Native;

internal sealed class DwmThumbnails : IDisposable
{
    private const uint DestinationRectangle = 0x01;
    private const uint SourceRectangle = 0x02;
    private const uint Opacity = 0x04;
    private const uint Visible = 0x08;
    private const uint SourceClientAreaOnly = 0x10;
    private const uint FullWindowFlags = DestinationRectangle | Opacity | Visible | SourceClientAreaOnly;

    private readonly nint destination;
    private readonly nint source;
    private nint handle;
    private Properties? previous;

    private DwmThumbnails(nint destination, nint source, nint handle)
    {
        this.destination = destination;
        this.source = source;
        this.handle = handle;
    }

    internal static DwmThumbnails? TryRegister(nint destination, nint source) =>
        DwmRegisterThumbnail(destination, source, out var handle) == 0
            ? new DwmThumbnails(destination, source, handle) : null;

    internal bool Draw(Win32.Rect bounds, Win32.Rect viewport)
    {
        if (!TryGetSize(out var size))
            return false;
        var scale = Math.Min((double)bounds.Width / size.X, (double)bounds.Height / size.Y);
        var width = Math.Max(1, (int)Math.Round(size.X * scale));
        var height = Math.Max(1, (int)Math.Round(size.Y * scale));
        var x = bounds.Left + (bounds.Width - width) / 2;
        var y = bounds.Top + (bounds.Height - height) / 2;
        var fitted = new Win32.Rect(x, y, x + width, y + height);
        var clipped = new Win32.Rect(Math.Max(x, viewport.Left), Math.Max(y, viewport.Top),
            Math.Min(x + width, viewport.Right), Math.Min(y + height, viewport.Bottom));
        if (clipped.Width <= 0 || clipped.Height <= 0)
            return false;

        // 完整可见时让 DWM 自行选取整窗范围。用查询到的尺寸从 (0, 0) 指定源矩形，
        // 只有视口遮住预览时才指定裁切。
        var needsCrop = clipped != fitted;
        var sourceRect = needsCrop
            ? new Win32.Rect(
                (clipped.Left - x) * size.X / width, (clipped.Top - y) * size.Y / height,
                (clipped.Right - x) * size.X / width, (clipped.Bottom - y) * size.Y / height)
            : default;
        var flags = needsCrop ? FullWindowFlags | SourceRectangle : FullWindowFlags;
        var properties = new Properties(flags, clipped, sourceRect, 255, true, false);
        if (properties == previous)
            return true;

        // DWM 会保留已有句柄上的源裁切，省略 SourceRectangle 标志也不会清除。
        // 滚回完整可见时重新注册，恢复 DWM 的整窗取样范围。
        var nextHandle = handle;
        if (!needsCrop && previous is { } last && (last.Flags & SourceRectangle) != 0 &&
            DwmRegisterThumbnail(destination, source, out nextHandle) != 0)
            return false;
        if (DwmUpdateThumbnailProperties(nextHandle, in properties) != 0)
        {
            if (nextHandle != handle)
                DwmUnregisterThumbnail(nextHandle);
            return false;
        }
        if (nextHandle != handle)
        {
            DwmUnregisterThumbnail(handle);
            handle = nextHandle;
        }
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
