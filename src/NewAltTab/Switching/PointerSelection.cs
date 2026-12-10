using NewAltTab.Native;

namespace NewAltTab.Switching;

internal struct PointerSelection(Win32.Point position)
{
    private Win32.Point previous = position;

    internal bool Moved(Win32.Point current)
    {
        if (previous == current)
            return false;

        previous = current;
        return true;
    }
}
