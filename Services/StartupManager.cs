using System;
using System.IO;
using Microsoft.Win32;

namespace AjazzQS87Driver.Services;

public static class StartupManager
{
    private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "AjazzQS87Driver";

    public static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: false);
            var val = key?.GetValue(AppValueName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static (bool Ok, string Message) SetAutoStart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunRegistryPath, writable: true);

            if (enable)
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                {
                    return (false, "无法定位当前可执行文件路径，设置开机自启失败。");
                }

                string command = $"\"{exePath}\" --autostart";
                key.SetValue(AppValueName, command, RegistryValueKind.String);
                return (true, "已开启开机自动启动。");
            }
            else
            {
                key.DeleteValue(AppValueName, throwOnMissingValue: false);
                return (true, "已关闭开机自动启动。");
            }
        }
        catch (Exception ex)
        {
            return (false, $"修改开机自启注册表项失败：{ex.Message}");
        }
    }
}
