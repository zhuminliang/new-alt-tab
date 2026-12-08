using System;
using System.ComponentModel;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using NewAltTab.Native;
using NewAltTab.Overlay;
using NewAltTab.Switching;
using NewAltTab.Tray;
using NewAltTab.Windows;

namespace NewAltTab;

public partial class App : Application
{
    private Mutex? instance;
    private KeyboardHook? keyboard;
    private MouseHook? mouse;
    private WindowCatalog? catalog;
    private SwitchCoordinator? switching;
    private TrayMenu? tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        instance = new Mutex(false, $@"Local\NewAltTab-{Environment.UserName}", out var first);
        if (!first)
        {
            Shutdown();
            return;
        }

        tray = new TrayMenu(() => Shutdown());
        catalog = new WindowCatalog();
        var overlay = new SwitchOverlay();
        overlay.WarmUp(catalog.Capture());
        switching = new SwitchCoordinator(catalog, overlay, tray.ShowMessage);
        keyboard = new KeyboardHook();
        try
        {
            keyboard.Start(input => Dispatcher.BeginInvoke(DispatcherPriority.Input,
                new Action(() => switching.Handle(input))));
        }
        catch (Win32Exception error)
        {
            MessageBox.Show($"无法启用切换快捷键。{error.Message}", "New Alt+Tab");
            Shutdown(1);
            return;
        }

        mouse = new MouseHook();
        try
        {
            mouse.Start(() => switching.IsActive, delta => Dispatcher.BeginInvoke(DispatcherPriority.Input,
                new Action(() => switching.Scroll(delta))));
        }
        catch (Win32Exception)
        {
            // 滚轮切换是附加能力，钩子失败不影响键盘切换。
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        mouse?.Dispose();
        keyboard?.Dispose();
        switching?.Dispose();
        catalog?.Dispose();
        tray?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
