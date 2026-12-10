using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace NewAltTab.Tray;

internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "NewAltTab";
    private const int FileNotFound = unchecked((int)0x80070002);

    internal static bool IsEnabled()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var name = TaskName(identity);
        return FindTask(OpenScheduler().GetFolder("\\"), name)?.Enabled == true;
    }

    internal static void SetEnabled(bool enabled)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var name = TaskName(identity);
        dynamic scheduler = OpenScheduler();
        dynamic folder = scheduler.GetFolder("\\");
        if (enabled)
        {
            const int interactiveToken = 3;
            const int createOrUpdate = 6;
            var user = identity.User!.Value;
            var executable = Environment.ProcessPath ?? throw new IOException("找不到程序路径。");
            var task = CreateDefinition(scheduler, user, executable);
            folder.RegisterTaskDefinition(name, task, createOrUpdate, user, null, interactiveToken, null);
            RemoveLegacy();
        }
        else
        {
            RemoveLegacy();
            if (FindTask(folder, name) is not null)
                folder.DeleteTask(name, 0);
        }
    }

    private static void RemoveLegacy()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    internal static void MigrateLegacy()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        if (key?.GetValue(ValueName) is string { Length: > 0 })
            SetEnabled(true);
    }

    internal static bool IsRegistrationError(Exception error) =>
        error is COMException or IOException or UnauthorizedAccessException or System.Security.SecurityException;

    private static string TaskName(WindowsIdentity identity) => $"NewAltTab-{identity.User!.Value}";

    private static dynamic OpenScheduler()
    {
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
        scheduler.Connect();
        return scheduler;
    }

    private static dynamic CreateDefinition(dynamic scheduler, string user, string executable)
    {
        dynamic task = scheduler.NewTask(0);
        task.Principal.UserId = user;
        task.Principal.LogonType = 3; // Interactive token
        task.Principal.RunLevel = 1; // Highest privileges
        task.Settings.DisallowStartIfOnBatteries = false;
        task.Settings.StopIfGoingOnBatteries = false;
        task.Settings.ExecutionTimeLimit = "PT0S";
        task.Settings.MultipleInstances = 2; // Ignore new instances
        task.Triggers.Create(9).UserId = user; // Logon
        dynamic action = task.Actions.Create(0); // Execute
        action.Path = executable;
        action.WorkingDirectory = Path.GetDirectoryName(executable);
        return task;
    }

    private static dynamic? FindTask(dynamic folder, string name)
    {
        try { return folder.GetTask(name); }
        catch (FileNotFoundException) { return null; }
        catch (COMException error) when (error.HResult == FileNotFound) { return null; }
    }
}
