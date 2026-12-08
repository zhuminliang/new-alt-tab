using System.Collections.Generic;

namespace NewAltTab.Windows;

public sealed record WindowRef(
    nint Handle, uint ProcessId, string Identity, string Title, string? Executable, long Generation = 0);

public sealed record WindowSnapshot(
    nint ForegroundHandle, WindowRef? ForegroundWindow, IReadOnlyList<WindowRef> Windows);
