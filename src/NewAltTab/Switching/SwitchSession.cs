using System;
using System.Collections.Generic;
using System.Linq;
using NewAltTab.Windows;

namespace NewAltTab.Switching;

public enum SwitchMode { Apps, Windows }

public sealed class SwitchOption(IEnumerable<WindowRef> windows)
{
    internal List<WindowRef> Candidates { get; } = windows.ToList();
    public IReadOnlyList<WindowRef> Windows => Candidates;
}

public sealed class SwitchSession
{
    private readonly List<SwitchOption> options;
    private readonly WindowRef? origin;
    private int direction;

    private SwitchSession(SwitchMode mode, List<SwitchOption> options, WindowRef? origin, bool reverse)
    {
        Mode = mode;
        this.options = options;
        this.origin = origin;
        direction = reverse ? -1 : 1;
        var current = options.FindIndex(option => origin is not null && IsOrigin(option));
        SelectedIndex = current < 0 ? 0 : Offset(current);
    }

    public SwitchMode Mode { get; }
    public IReadOnlyList<SwitchOption> Options => options;
    public int SelectedIndex { get; private set; }
    public SwitchOption? Selected => options.Count == 0 ? null : options[SelectedIndex];

    public static SwitchSession? Start(SwitchMode mode, WindowSnapshot snapshot, bool reverse)
    {
        var origin = snapshot.ForegroundWindow;
        var options = mode == SwitchMode.Apps
            ? snapshot.Windows.GroupBy(window => window.Identity, StringComparer.OrdinalIgnoreCase)
                .Select(group => new SwitchOption(group)).ToList()
            : snapshot.Windows.Where(window => origin is not null && SameApp(window, origin))
                .Select(window => new SwitchOption([window])).ToList();
        return options.Count == 0 || (mode == SwitchMode.Apps && options.Count == 1 && origin is not null)
            ? null : new SwitchSession(mode, options, origin, reverse);
    }

    public void Cycle(bool reverse)
    {
        direction = reverse ? -1 : 1;
        if (options.Count > 0)
            SelectedIndex = Offset(SelectedIndex);
    }

    public void Move(bool reverse)
    {
        if (options.Count == 0)
            return;

        direction = reverse ? -1 : 1;
        SelectedIndex = Math.Clamp(SelectedIndex + direction, 0, options.Count - 1);
    }

    public bool Select(int index)
    {
        if (index < 0 || index >= options.Count)
            return false;

        if (index != SelectedIndex)
            direction = Math.Sign(index - SelectedIndex);
        SelectedIndex = index;
        return true;
    }

    public bool RemoveUnavailable(Func<WindowRef, bool> isCurrent)
    {
        if (options.Count == 0)
            return false;

        var changed = false;
        foreach (var option in options)
            changed |= option.Candidates.RemoveAll(window => !isCurrent(window)) > 0;
        if (!changed)
            return false;

        var index = SelectedIndex;
        for (var visited = 0; visited < options.Count && options[index].Windows.Count == 0; visited++)
            index = Offset(index);

        var next = options[index];
        options.RemoveAll(option => option.Windows.Count == 0);
        if (Mode == SwitchMode.Apps && options.Count == 1 && IsOrigin(options[0]))
            options.Clear();
        SelectedIndex = options.Count == 0 ? 0 : options.IndexOf(next);
        return true;
    }

    public void Cancel()
    {
        options.Clear();
        SelectedIndex = 0;
    }

    public WindowRef? ResolveCommit(Func<WindowRef, bool> isCurrent) =>
        Selected?.Windows.FirstOrDefault(isCurrent);

    private int Offset(int index) => (index + direction + options.Count) % options.Count;

    private bool IsOrigin(SwitchOption option) => origin is not null && (Mode == SwitchMode.Apps
        ? SameApp(option.Windows[0], origin)
        : option.Windows[0].Handle == origin.Handle);

    private static bool SameApp(WindowRef left, WindowRef right) =>
        StringComparer.OrdinalIgnoreCase.Equals(left.Identity, right.Identity);
}
