using System;
using System.ComponentModel;
using System.Threading;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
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
    private SwitchOverlay? overlay;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        instance = new Mutex(false, $@"Local\NewAltTab-{Environment.UserName}", out var first);
        if (!first)
        {
            Exit();
            return;
        }

        overlay = new SwitchOverlay();
        overlay.SetOpacity(OpacityPreference.Load());
        tray = new TrayMenu(overlay.Handle, Shutdown, overlay);
        try { StartupRegistration.MigrateLegacy(); }
        catch (Exception error) when (StartupRegistration.IsRegistrationError(error))
        { tray.ShowMessage("无法迁移登录自启动设置。"); }
        catalog = new WindowCatalog();
        overlay.WarmUp(catalog.Capture());
        switching = new SwitchCoordinator(catalog, overlay, tray.ShowMessage);
        var queue = overlay.DispatcherQueue;
        keyboard = new KeyboardHook();
        try
        {
            keyboard.Start(input => queue.TryEnqueue(DispatcherQueuePriority.High,
                () => switching.Handle(input)));
            mouse = new MouseHook();
            mouse.Start(() => switching.IsActive, delta => queue.TryEnqueue(DispatcherQueuePriority.High,
                () => switching.Scroll(delta)));
        }
        catch (Win32Exception error)
        {
            Win32.MessageBox(0, error.Message, "New Alt+Tab", 0x10);
            Shutdown();
        }
    }

    private void Shutdown()
    {
        mouse?.Dispose();
        keyboard?.Dispose();
        switching?.Dispose();
        catalog?.Dispose();
        tray?.Dispose();
        overlay?.Close();
        instance?.Dispose();
        Exit();
    }
}
