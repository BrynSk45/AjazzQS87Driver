using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using AjazzQS87Driver.Models;
using Color = System.Windows.Media.Color;

namespace AjazzQS87Driver.Services;

public static class ThemeManager
{
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_ROUND = 2;

    public static bool IsDarkEffective { get; private set; } = true;
    public static AppThemeMode CurrentMode { get; private set; } = AppThemeMode.System;

    public static event Action<bool>? EffectiveThemeChanged;

    private static bool _listeningSystemEvents;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void Initialize(AppThemeMode initialMode)
    {
        if (!_listeningSystemEvents)
        {
            _listeningSystemEvents = true;
            SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
                {
                    if (CurrentMode == AppThemeMode.System)
                    {
                        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => ApplyTheme(AppThemeMode.System));
                    }
                }
            };
        }

        ApplyTheme(initialMode);
    }

    public static bool IsWindowsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, writable: false);
            object? val = key?.GetValue("AppsUseLightTheme");
            if (val is int intVal)
            {
                return intVal == 0;
            }
        }
        catch
        {
            // Default to dark if unreadable
        }
        return true;
    }

    public static void ApplyTheme(AppThemeMode mode, Window? targetWindow = null)
    {
        CurrentMode = mode;
        bool isDark = mode switch
        {
            AppThemeMode.Light => false,
            AppThemeMode.Dark => true,
            _ => IsWindowsSystemDark()
        };

        IsDarkEffective = isDark;
        var res = System.Windows.Application.Current?.Resources;
        if (res != null)
        {
            if (isDark)
            {
                // Authentic WinUI 3 Dark Palette
                SetBrush(res, "WindowBgBrush",         0x20, 0x20, 0x20);
                SetBrush(res, "LayerBgBrush",          0x27, 0x27, 0x27);
                SetBrush(res, "CardBgBrush",           0x2D, 0x2D, 0x2D);
                SetBrush(res, "CardHoverBrush",        0x35, 0x35, 0x35);
                SetBrush(res, "SubtleFillBrush",       0x33, 0x33, 0x33);
                SetBrush(res, "InputBgBrush",          0x1F, 0x1F, 0x1F);
                SetBrush(res, "PopupBgBrush",          0x2C, 0x2C, 0x2C);
                SetBrush(res, "PlateBgBrush",          0x18, 0x18, 0x18);
                SetBrush(res, "CardBorderBrush",       0x3B, 0x3B, 0x3B);
                SetBrush(res, "ControlBorderBrush",    0x4A, 0x4A, 0x4A);
                SetBrush(res, "DividerBrush",          0x38, 0x38, 0x38);

                SetBrush(res, "TextPrimaryBrush",      0xFF, 0xFF, 0xFF);
                SetBrush(res, "TextSecondaryBrush",    0xC6, 0xC6, 0xC6);
                SetBrush(res, "TextTertiaryBrush",     0x8D, 0x8D, 0x8D);

                SetBrush(res, "AccentBrush",           0x60, 0xCD, 0xFF);
                SetBrush(res, "AccentSubtleBgBrush",   0x1A, 0x36, 0x49);
                SetBrush(res, "AccentButtonBgBrush",   0x60, 0xCD, 0xFF);
                SetBrush(res, "AccentButtonHoverBrush",0x4C, 0xC2, 0xFF);
                SetBrush(res, "AccentButtonFgBrush",   0x00, 0x00, 0x00);

                SetBrush(res, "SecondaryBtnBgBrush",   0x34, 0x34, 0x34);
                SetBrush(res, "SecondaryBtnHoverBrush",0x3E, 0x3E, 0x3E);

                SetBrush(res, "DangerBtnBgBrush",      0x44, 0x27, 0x26);
                SetBrush(res, "DangerBtnHoverBrush",   0x58, 0x30, 0x2F);
                SetBrush(res, "DangerBtnFgBrush",      0xFF, 0x99, 0xA4);
                SetBrush(res, "DangerBtnBorderBrush",  0x6E, 0x36, 0x35);

                SetBrush(res, "LogBgBrush",            0x15, 0x15, 0x15);
                SetBrush(res, "LogFgBrush",            0x86, 0xEF, 0xAC);
                SetBrush(res, "TitleBarBtnHoverBrush", 0x36, 0x36, 0x36);
            }
            else
            {
                // Authentic WinUI 3 Light Palette
                SetBrush(res, "WindowBgBrush",         0xF3, 0xF3, 0xF3);
                SetBrush(res, "LayerBgBrush",          0xF9, 0xF9, 0xF9);
                SetBrush(res, "CardBgBrush",           0xFF, 0xFF, 0xFF);
                SetBrush(res, "CardHoverBrush",        0xF5, 0xF5, 0xF5);
                SetBrush(res, "SubtleFillBrush",       0xE9, 0xE9, 0xE9);
                SetBrush(res, "InputBgBrush",          0xFF, 0xFF, 0xFF);
                SetBrush(res, "PopupBgBrush",          0xFC, 0xFC, 0xFC);
                SetBrush(res, "PlateBgBrush",          0xE6, 0xE9, 0xEF);
                SetBrush(res, "CardBorderBrush",       0xE5, 0xE5, 0xE5);
                SetBrush(res, "ControlBorderBrush",    0xD0, 0xD5, 0xDD);
                SetBrush(res, "DividerBrush",          0xE5, 0xE7, 0xEB);

                SetBrush(res, "TextPrimaryBrush",      0x1A, 0x1A, 0x1A);
                SetBrush(res, "TextSecondaryBrush",    0x5C, 0x5C, 0x5C);
                SetBrush(res, "TextTertiaryBrush",     0x86, 0x86, 0x86);

                SetBrush(res, "AccentBrush",           0x00, 0x67, 0xC0);
                SetBrush(res, "AccentSubtleBgBrush",   0xE3, 0xF2, 0xFD);
                SetBrush(res, "AccentButtonBgBrush",   0x00, 0x67, 0xC0);
                SetBrush(res, "AccentButtonHoverBrush",0x00, 0x5A, 0xA8);
                SetBrush(res, "AccentButtonFgBrush",   0xFF, 0xFF, 0xFF);

                SetBrush(res, "SecondaryBtnBgBrush",   0xFB, 0xFB, 0xFB);
                SetBrush(res, "SecondaryBtnHoverBrush",0xF0, 0xF0, 0xF0);

                SetBrush(res, "DangerBtnBgBrush",      0xFD, 0xE7, 0xE9);
                SetBrush(res, "DangerBtnHoverBrush",   0xF9, 0xD2, 0xD6);
                SetBrush(res, "DangerBtnFgBrush",      0xC4, 0x2B, 0x1C);
                SetBrush(res, "DangerBtnBorderBrush",  0xF1, 0xBB, 0xBC);

                SetBrush(res, "LogBgBrush",            0xF8, 0xFA, 0xFC);
                SetBrush(res, "LogFgBrush",            0x0F, 0x51, 0x32);
                SetBrush(res, "TitleBarBtnHoverBrush", 0xE5, 0xE5, 0xE5);
            }
        }

        var win = targetWindow ?? System.Windows.Application.Current?.MainWindow;
        if (win != null)
        {
            ApplyWindowDwmAttributes(win, isDark);
        }

        EffectiveThemeChanged?.Invoke(isDark);
    }

    public static void ApplyWindowDwmAttributes(Window window, bool isDark)
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            int darkVal = isDark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkVal, sizeof(int));

            int roundPref = DWMWCP_ROUND;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref roundPref, sizeof(int));

            // COLORREF is 0x00BBGGRR
            int borderColorRef = isDark ? 0x003B3B3B : 0x00DADADA;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColorRef, sizeof(int));
        }
        catch
        {
            // Safe ignore on older Windows builds
        }
    }

    private static void SetBrush(ResourceDictionary dict, string key, byte r, byte g, byte b)
    {
        dict[key] = new SolidColorBrush(Color.FromRgb(r, g, b));
    }
}
