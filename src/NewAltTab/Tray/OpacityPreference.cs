using System;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace NewAltTab.Tray;

internal static class OpacityPreference
{
    private const string KeyPath = @"Software\NewAltTab";
    private const string ValueName = "Opacity";
    internal static ReadOnlySpan<int> Levels => [100, 80, 60, 40, 20];

    internal static int Load()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            if (key?.GetValue(ValueName) is int level && Levels.Contains(level))
                return level;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            // 无法读取本地设置时按默认档位启动。
        }
        return 100;
    }

    internal static void Save(int level)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
        key.SetValue(ValueName, level, RegistryValueKind.DWord);
    }
}
