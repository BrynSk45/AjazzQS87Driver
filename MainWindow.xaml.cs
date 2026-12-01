using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using AjazzQS87Driver.Hid;
using AjazzQS87Driver.Models;
using AjazzQS87Driver.Protocol;
using AjazzQS87Driver.Services;

namespace AjazzQS87Driver;

public partial class MainWindow : Window
{
    private readonly AppStateConfig _appState;
    private readonly AjazzHidService _hidService;
    private readonly Dictionary<int, Border> _keyCapBorders = new();
    private readonly Dictionary<int, TextBlock> _keyCapBindLabels = new();
    private readonly StringBuilder _logBuilder = new();

    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private System.Drawing.Bitmap? _trayAvatarBitmap;
    private IntPtr _currentTrayHIcon = IntPtr.Zero;
    private bool _forceExit;
    private bool _suppressUiEvents;

    private PhysicalKeySpec _selectedKey = KeyboardLayoutCatalog.Keys[13]; // Default select F13 (K45)
    private byte _currentLayer = 1; // 1 = Top, 2 = Fn

    private enum CaptureTarget { None, SingleKey, ComboKey, MacroRecording }
    private CaptureTarget _captureMode = CaptureTarget.None;
    private readonly Stopwatch _macroRecStopwatch = new();
    private readonly List<MacroActionStep> _workingMacroSteps = new();
    private DateTime _lastKeyWakeTriggerUtc = DateTime.MinValue;
    private HidStatusSnapshot? _lastSnapshot;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private sealed record HidKeyListItem(byte Code, string DisplayText)
    {
        public override string ToString() => DisplayText;
    }

    private sealed record ActionListItem(ActionOption Option, string DisplayText)
    {
        public override string ToString() => DisplayText;
    }

    private sealed record ProfileComboItem(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    private sealed record MacroListItem(string Id, string DisplayText)
    {
        public override string ToString() => DisplayText;
    }

    public MainWindow()
    {
        InitializeComponent();

        _appState = ConfigStore.Load();
        _hidService = new AjazzHidService(_appState);
        _hidService.LogMessage += OnHidLogMessage;
        _hidService.StatusChanged += OnHidStatusChanged;

        InitializeCatalogControls();
        InitializeSystemTray();
        BuildVisualKeyboard();
        RefreshProfileCombo();
        LoadActiveProfileToUi();
        RefreshMacroListUi();
        SelectPhysicalKey(_selectedKey);

        UpdateStatusUi(_hidService.GetCurrentSnapshot());
        _hidService.StartBackgroundMonitor();
    }

    private KeyboardProfile ActiveProfile =>
        _appState.Profiles.FirstOrDefault(p => p.Id == _appState.ActiveProfileId) ?? _appState.Profiles[0];

    private void InitializeCatalogControls()
    {
        // Media & System options
        foreach (var opt in KeyboardLayoutCatalog.MediaAndSystemOptions)
        {
            LstMediaOptions.Items.Add(new ActionListItem(opt, $"[{opt.Category}] {opt.Title}  (0x{opt.TargetCode:X2})"));
        }
        if (LstMediaOptions.Items.Count > 0)
            LstMediaOptions.SelectedIndex = 0;

        // Shortcut presets
        CmbShortcutPresets.Items.Add("-- 选择常用快捷键预设（可选） --");
        foreach (var preset in KeyboardLayoutCatalog.ShortcutPresets)
        {
            CmbShortcutPresets.Items.Add(new ActionListItem(preset, $"{preset.Category} · {preset.Title}"));
        }
        CmbShortcutPresets.SelectedIndex = 0;

        // Standard HID keys
        foreach (var (code, group, name) in KeyboardLayoutCatalog.StandardHidKeys)
        {
            var item = new HidKeyListItem(code, $"[{group}] {name}  (0x{code:X2})");
            LstSingleKeyOptions.Items.Add(item);
            CmbComboMainKey.Items.Add(item);
            CmbMacroStepKey.Items.Add(item);
        }
        LstSingleKeyOptions.SelectedIndex = 0;
        CmbComboMainKey.SelectedIndex = 0;
        CmbMacroStepKey.SelectedIndex = 0;

        ChkCloseToTray.IsChecked = _appState.CloseToTray;
    }

    private void InitializeSystemTray()
    {
        try
        {
            var resStream = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/logo.png"));
            if (resStream != null)
            {
                using var s = resStream.Stream;
                _trayAvatarBitmap = new System.Drawing.Bitmap(s);
            }
        }
        catch
        {
            // Fallback if stream unavailable
        }

        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Text = "AJAZZ QS87 独立驱动",
            Visible = true
        };

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("打开主界面", null, (_, _) => Dispatcher.Invoke(RestoreFromTray));
        menu.Items.Add("立即刷新电池电量", null, async (_, _) => await _hidService.RefreshStatusAsync(true));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("退出程序", null, (_, _) => Dispatcher.Invoke(() =>
        {
            _forceExit = true;
            Close();
        }));

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(RestoreFromTray);
        UpdateTrayIconVisual(null, DeviceOnlineState.Disconnected);
    }

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private void UpdateTrayIconVisual(int? batteryPct, DeviceOnlineState state)
    {
        if (_trayIcon == null) return;

        try
        {
            using var bmp = new System.Drawing.Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.Clear(System.Drawing.Color.Transparent);

                var statusColor = state switch
                {
                    DeviceOnlineState.OnlineAwake => System.Drawing.Color.FromArgb(34, 197, 94),
                    DeviceOnlineState.ReceiverSleeping => System.Drawing.Color.FromArgb(245, 158, 11),
                    _ => System.Drawing.Color.FromArgb(148, 163, 184)
                };

                if (_trayAvatarBitmap != null)
                {
                    g.DrawImage(_trayAvatarBitmap, 0, 0, 32, 32);
                    // Draw a tiny status indicator dot at the bottom-right corner
                    using var bgBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(15, 23, 42));
                    using var dotBrush = new System.Drawing.SolidBrush(statusColor);
                    g.FillEllipse(bgBrush, 20, 20, 12, 12);
                    g.FillEllipse(dotBrush, 22, 22, 8, 8);
                }
                else
                {
                    g.Clear(System.Drawing.Color.FromArgb(15, 23, 42));
                    using var pen = new System.Drawing.Pen(statusColor, 2f);
                    g.DrawRectangle(pen, 2, 2, 27, 27);
                    string txt = batteryPct.HasValue ? (batteryPct.Value >= 100 ? "FF" : batteryPct.Value.ToString()) : "--";
                    using var font = new System.Drawing.Font("Segoe UI", 11f, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
                    using var brush = new System.Drawing.SolidBrush(System.Drawing.Color.White);
                    var sz = g.MeasureString(txt, font);
                    g.DrawString(txt, font, brush, (32 - sz.Width) / 2f, (32 - sz.Height) / 2f);
                }
            }

            IntPtr newIcon = bmp.GetHicon();
            _trayIcon.Icon = System.Drawing.Icon.FromHandle(newIcon);
            if (_currentTrayHIcon != IntPtr.Zero)
            {
                DestroyIcon(_currentTrayHIcon);
            }
            _currentTrayHIcon = newIcon;

            string stateShort = state switch
            {
                DeviceOnlineState.OnlineAwake => "在线",
                DeviceOnlineState.ReceiverSleeping => "2.4G休眠缓存",
                _ => "未连接"
            };
            string batStr = batteryPct.HasValue ? $"{batteryPct}%" : "--%";
            string tip = $"AJAZZ QS87 · 电量 {batStr} ({stateShort})";
            _trayIcon.Text = tip.Length > 63 ? tip[..63] : tip;
        }
        catch
        {
            // Ignore GDI tray icon edge cases
        }
    }

    private void BuildVisualKeyboard()
    {
        KeyboardCanvas.Children.Clear();
        _keyCapBorders.Clear();
        _keyCapBindLabels.Clear();

        foreach (var key in KeyboardLayoutCatalog.Keys)
        {
            var border = new Border
            {
                Width = key.Width,
                Height = key.Height,
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1.4),
                Cursor = System.Windows.Input.Cursors.Hand,
                Tag = key
            };

            var grid = new Grid { Margin = new Thickness(3, 2, 3, 2) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var topLabel = new TextBlock
            {
                Text = key.TopLegend,
                FontSize = key.TopLegend.Length > 5 ? 8.2 : 9.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            var subLabel = new TextBlock
            {
                FontSize = 7.8,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            Grid.SetRow(topLabel, 0);
            Grid.SetRow(subLabel, 1);
            grid.Children.Add(topLabel);
            grid.Children.Add(subLabel);
            border.Child = grid;

            border.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                SelectPhysicalKey(key);
            };

            Canvas.SetLeft(border, key.X);
            Canvas.SetTop(border, key.Y);
            KeyboardCanvas.Children.Add(border);

            _keyCapBorders[key.Index] = border;
            _keyCapBindLabels[key.Index] = subLabel;
        }
    }

    private void RefreshKeyboardVisualStyle()
    {
        var profile = ActiveProfile;

        foreach (var key in KeyboardLayoutCatalog.Keys)
        {
            var border = _keyCapBorders[key.Index];
            var sub = _keyCapBindLabels[key.Index];
            bool isSelected = key.Index == _selectedKey.Index;
            bool fnLockedKey = (_currentLayer == 2 && key.FnLayerDisabled) || key.HidCode == 0xAF;

            var binding = profile.Bindings.FirstOrDefault(b =>
                b.Layer == _currentLayer && b.SrcKeyCode == key.HidCode && b.Kind != KeyBindingKind.Default);

            if (fnLockedKey)
            {
                border.Background = new SolidColorBrush(Color.FromRgb(23, 31, 46));
                border.BorderBrush = isSelected
                    ? new SolidColorBrush(Color.FromRgb(56, 189, 248))
                    : new SolidColorBrush(Color.FromRgb(71, 85, 105));
                sub.Text = string.IsNullOrEmpty(key.SubLegend) ? "🔒" : $"🔒{key.SubLegend}";
                sub.Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184));
                border.ToolTip = key.FnReservedHint ?? "固件保留按键";
            }
            else if (binding != null)
            {
                if (binding.Kind == KeyBindingKind.Disabled)
                {
                    border.Background = new SolidColorBrush(Color.FromRgb(69, 10, 10));
                    border.BorderBrush = isSelected
                        ? new SolidColorBrush(Color.FromRgb(56, 189, 248))
                        : new SolidColorBrush(Color.FromRgb(239, 68, 68));
                    sub.Text = "禁用";
                    sub.Foreground = new SolidColorBrush(Color.FromRgb(252, 165, 165));
                }
                else
                {
                    border.Background = new SolidColorBrush(Color.FromRgb(6, 78, 59));
                    border.BorderBrush = isSelected
                        ? new SolidColorBrush(Color.FromRgb(56, 189, 248))
                        : new SolidColorBrush(Color.FromRgb(34, 197, 94));
                    sub.Text = ShortenBadge(binding.DisplayLabel);
                    sub.Foreground = new SolidColorBrush(Color.FromRgb(134, 239, 172));
                }
                border.ToolTip = $"{key.TopLegend} (0x{key.HidCode:X2}) → {binding.DisplayLabel}";
            }
            else
            {
                border.Background = new SolidColorBrush(Color.FromRgb(30, 41, 59));
                border.BorderBrush = isSelected
                    ? new SolidColorBrush(Color.FromRgb(56, 189, 248))
                    : new SolidColorBrush(Color.FromRgb(71, 85, 105));
                sub.Text = key.SubLegend;
                sub.Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139));
                border.ToolTip = $"{key.TopLegend} (默认 HID: 0x{key.HidCode:X2})";
            }

            border.BorderThickness = isSelected ? new Thickness(2.4) : new Thickness(1.2);
        }
    }

    private static string ShortenBadge(string label)
    {
        if (string.IsNullOrWhiteSpace(label)) return "";
        string clean = label.Replace("Ctrl+", "C+").Replace("Shift+", "S+").Replace("Alt+", "A+").Replace("Win+", "W+");
        return clean.Length > 6 ? clean[..6] : clean;
    }

    private void SelectPhysicalKey(PhysicalKeySpec key)
    {
        _selectedKey = key;
        _suppressUiEvents = true;
        try
        {
            string title = string.IsNullOrEmpty(key.SubLegend) ? key.TopLegend : $"{key.TopLegend} ({key.SubLegend})";
            TxtSelectedKeyTitle.Text = title;
            TxtSelectedKeyHex.Text = $"HID: 0x{key.HidCode:X2} · {(_currentLayer == 2 ? "Fn层" : "Top层")}";

            F13CompatBox.Visibility = key.HidCode == 0x64 ? Visibility.Visible : Visibility.Collapsed;

            bool locked = (_currentLayer == 2 && key.FnLayerDisabled) || key.HidCode == 0xAF;
            if (locked)
            {
                FnDisabledNotice.Visibility = Visibility.Visible;
                TxtFnDisabledReason.Text = key.FnReservedHint ?? "Fn 键本身为层切换修饰键，不支持重映射。";
                KeyEditorControls.IsEnabled = false;
                BtnApplyKey.IsEnabled = false;
                BtnResetThisKey.IsEnabled = false;
                TxtSelectedKeyCurrent.Text = "当前状态：固件硬件保留热键";
            }
            else
            {
                FnDisabledNotice.Visibility = Visibility.Collapsed;
                KeyEditorControls.IsEnabled = true;
                BtnApplyKey.IsEnabled = true;
                BtnResetThisKey.IsEnabled = true;

                var existing = ActiveProfile.Bindings.FirstOrDefault(b =>
                    b.Layer == _currentLayer && b.SrcKeyCode == key.HidCode);

                if (existing == null || existing.Kind == KeyBindingKind.Default)
                {
                    TxtSelectedKeyCurrent.Text = "当前映射：默认按键";
                    RbKindDefault.IsChecked = true;
                    ChkF13DualWrite.IsChecked = true;
                }
                else
                {
                    TxtSelectedKeyCurrent.Text = $"当前映射：{existing.DisplayLabel}";
                    ChkF13DualWrite.IsChecked = existing.DualWriteF13Alias;

                    switch (existing.Kind)
                    {
                        case KeyBindingKind.Disabled:
                            RbKindDisabled.IsChecked = true;
                            break;
                        case KeyBindingKind.MediaOrSystem:
                            RbKindMedia.IsChecked = true;
                            SelectMediaByCode(existing.TargetKeyCode);
                            break;
                        case KeyBindingKind.ModifierCombo:
                            RbKindCombo.IsChecked = true;
                            ChkModCtrl.IsChecked = existing.Modifiers.HasFlag(ModifierFlags.Ctrl);
                            ChkModShift.IsChecked = existing.Modifiers.HasFlag(ModifierFlags.Shift);
                            ChkModAlt.IsChecked = existing.Modifiers.HasFlag(ModifierFlags.Alt);
                            ChkModWin.IsChecked = existing.Modifiers.HasFlag(ModifierFlags.Win);
                            if (existing.ChordKeys.Count > 0)
                                SelectComboMainKey(existing.ChordKeys[0]);
                            break;
                        case KeyBindingKind.SingleKey:
                            RbKindSingle.IsChecked = true;
                            SelectSingleKeyByCode(existing.TargetKeyCode);
                            break;
                        case KeyBindingKind.HardwareMacro:
                            RbKindMacro.IsChecked = true;
                            SelectBoundMacro(existing.MacroId);
                            break;
                    }
                }
                UpdateKindPanelsVisibility();
            }
        }
        finally
        {
            _suppressUiEvents = false;
        }

        RefreshKeyboardVisualStyle();
    }

    private void SelectMediaByCode(byte code)
    {
        for (int i = 0; i < LstMediaOptions.Items.Count; i++)
        {
            if (LstMediaOptions.Items[i] is ActionListItem item && item.Option.TargetCode == code)
            {
                LstMediaOptions.SelectedIndex = i;
                LstMediaOptions.ScrollIntoView(item);
                return;
            }
        }
    }

    private void SelectSingleKeyByCode(byte code)
    {
        for (int i = 0; i < LstSingleKeyOptions.Items.Count; i++)
        {
            if (LstSingleKeyOptions.Items[i] is HidKeyListItem item && item.Code == code)
            {
                LstSingleKeyOptions.SelectedIndex = i;
                LstSingleKeyOptions.ScrollIntoView(item);
                return;
            }
        }
    }

    private void SelectComboMainKey(byte code)
    {
        for (int i = 0; i < CmbComboMainKey.Items.Count; i++)
        {
            if (CmbComboMainKey.Items[i] is HidKeyListItem item && item.Code == code)
            {
                CmbComboMainKey.SelectedIndex = i;
                return;
            }
        }
    }

    private void SelectBoundMacro(string? macroId)
    {
        for (int i = 0; i < CmbBindMacro.Items.Count; i++)
        {
            if (CmbBindMacro.Items[i] is MacroListItem item && item.Id == macroId)
            {
                CmbBindMacro.SelectedIndex = i;
                return;
            }
        }
    }

    private void BindingKind_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateKindPanelsVisibility();
    }

    private void UpdateKindPanelsVisibility()
    {
        if (PanelMedia == null) return;
        PanelMedia.Visibility = RbKindMedia.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelCombo.Visibility = RbKindCombo.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelSingle.Visibility = RbKindSingle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelMacro.Visibility = RbKindMacro.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CmbShortcutPresets_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || CmbShortcutPresets.SelectedItem is not ActionListItem preset)
            return;

        ChkModCtrl.IsChecked = preset.Option.Modifiers.HasFlag(ModifierFlags.Ctrl);
        ChkModShift.IsChecked = preset.Option.Modifiers.HasFlag(ModifierFlags.Shift);
        ChkModAlt.IsChecked = preset.Option.Modifiers.HasFlag(ModifierFlags.Alt);
        ChkModWin.IsChecked = preset.Option.Modifiers.HasFlag(ModifierFlags.Win);

        if (preset.Option.ChordKeys is { Length: > 0 })
        {
            SelectComboMainKey(preset.Option.ChordKeys[0]);
        }
    }

    private async void BtnApplyKey_Click(object sender, RoutedEventArgs e)
    {
        var cfg = new KeyBindingConfig
        {
            Layer = _currentLayer,
            SrcKeyCode = _selectedKey.HidCode,
            DualWriteF13Alias = ChkF13DualWrite.IsChecked == true
        };

        if (RbKindDefault.IsChecked == true)
        {
            cfg.Kind = KeyBindingKind.Default;
            cfg.DisplayLabel = "默认按键";
        }
        else if (RbKindDisabled.IsChecked == true)
        {
            cfg.Kind = KeyBindingKind.Disabled;
            cfg.TargetKeyCode = 0x00;
            cfg.DisplayLabel = "禁用按键";
        }
        else if (RbKindMedia.IsChecked == true)
        {
            if (LstMediaOptions.SelectedItem is not ActionListItem mediaItem)
            {
                ShowBanner("请先在列表中选择一项多媒体或系统功能。", isWarning: true);
                return;
            }
            cfg.Kind = KeyBindingKind.MediaOrSystem;
            cfg.TargetKeyCode = mediaItem.Option.TargetCode;
            cfg.DisplayLabel = mediaItem.Option.Title.Split('(')[0].Trim();
        }
        else if (RbKindCombo.IsChecked == true)
        {
            // Check if a multi-chord preset (like Alt+Space+X) is directly selected
            if (CmbShortcutPresets.SelectedItem is ActionListItem presetItem &&
                presetItem.Option.ChordKeys is { Length: > 1 } &&
                GetCheckedModifiers() == presetItem.Option.Modifiers)
            {
                cfg.Kind = KeyBindingKind.ModifierCombo;
                cfg.Modifiers = presetItem.Option.Modifiers;
                cfg.ChordKeys = presetItem.Option.ChordKeys.ToList();
                cfg.DisplayLabel = presetItem.Option.Title;
            }
            else
            {
                var mods = GetCheckedModifiers();
                if (CmbComboMainKey.SelectedItem is not HidKeyListItem mainKey)
                {
                    ShowBanner("请选择组合快捷键的主按键。", isWarning: true);
                    return;
                }
                if (mods == ModifierFlags.None)
                {
                    ShowBanner("请至少勾选一个修饰键 (Ctrl / Shift / Alt / Win)，或改用「单键改键」。", isWarning: true);
                    return;
                }
                cfg.Kind = KeyBindingKind.ModifierCombo;
                cfg.Modifiers = mods;
                cfg.ChordKeys = new List<byte> { mainKey.Code };
                cfg.DisplayLabel = FormatComboLabel(mods, mainKey.Code);
            }
        }
        else if (RbKindSingle.IsChecked == true)
        {
            if (LstSingleKeyOptions.SelectedItem is not HidKeyListItem singleItem)
            {
                ShowBanner("请选择目标单键。", isWarning: true);
                return;
            }
            cfg.Kind = KeyBindingKind.SingleKey;
            cfg.TargetKeyCode = singleItem.Code;
            cfg.DisplayLabel = KeyboardLayoutCatalog.GetHidCodeName(singleItem.Code);
        }
        else if (RbKindMacro.IsChecked == true)
        {
            if (CmbBindMacro.SelectedItem is not MacroListItem macroItem)
            {
                ShowBanner("请先创建并选择一个板载硬件宏。", isWarning: true);
                return;
            }
            var macroDef = _appState.Macros.FirstOrDefault(m => m.Id == macroItem.Id);
            if (macroDef == null || macroDef.Steps.Count == 0)
            {
                ShowBanner("选中的宏没有任何动作步骤，请先在「板载宏管理」中添加或录制步骤。", isWarning: true);
                return;
            }
            cfg.Kind = KeyBindingKind.HardwareMacro;
            cfg.MacroId = macroDef.Id;
            cfg.DisplayLabel = $"宏:{macroDef.Name}";
        }

        SaveBindingToProfile(cfg);
        SelectPhysicalKey(_selectedKey);

        var syncItem = ProfilePacketBuilder.BuildKeyBindingSyncItem(cfg, _selectedKey.TopLegend, _appState.Macros);
        var (sent, msg) = await _hidService.EnqueueAndSyncAsync(syncItem);
        ShowBanner(msg, isWarning: !sent);
    }

    private async void BtnResetThisKey_Click(object sender, RoutedEventArgs e)
    {
        var cfg = new KeyBindingConfig
        {
            Layer = _currentLayer,
            SrcKeyCode = _selectedKey.HidCode,
            Kind = KeyBindingKind.Default,
            DisplayLabel = "默认按键",
            DualWriteF13Alias = ChkF13DualWrite.IsChecked == true
        };

        SaveBindingToProfile(cfg);
        SelectPhysicalKey(_selectedKey);

        var syncItem = ProfilePacketBuilder.BuildKeyBindingSyncItem(cfg, _selectedKey.TopLegend, _appState.Macros);
        var (sent, msg) = await _hidService.EnqueueAndSyncAsync(syncItem);
        ShowBanner(msg, isWarning: !sent);
    }

    private void SaveBindingToProfile(KeyBindingConfig cfg)
    {
        var profile = ActiveProfile;
        profile.Bindings.RemoveAll(b => b.Layer == cfg.Layer && b.SrcKeyCode == cfg.SrcKeyCode);
        if (cfg.Kind != KeyBindingKind.Default)
        {
            profile.Bindings.Add(cfg);
        }
        ConfigStore.Save(_appState);
    }

    private ModifierFlags GetCheckedModifiers()
    {
        var mods = ModifierFlags.None;
        if (ChkModCtrl.IsChecked == true) mods |= ModifierFlags.Ctrl;
        if (ChkModShift.IsChecked == true) mods |= ModifierFlags.Shift;
        if (ChkModAlt.IsChecked == true) mods |= ModifierFlags.Alt;
        if (ChkModWin.IsChecked == true) mods |= ModifierFlags.Win;
        return mods;
    }

    private static string FormatComboLabel(ModifierFlags mods, byte keyCode)
    {
        var parts = new List<string>();
        if (mods.HasFlag(ModifierFlags.Ctrl)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierFlags.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierFlags.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierFlags.Win)) parts.Add("Win");
        parts.Add(KeyboardLayoutCatalog.GetHidCodeName(keyCode));
        return string.Join("+", parts);
    }

    private void LayerRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _currentLayer = RbLayerFn.IsChecked == true ? (byte)2 : (byte)1;
        SelectPhysicalKey(_selectedKey);
    }

    private async void ChkFnLockMode_Click(object sender, RoutedEventArgs e)
    {
        bool fnLocked = ChkFnLockMode.IsChecked == true;
        ActiveProfile.FnLocked = fnLocked;
        ConfigStore.Save(_appState);

        var item = ProfilePacketBuilder.BuildFnSwitchSyncItem(fnLocked);
        var (sent, msg) = await _hidService.EnqueueAndSyncAsync(item);
        ShowBanner(msg, isWarning: !sent);
    }

    private async void BtnRefreshBattery_Click(object sender, RoutedEventArgs e)
    {
        BtnRefreshBattery.IsEnabled = false;
        try
        {
            bool awake = await _hidService.RefreshStatusAsync(userInitiated: true);
            if (awake)
            {
                ShowBanner($"✅ 电量刷新成功：当前实时余量 {_appState.LastKnownBatteryPercent}%。", isWarning: false);
            }
            else if (_lastSnapshot?.OnlineState == DeviceOnlineState.ReceiverSleeping)
            {
                ShowBanner("💡 2.4G 接收器在线，键盘当前处于省电休眠状态（请先按一下键盘任意键唤醒后再点刷新，或按任意键将自动刷新）。", isWarning: true);
            }
            else
            {
                ShowBanner("⚠️ 未检测到 AJAZZ QS87 键盘或 2.4G 接收器。", isWarning: true);
            }
        }
        finally
        {
            BtnRefreshBattery.IsEnabled = true;
        }
    }

    private async void BtnSyncAll_Click(object sender, RoutedEventArgs e)
    {
        var batch = ProfilePacketBuilder.BuildFullProfileSyncBatch(ActiveProfile, _appState.Macros, includeResetFirst: true);
        var (sent, msg) = await _hidService.EnqueueBatchAndSyncAsync(
            batch,
            $"方案「{ActiveProfile.Name}」（共 {ActiveProfile.Bindings.Count} 个自定义键位及系统参数）",
            clearExistingQueue: true);
        ShowBanner(msg, isWarning: !sent);
    }

    private async void BtnClearProfileBindings_Click(object sender, RoutedEventArgs e)
    {
        var res = System.Windows.MessageBox.Show(
            $"确定清空方案「{ActiveProfile.Name}」中的所有自定义改键并恢复键盘默认键位吗？",
            "确认清空改键",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (res != MessageBoxResult.Yes) return;

        ActiveProfile.Bindings.Clear();
        ConfigStore.Save(_appState);
        SelectPhysicalKey(_selectedKey);

        var resetItem = ProfilePacketBuilder.BuildFactoryResetSyncItem();
        var (sent, msg) = await _hidService.EnqueueAndSyncAsync(resetItem);
        ShowBanner(msg, isWarning: !sent);
    }

    // ==================== Profile Management ====================

    private void RefreshProfileCombo()
    {
        _suppressUiEvents = true;
        try
        {
            CmbProfiles.Items.Clear();
            int selIdx = 0;
            for (int i = 0; i < _appState.Profiles.Count; i++)
            {
                var p = _appState.Profiles[i];
                CmbProfiles.Items.Add(new ProfileComboItem(p.Id, p.Name));
                if (p.Id == _appState.ActiveProfileId)
                    selIdx = i;
            }
            CmbProfiles.SelectedIndex = selIdx;
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void LoadActiveProfileToUi()
    {
        _suppressUiEvents = true;
        try
        {
            var p = ActiveProfile;
            ChkFnLockMode.IsChecked = p.FnLocked;
            CmbSleepTimeout.SelectedIndex = Math.Clamp(p.SleepTimeoutLevel - 1, 0, 3);
            CmbDebounce.SelectedIndex = Math.Clamp(p.DebounceLevel - 1, 0, 2);
        }
        finally
        {
            _suppressUiEvents = false;
        }
        RefreshKeyboardVisualStyle();
    }

    private void CmbProfiles_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || CmbProfiles.SelectedItem is not ProfileComboItem item)
            return;

        _appState.ActiveProfileId = item.Id;
        ConfigStore.Save(_appState);
        LoadActiveProfileToUi();
        SelectPhysicalKey(_selectedKey);
        ShowBanner($"已切换至方案「{item.Name}」——点击右上角「⚡ 全量同步到键盘」可立即刷入整套方案。", isWarning: false);
    }

    private void BtnNewProfile_Click(object sender, RoutedEventArgs e)
    {
        var np = new KeyboardProfile
        {
            Name = $"自定义方案 {_appState.Profiles.Count + 1}",
            SleepTimeoutLevel = ActiveProfile.SleepTimeoutLevel,
            DebounceLevel = ActiveProfile.DebounceLevel
        };
        _appState.Profiles.Add(np);
        _appState.ActiveProfileId = np.Id;
        ConfigStore.Save(_appState);
        RefreshProfileCombo();
        LoadActiveProfileToUi();
        SelectPhysicalKey(_selectedKey);
    }

    private void BtnExportProfile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "QS87 配置文件 (*.json)|*.json",
            FileName = $"{ActiveProfile.Name}.json"
        };
        if (dlg.ShowDialog(this) == true)
        {
            ConfigStore.ExportProfile(ActiveProfile, dlg.FileName);
            ShowBanner($"✅ 已导出配置方案至：{dlg.FileName}", isWarning: false);
        }
    }

    private void BtnImportProfile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "QS87 配置文件 (*.json)|*.json"
        };
        if (dlg.ShowDialog(this) == true)
        {
            try
            {
                var imported = ConfigStore.ImportProfile(dlg.FileName);
                if (imported != null)
                {
                    imported.Id = Guid.NewGuid().ToString("N")[..8];
                    _appState.Profiles.Add(imported);
                    _appState.ActiveProfileId = imported.Id;
                    ConfigStore.Save(_appState);
                    RefreshProfileCombo();
                    LoadActiveProfileToUi();
                    SelectPhysicalKey(_selectedKey);
                    ShowBanner($"✅ 已导入方案「{imported.Name}」，点击「⚡ 全量同步到键盘」即可写入硬件。", isWarning: false);
                }
            }
            catch (Exception ex)
            {
                ShowBanner($"导入失败：{ex.Message}", isWarning: true);
            }
        }
    }

    // ==================== Key Capture & Macro Studio ====================

    private void BtnCaptureSingleKey_Click(object sender, RoutedEventArgs e)
    {
        _captureMode = CaptureTarget.SingleKey;
        BtnCaptureSingleKey.Content = "⌨️ 请按下目标键...";
        ShowBanner("请直接在键盘上按下您想映射的目标按键（按 Esc 也可正常捕获）。", isWarning: false);
    }

    private void BtnCaptureComboKey_Click(object sender, RoutedEventArgs e)
    {
        _captureMode = CaptureTarget.ComboKey;
        BtnCaptureComboKey.Content = "⌨️ 请按下主键...";
        ShowBanner("请按下组合键中的非修饰主键（如 C、V、F4、S 等）。", isWarning: false);
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        Key actualKey = e.Key == Key.System ? e.SystemKey : e.Key;

        // If keyboard was sleeping in 2.4G mode and user just pressed a physical key, wake-refresh immediately!
        if (_lastSnapshot?.OnlineState == DeviceOnlineState.ReceiverSleeping &&
            (DateTime.UtcNow - _lastKeyWakeTriggerUtc).TotalMilliseconds > 800)
        {
            _lastKeyWakeTriggerUtc = DateTime.UtcNow;
            _ = _hidService.RefreshStatusAsync(userInitiated: false);
        }

        // Update Live Key Tester
        bool mapped = KeyboardLayoutCatalog.TryMapWpfKeyToHid(actualKey, out byte hid);
        TxtKeyTesterMain.Text = $"{actualKey}  {(mapped ? $"(HID: 0x{hid:X2})" : "")}";
        TxtKeyTesterDetail.Text = $"Modifiers: {Keyboard.Modifiers} · Repeat: {e.IsRepeat} · Time: {DateTime.Now:HH:mm:ss.fff}";

        if (_captureMode == CaptureTarget.SingleKey && mapped)
        {
            e.Handled = true;
            _captureMode = CaptureTarget.None;
            BtnCaptureSingleKey.Content = "🎯 按下键盘捕获";
            SelectSingleKeyByCode(hid);
            ShowBanner($"已捕获按键：{KeyboardLayoutCatalog.GetHidCodeName(hid)} (0x{hid:X2})", isWarning: false);
            return;
        }

        if (_captureMode == CaptureTarget.ComboKey && mapped)
        {
            // Ignore standalone modifier press while waiting for main chord key
            if (hid is >= 0xE0 and <= 0xE7)
                return;

            e.Handled = true;
            _captureMode = CaptureTarget.None;
            BtnCaptureComboKey.Content = "🎯 按键捕获";
            SelectComboMainKey(hid);
            ShowBanner($"已捕获组合主键：{KeyboardLayoutCatalog.GetHidCodeName(hid)} (0x{hid:X2})", isWarning: false);
            return;
        }

        if (_captureMode == CaptureTarget.MacroRecording && mapped && !e.IsRepeat)
        {
            e.Handled = true;
            RecordMacroEvent(hid, isKeyUp: false);
        }
    }

    private void Window_PreviewKeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (_captureMode != CaptureTarget.MacroRecording) return;

        Key actualKey = e.Key == Key.System ? e.SystemKey : e.Key;
        if (KeyboardLayoutCatalog.TryMapWpfKeyToHid(actualKey, out byte hid))
        {
            e.Handled = true;
            RecordMacroEvent(hid, isKeyUp: true);
        }
    }

    private void RecordMacroEvent(byte hid, bool isKeyUp)
    {
        if (_workingMacroSteps.Count >= AjazzProtocol.MaxMacroActions)
        {
            StopMacroRecording();
            ShowBanner("已达到板载硬件宏上限（60 个动作），已自动停止录制。", isWarning: true);
            return;
        }

        int delay = ChkMacroFixedDelay.IsChecked == true
            ? 15
            : Math.Clamp((int)_macroRecStopwatch.ElapsedMilliseconds, 10, 5000);
        _macroRecStopwatch.Restart();

        if (_workingMacroSteps.Count > 0 && ChkMacroFixedDelay.IsChecked != true)
        {
            _workingMacroSteps[^1].DelayMs = delay;
        }

        _workingMacroSteps.Add(new MacroActionStep
        {
            HidKeyCode = hid,
            IsKeyUp = isKeyUp,
            DelayMs = 15
        });

        RefreshWorkingMacroStepsUi();
    }

    private void RefreshMacroListUi()
    {
        _suppressUiEvents = true;
        try
        {
            string? selectedId = (LstMacros.SelectedItem as MacroListItem)?.Id;
            LstMacros.Items.Clear();
            CmbBindMacro.Items.Clear();

            int selIdx = 0;
            for (int i = 0; i < _appState.Macros.Count; i++)
            {
                var m = _appState.Macros[i];
                var item = new MacroListItem(m.Id, $"{m.Name} ({m.Steps.Count} 步)");
                LstMacros.Items.Add(item);
                CmbBindMacro.Items.Add(item);
                if (m.Id == selectedId)
                    selIdx = i;
            }

            if (LstMacros.Items.Count > 0)
            {
                LstMacros.SelectedIndex = selIdx;
                CmbBindMacro.SelectedIndex = 0;
            }
        }
        finally
        {
            _suppressUiEvents = false;
        }

        LoadSelectedMacroToEditor();
    }

    private void LstMacros_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        LoadSelectedMacroToEditor();
    }

    private void LoadSelectedMacroToEditor()
    {
        _workingMacroSteps.Clear();
        if (LstMacros.SelectedItem is MacroListItem item)
        {
            var m = _appState.Macros.FirstOrDefault(x => x.Id == item.Id);
            if (m != null)
            {
                TxtMacroName.Text = m.Name;
                TxtMacroRepeat.Text = m.RepeatCount.ToString();
                foreach (var s in m.Steps)
                {
                    _workingMacroSteps.Add(new MacroActionStep
                    {
                        HidKeyCode = s.HidKeyCode,
                        IsKeyUp = s.IsKeyUp,
                        DelayMs = s.DelayMs
                    });
                }
            }
        }
        RefreshWorkingMacroStepsUi();
    }

    private void RefreshWorkingMacroStepsUi()
    {
        int prevSel = LstMacroSteps.SelectedIndex;
        LstMacroSteps.Items.Clear();
        for (int i = 0; i < _workingMacroSteps.Count; i++)
        {
            var s = _workingMacroSteps[i];
            string dir = s.IsKeyUp ? "↑ 抬起 (Up)  " : "↓ 按下 (Down)";
            string name = KeyboardLayoutCatalog.GetHidCodeName(s.HidKeyCode);
            LstMacroSteps.Items.Add($"#{i + 1:00}  {dir}  [{name,-16}] (0x{s.HidKeyCode:X2})   延时: {s.DelayMs} ms");
        }
        if (prevSel >= 0 && prevSel < LstMacroSteps.Items.Count)
            LstMacroSteps.SelectedIndex = prevSel;

        TxtMacroStepCount.Text = $"{_workingMacroSteps.Count} / {AjazzProtocol.MaxMacroActions} 动作";
    }

    private void BtnNewMacro_Click(object sender, RoutedEventArgs e)
    {
        var m = new MacroDefinition { Name = $"自定义宏 {_appState.Macros.Count + 1}", RepeatCount = 1 };
        _appState.Macros.Add(m);
        ConfigStore.Save(_appState);
        RefreshMacroListUi();
        LstMacros.SelectedIndex = LstMacros.Items.Count - 1;
    }

    private void BtnDeleteMacro_Click(object sender, RoutedEventArgs e)
    {
        if (LstMacros.SelectedItem is not MacroListItem item) return;
        _appState.Macros.RemoveAll(m => m.Id == item.Id);
        ConfigStore.Save(_appState);
        RefreshMacroListUi();
    }

    private void BtnToggleRecordMacro_Click(object sender, RoutedEventArgs e)
    {
        if (_captureMode == CaptureTarget.MacroRecording)
        {
            StopMacroRecording();
        }
        else
        {
            _captureMode = CaptureTarget.MacroRecording;
            _macroRecStopwatch.Restart();
            BtnToggleRecordMacro.Content = "⏹ 停止录制";
            ShowBanner("🔴 正在录制宏：请直接敲击键盘，完成后点击「⏹ 停止录制」。", isWarning: true);
        }
    }

    private void StopMacroRecording()
    {
        _captureMode = CaptureTarget.None;
        _macroRecStopwatch.Stop();
        BtnToggleRecordMacro.Content = "⏺ 开始实时录制按键";
        ShowBanner("已停止录制，请点击右下角「💾 保存宏并更新关联按键」保存更改。", isWarning: false);
    }

    private void BtnAddMacroStep_Click(object sender, RoutedEventArgs e)
    {
        if (CmbMacroStepKey.SelectedItem is not HidKeyListItem keyItem) return;
        if (!int.TryParse(TxtMacroStepDelay.Text, out int delay)) delay = 15;
        delay = Math.Clamp(delay, 10, 31000);

        int mode = CmbMacroStepMode.SelectedIndex;
        if (mode == 0)
        {
            if (_workingMacroSteps.Count + 2 > AjazzProtocol.MaxMacroActions) return;
            _workingMacroSteps.Add(new MacroActionStep { HidKeyCode = keyItem.Code, IsKeyUp = false, DelayMs = delay });
            _workingMacroSteps.Add(new MacroActionStep { HidKeyCode = keyItem.Code, IsKeyUp = true, DelayMs = delay });
        }
        else
        {
            if (_workingMacroSteps.Count + 1 > AjazzProtocol.MaxMacroActions) return;
            _workingMacroSteps.Add(new MacroActionStep { HidKeyCode = keyItem.Code, IsKeyUp = mode == 2, DelayMs = delay });
        }

        RefreshWorkingMacroStepsUi();
    }

    private void BtnMoveStepUp_Click(object sender, RoutedEventArgs e)
    {
        int idx = LstMacroSteps.SelectedIndex;
        if (idx <= 0) return;
        (_workingMacroSteps[idx - 1], _workingMacroSteps[idx]) = (_workingMacroSteps[idx], _workingMacroSteps[idx - 1]);
        LstMacroSteps.SelectedIndex = idx - 1;
        RefreshWorkingMacroStepsUi();
    }

    private void BtnMoveStepDown_Click(object sender, RoutedEventArgs e)
    {
        int idx = LstMacroSteps.SelectedIndex;
        if (idx < 0 || idx >= _workingMacroSteps.Count - 1) return;
        (_workingMacroSteps[idx + 1], _workingMacroSteps[idx]) = (_workingMacroSteps[idx], _workingMacroSteps[idx + 1]);
        LstMacroSteps.SelectedIndex = idx + 1;
        RefreshWorkingMacroStepsUi();
    }

    private void BtnDeleteStep_Click(object sender, RoutedEventArgs e)
    {
        int idx = LstMacroSteps.SelectedIndex;
        if (idx < 0 || idx >= _workingMacroSteps.Count) return;
        _workingMacroSteps.RemoveAt(idx);
        RefreshWorkingMacroStepsUi();
    }

    private void BtnClearSteps_Click(object sender, RoutedEventArgs e)
    {
        _workingMacroSteps.Clear();
        RefreshWorkingMacroStepsUi();
    }

    private async void BtnSaveMacro_Click(object sender, RoutedEventArgs e)
    {
        if (_captureMode == CaptureTarget.MacroRecording)
            StopMacroRecording();

        if (LstMacros.SelectedItem is not MacroListItem item) return;
        var m = _appState.Macros.FirstOrDefault(x => x.Id == item.Id);
        if (m == null) return;

        string newName = TxtMacroName.Text.Trim();
        if (!string.IsNullOrEmpty(newName))
            m.Name = newName;

        if (!byte.TryParse(TxtMacroRepeat.Text, out byte rep) || rep == 0)
            rep = 1;
        m.RepeatCount = rep;
        m.Steps = _workingMacroSteps.Select(s => new MacroActionStep
        {
            HidKeyCode = s.HidKeyCode,
            IsKeyUp = s.IsKeyUp,
            DelayMs = s.DelayMs
        }).ToList();

        // Update labels on any bound keys in active profile and re-sync them
        var boundKeys = ActiveProfile.Bindings
            .Where(b => b.Kind == KeyBindingKind.HardwareMacro && b.MacroId == m.Id)
            .ToList();

        foreach (var b in boundKeys)
            b.DisplayLabel = $"宏:{m.Name}";

        ConfigStore.Save(_appState);
        RefreshMacroListUi();
        RefreshKeyboardVisualStyle();

        if (boundKeys.Count > 0)
        {
            var items = boundKeys.Select(b =>
            {
                var kSpec = KeyboardLayoutCatalog.Keys.FirstOrDefault(k => k.HidCode == b.SrcKeyCode);
                return ProfilePacketBuilder.BuildKeyBindingSyncItem(b, kSpec?.TopLegend ?? $"0x{b.SrcKeyCode:X2}", _appState.Macros);
            });
            var (sent, msg) = await _hidService.EnqueueBatchAndSyncAsync(items, $"宏「{m.Name}」关联的 {boundKeys.Count} 个按键");
            ShowBanner(msg, isWarning: !sent);
        }
        else
        {
            ShowBanner($"✅ 宏「{m.Name}」已保存（共 {m.Steps.Count} 步），现在可在「键位映射」中将其绑定到任意按键。", isWarning: false);
        }
    }

    // ==================== Hardware Settings & Diagnostics ====================

    private async void BtnApplySleep_Click(object sender, RoutedEventArgs e)
    {
        byte level = (byte)Math.Clamp(CmbSleepTimeout.SelectedIndex + 1, 1, 4);
        ActiveProfile.SleepTimeoutLevel = level;
        ConfigStore.Save(_appState);

        var item = ProfilePacketBuilder.BuildSleepSyncItem(level);
        var (sent, msg) = await _hidService.EnqueueAndSyncAsync(item);
        ShowBanner(msg, isWarning: !sent);
    }

    private async void BtnApplyDebounce_Click(object sender, RoutedEventArgs e)
    {
        byte level = (byte)Math.Clamp(CmbDebounce.SelectedIndex + 1, 1, 3);
        ActiveProfile.DebounceLevel = level;
        ConfigStore.Save(_appState);

        var item = ProfilePacketBuilder.BuildDebounceSyncItem(level);
        var (sent, msg) = await _hidService.EnqueueAndSyncAsync(item);
        ShowBanner(msg, isWarning: !sent);
    }

    private void ChkCloseToTray_Click(object sender, RoutedEventArgs e)
    {
        _appState.CloseToTray = ChkCloseToTray.IsChecked == true;
        ConfigStore.Save(_appState);
    }

    private async void BtnFactoryReset_Click(object sender, RoutedEventArgs e)
    {
        var res = System.Windows.MessageBox.Show(
            "确定要向键盘发送 0x0F 恢复出厂默认指令，并清除当前方案的自定义改键吗？",
            "恢复出厂设置确认",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (res != MessageBoxResult.Yes) return;

        ActiveProfile.Bindings.Clear();
        ActiveProfile.FnLocked = false;
        ActiveProfile.SleepTimeoutLevel = 2;
        ActiveProfile.DebounceLevel = 1;
        ConfigStore.Save(_appState);
        LoadActiveProfileToUi();
        SelectPhysicalKey(_selectedKey);

        var resetItem = ProfilePacketBuilder.BuildFactoryResetSyncItem();
        var (sent, msg) = await _hidService.EnqueueAndSyncAsync(resetItem);
        ShowBanner(msg, isWarning: !sent);
    }

    private void BtnCopyLog_Click(object sender, RoutedEventArgs e)
    {
        System.Windows.Clipboard.SetText(TxtProtocolLog.Text);
        ShowBanner("已复制通信诊断日志到剪贴板。", isWarning: false);
    }

    private void BtnClearLog_Click(object sender, RoutedEventArgs e)
    {
        _logBuilder.Clear();
        TxtProtocolLog.Clear();
    }

    // ==================== Live Status & Logging Updates ====================

    private void OnHidLogMessage(string line)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_logBuilder.Length > 24000)
                _logBuilder.Remove(0, 8000);
            _logBuilder.AppendLine(line);
            TxtProtocolLog.Text = _logBuilder.ToString();
            TxtProtocolLog.ScrollToEnd();
        });
    }

    private void OnHidStatusChanged(HidStatusSnapshot snap)
    {
        Dispatcher.BeginInvoke(() => UpdateStatusUi(snap));
    }

    private void UpdateStatusUi(HidStatusSnapshot snap)
    {
        _lastSnapshot = snap;
        TxtStatusHeadline.Text = snap.StatusHeadline;
        TxtStatusDetail.Text = snap.StatusDetail;

        StatusDot.Fill = snap.OnlineState switch
        {
            DeviceOnlineState.OnlineAwake => new SolidColorBrush(Color.FromRgb(34, 197, 94)),
            DeviceOnlineState.ReceiverSleeping => new SolidColorBrush(Color.FromRgb(245, 158, 11)),
            _ => new SolidColorBrush(Color.FromRgb(148, 163, 184))
        };

        if (snap.BatteryPercent.HasValue)
        {
            int pct = Math.Clamp(snap.BatteryPercent.Value, 0, 100);
            TxtBatteryPercent.Text = $"{pct}%";
            BatteryFillBar.Width = Math.Max(4, 60.0 * pct / 100.0);
            BatteryFillBar.Background = pct <= 20
                ? new SolidColorBrush(Color.FromRgb(239, 68, 68))
                : (snap.IsBatteryCached
                    ? new SolidColorBrush(Color.FromRgb(245, 158, 11))
                    : new SolidColorBrush(Color.FromRgb(34, 197, 94)));
        }
        else
        {
            TxtBatteryPercent.Text = "--%";
            BatteryFillBar.Width = 0;
        }

        if (snap.OnlineState == DeviceOnlineState.OnlineAwake)
        {
            TxtBatteryTag.Text = snap.Transport == ConnectionTransport.UsbWired ? "USB 实时" : "2.4G 实时";
            TxtBatteryTag.Foreground = new SolidColorBrush(Color.FromRgb(134, 239, 172));
            BatteryStateBadge.Background = new SolidColorBrush(Color.FromRgb(6, 78, 59));
        }
        else if (snap.OnlineState == DeviceOnlineState.ReceiverSleeping)
        {
            TxtBatteryTag.Text = "休眠缓存";
            TxtBatteryTag.Foreground = new SolidColorBrush(Color.FromRgb(253, 230, 138));
            BatteryStateBadge.Background = new SolidColorBrush(Color.FromRgb(69, 26, 3));
        }
        else
        {
            TxtBatteryTag.Text = "离线缓存";
            TxtBatteryTag.Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184));
            BatteryStateBadge.Background = new SolidColorBrush(Color.FromRgb(30, 41, 59));
        }

        TxtBatteryTime.Text = snap.LastBatteryRefreshLocal.HasValue
            ? $"更新于 {snap.LastBatteryRefreshLocal.Value:HH:mm:ss}"
            : "";

        TxtPendingCounter.Text = snap.PendingSyncCount > 0
            ? $"⏳ 待唤醒同步: {snap.PendingSyncCount} 项"
            : "";

        BtnSyncAll.Content = snap.PendingSyncCount > 0
            ? $"⚡ 全量同步 ({snap.PendingSyncCount} 待发)"
            : "⚡ 全量同步到键盘";

        UpdateTrayIconVisual(snap.BatteryPercent, snap.OnlineState);
    }

    private void ShowBanner(string message, bool isWarning)
    {
        TxtBannerMessage.Text = message;
        if (isWarning)
        {
            FeedbackBanner.Background = new SolidColorBrush(Color.FromRgb(69, 26, 3));
            FeedbackBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(217, 119, 6));
            TxtBannerMessage.Foreground = new SolidColorBrush(Color.FromRgb(254, 243, 199));
        }
        else
        {
            FeedbackBanner.Background = new SolidColorBrush(Color.FromRgb(23, 37, 84));
            FeedbackBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(29, 78, 216));
            TxtBannerMessage.Foreground = new SolidColorBrush(Color.FromRgb(219, 234, 254));
        }
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_forceExit && _appState.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            _trayIcon?.ShowBalloonTip(
                1500,
                "AJAZZ QS87 独立驱动",
                "已最小化到系统托盘，鼠标悬停托盘图标即可随时查看电池电量。",
                System.Windows.Forms.ToolTipIcon.Info);
            return;
        }

        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        if (_currentTrayHIcon != IntPtr.Zero)
        {
            DestroyIcon(_currentTrayHIcon);
            _currentTrayHIcon = IntPtr.Zero;
        }
        _trayAvatarBitmap?.Dispose();
        _hidService.Dispose();
    }
}
