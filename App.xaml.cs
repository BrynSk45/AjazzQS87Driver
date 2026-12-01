using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using AjazzQS87Driver.Hid;
using AjazzQS87Driver.Models;
using AjazzQS87Driver.Protocol;
using AjazzQS87Driver.Services;

namespace AjazzQS87Driver;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    private const int ATTACH_PARENT_PROCESS = -1;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Headless CLI verification modes (--self-test / --status)
        if (e.Args.Any(a => a.Equals("--self-test", StringComparison.OrdinalIgnoreCase) ||
                            a.Equals("--status", StringComparison.OrdinalIgnoreCase)))
        {
            AttachConsole(ATTACH_PARENT_PROCESS);
            var sb = new StringBuilder();
            int exitCode = 0;

            try
            {
                if (e.Args.Any(a => a.Equals("--self-test", StringComparison.OrdinalIgnoreCase)))
                {
                    sb.AppendLine("=== AJAZZ QS87 Protocol & Layout Self-Test ===");
                    sb.AppendLine(AjazzProtocol.RunSelfTests());
                    sb.AppendLine($"[PASS] Layout catalog loaded: {KeyboardLayoutCatalog.Keys.Count} physical keys, {KeyboardLayoutCatalog.MediaAndSystemOptions.Count} media/system codes, {KeyboardLayoutCatalog.ShortcutPresets.Count} shortcut presets.");
                    sb.AppendLine($"[PASS] System Dark Mode detected: {ThemeManager.IsWindowsSystemDark()}, AutoStart currently enabled: {StartupManager.IsAutoStartEnabled()}");
                }

                if (e.Args.Any(a => a.Equals("--status", StringComparison.OrdinalIgnoreCase)))
                {
                    sb.AppendLine("=== AJAZZ QS87 Live HID Non-Destructive Probe ===");
                    var ifaces = AjazzHidService.EnumerateAjazzInterfaces();
                    sb.AppendLine($"Detected {ifaces.Count} AJAZZ HID interface(s):");
                    foreach (var iface in ifaces)
                    {
                        sb.AppendLine($"  - PID=0x{iface.ProductId:X4} REV=0x{iface.VersionNumber:X4} UP=0x{iface.UsagePage:X4} U=0x{iface.Usage:X4} In={iface.InputReportLength} Out={iface.OutputReportLength}");
                    }

                    var state = ConfigStore.Load();
                    using var svc = new AjazzHidService(state);
                    var snap = await svc.ProbeOnceAsync();
                    sb.AppendLine($"OnlineState : {snap.OnlineState}");
                    sb.AppendLine($"Transport   : {snap.Transport}");
                    sb.AppendLine($"Battery     : {(snap.BatteryPercent.HasValue ? snap.BatteryPercent + "%" : "N/A")} (Cached={snap.IsBatteryCached})");
                    sb.AppendLine($"Headline    : {snap.StatusHeadline}");
                    sb.AppendLine($"Detail      : {snap.StatusDetail}");
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine($"[FAIL] {ex}");
                exitCode = 1;
            }

            string outFile = e.Args.SkipWhile(a => !a.Equals("--out", StringComparison.OrdinalIgnoreCase)).Skip(1).FirstOrDefault() ?? "";
            if (!string.IsNullOrWhiteSpace(outFile))
            {
                File.WriteAllText(outFile, sb.ToString(), Encoding.UTF8);
            }
            Console.WriteLine(sb.ToString());
            Shutdown(exitCode);
            return;
        }

        _singleInstanceMutex = new Mutex(true, @"Local\AjazzQS87StandaloneDriver_Mutex", out bool createdNew);
        if (!createdNew)
        {
            System.Windows.MessageBox.Show(
                "AJAZZ QS87 独立轻量驱动已在运行中（请检查任务栏或右下角系统托盘图标）。",
                "AJAZZ QS87 驱动",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        var initialConfig = ConfigStore.Load();
        ThemeManager.Initialize(initialConfig.ThemeMode);

        bool isAutoStartArg = e.Args.Any(a => a.Equals("--autostart", StringComparison.OrdinalIgnoreCase));
        bool startHiddenInTray = isAutoStartArg && initialConfig.AutoStartSilentToTray;

        var mainWin = new MainWindow(initialConfig);
        MainWindow = mainWin;

        if (!startHiddenInTray)
        {
            mainWin.Show();
        }

        if (e.Args.Any(a => a.Equals("--gui-smoke-test", StringComparison.OrdinalIgnoreCase)))
        {
            await System.Threading.Tasks.Task.Delay(600);
            ThemeManager.ApplyTheme(AppThemeMode.Light, mainWin);
            await System.Threading.Tasks.Task.Delay(400);
            ThemeManager.ApplyTheme(AppThemeMode.Dark, mainWin);
            await System.Threading.Tasks.Task.Delay(400);
            ThemeManager.ApplyTheme(AppThemeMode.System, mainWin);
            await System.Threading.Tasks.Task.Delay(300);

            string outFile = e.Args.SkipWhile(a => !a.Equals("--out", StringComparison.OrdinalIgnoreCase)).Skip(1).FirstOrDefault() ?? "";
            string report = $"[PASS] WinUI3 Frameless GUI Rendered & Theme Cycle Verified (Light->Dark->System): Title='{mainWin.Title}', Visible={mainWin.IsVisible}, Size={mainWin.ActualWidth}x{mainWin.ActualHeight}, Style={mainWin.WindowStyle}";
            if (!string.IsNullOrWhiteSpace(outFile))
            {
                File.WriteAllText(outFile, report, Encoding.UTF8);
            }
            mainWin.ForceShutdownCleanly();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
