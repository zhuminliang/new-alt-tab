using System;
using System.Collections.Generic;
using Microsoft.UI.Dispatching;
using NewAltTab.Native;
using NewAltTab.Overlay;
using NewAltTab.Windows;

namespace NewAltTab.Switching;

internal sealed class SwitchCoordinator : IDisposable
{
    private readonly WindowCatalog catalog;
    private readonly SwitchOverlay overlay;
    private readonly DispatcherQueueTimer activationCheck;
    private readonly Action<string> showMessage;
    private readonly Queue<SwitchInput> inputs = new();
    private SwitchSession? session;
    private WindowRef? activationTarget;
    private nint originalForeground;
    private bool started;
    private volatile bool active;

    internal SwitchCoordinator(WindowCatalog catalog, SwitchOverlay overlay, Action<string> showMessage)
    {
        this.catalog = catalog;
        this.overlay = overlay;
        this.showMessage = showMessage;
        catalog.WindowsChanged += UpdateWindows;
        catalog.ForegroundChanged += DrainInputs;
        overlay.ForegroundActivated += DrainInputs;
        overlay.OptionClicked += CommitSelection;
        overlay.OptionSelected += SelectOption;
        activationCheck = overlay.DispatcherQueue.CreateTimer();
        activationCheck.Interval = TimeSpan.FromMilliseconds(180);
        activationCheck.IsRepeating = false;
        activationCheck.Tick += (_, _) => FinishActivation();
    }

    internal bool IsActive => active && session is not null;

    internal void Handle(SwitchInput input)
    {
        inputs.Enqueue(input);
        DrainInputs();
    }

    internal void Scroll(int delta)
    {
        if (delta == 0 || session is not { Selected: not null } current || !overlay.IsVisible)
            return;
        current.Move(delta > 0);
        overlay.UpdateSession(current);
    }

    private void DrainInputs()
    {
        while (true)
        {
            if (activationTarget is { } target)
            {
                if (!IsForeground(target))
                    return;
                activationTarget = null;
                activationCheck.Stop();
                CloseSession();
            }
            // Native foreground activation may finish after ShowWindow returns.
            if (session is not null && overlay.IsVisible && !overlay.IsActive)
                return;
            if (!inputs.TryDequeue(out var input))
                return;
            Process(input);
        }
    }

    private void Process(SwitchInput input)
    {
        switch (input.Kind)
        {
            case SwitchInputKind.Trigger:
                Trigger(input);
                break;
            case SwitchInputKind.Move:
                Move(input);
                break;
            case SwitchInputKind.MoveVertical:
                if (session is { Selected: not null } current && overlay.IsVisible &&
                    overlay.FindVerticalOption(current.SelectedIndex, input.Reverse) is { } index)
                    SelectOption(index);
                break;
            case SwitchInputKind.Cancel:
                ReturnToOrigin();
                break;
            case SwitchInputKind.End:
                if (session is not null)
                    CommitCurrent();
                else if (activationTarget is null)
                    CloseSession();
                break;
        }
    }

    private void Move(SwitchInput input)
    {
        if (session is not { Selected: not null } current)
            return;

        current.Move(input.Reverse);
        if (overlay.IsVisible)
            overlay.UpdateSession(current);
    }

    private void Trigger(SwitchInput input)
    {
        if (started)
        {
            if (session?.Selected is null)
                return;
            session.Cycle(input.Reverse);
            if (overlay.IsVisible)
                overlay.UpdateSession(session);
            return;
        }

        started = true;
        var snapshot = catalog.Capture();
        originalForeground = snapshot.ForegroundHandle;
        session = SwitchSession.Start(input.Mode, snapshot, input.Reverse);
        if (session is { } opened)
        {
            active = true;
            overlay.ShowSession(opened, originalForeground);
        }
    }

    private void SelectOption(int index)
    {
        if (session is not { } current || !current.Select(index))
            return;

        if (overlay.IsVisible)
            overlay.UpdateSession(current);
    }

    private void CommitSelection(int index)
    {
        if (session is null)
            return;
        SelectOption(index);
        CommitCurrent();
    }

    private void CommitCurrent()
    {
        var target = session?.ResolveCommit(catalog.IsCurrent);
        if (target is null)
        {
            ReturnToOrigin();
            return;
        }

        session = null;
        WindowActivation.Activate(target.Handle);
        activationTarget = target;
        activationCheck.Start();
    }

    private void UpdateWindows()
    {
        if (session is not { } current || !current.RemoveUnavailable(catalog.IsAvailable) || !overlay.IsVisible)
            return;
        if (current.Selected is null)
        {
            RestoreOrigin();
            overlay.HideSession();
        }
        else
            overlay.UpdateSession(current, rebuild: true);
    }

    private void CloseSession()
    {
        started = false;
        session = null;
        active = false;
        if (overlay.IsVisible)
            overlay.HideSession();
    }

    private void ReturnToOrigin()
    {
        RestoreOrigin();
        CloseSession();
    }

    private void RestoreOrigin()
    {
        if (overlay.IsActive && Win32.IsWindow(originalForeground))
            Win32.SetForegroundWindow(originalForeground);
    }

    private void FinishActivation()
    {
        activationCheck.Stop();
        var target = activationTarget!;
        activationTarget = null;
        if (IsForeground(target))
            CloseSession();
        else
        {
            ReturnToOrigin();
            if (catalog.IsAvailable(target))
                showMessage("Windows 未能切换到所选窗口。");
        }
        DrainInputs();
    }

    private static bool IsForeground(WindowRef target)
    {
        var actual = Win32.GetForegroundWindow();
        return actual == target.Handle || Win32.GetAncestor(actual, 3) == target.Handle;
    }

    public void Dispose()
    {
        activationCheck.Stop();
        catalog.WindowsChanged -= UpdateWindows;
        catalog.ForegroundChanged -= DrainInputs;
        overlay.ForegroundActivated -= DrainInputs;
        overlay.OptionClicked -= CommitSelection;
        overlay.OptionSelected -= SelectOption;
    }
}
