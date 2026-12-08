using System;
using System.Drawing;
using System.IO;
using System.Security;
using System.Windows.Forms;

namespace NewAltTab.Tray;

internal sealed class TrayMenu : IDisposable
{
    private readonly ContextMenuStrip menu = new();
    private readonly NotifyIcon icon;
    private readonly Icon appIcon;

    internal TrayMenu(Action exit)
    {
        using var stream = typeof(TrayMenu).Assembly.GetManifestResourceStream("NewAltTab.Assets.AppIcon.ico")!;
        appIcon = new Icon(stream, SystemInformation.SmallIconSize);
        var startup = new ToolStripMenuItem("开机自启动");
        menu.Opening += (_, _) => startup.Checked = StartupRegistration.IsEnabled();
        startup.Click += (_, _) =>
        {
            try
            {
                StartupRegistration.SetEnabled(!startup.Checked);
            }
            catch (Exception error) when (error is UnauthorizedAccessException or IOException or SecurityException)
            {
                ShowMessage("无法更新开机自启动设置。");
            }
            startup.Checked = StartupRegistration.IsEnabled();
        };
        menu.Items.Add(startup);
        menu.Items.Add("退出", null, (_, _) => exit());
        icon = new NotifyIcon
        {
            Icon = appIcon,
            Text = "New Alt+Tab",
            ContextMenuStrip = menu,
            Visible = true
        };
    }

    internal void ShowMessage(string message) =>
        icon.ShowBalloonTip(2500, "New Alt+Tab", message, ToolTipIcon.Info);

    public void Dispose()
    {
        icon.Dispose();
        appIcon.Dispose();
        menu.Dispose();
    }
}
