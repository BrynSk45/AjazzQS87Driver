using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using AjazzQS87Driver.Protocol;

namespace AjazzQS87Driver.Models;

public sealed record PhysicalKeySpec(
    int Index,
    byte HidCode,
    string TopLegend,
    string SubLegend,
    double X,
    double Y,
    double Width,
    double Height,
    bool FnLayerDisabled = false,
    string? FnReservedHint = null);

public sealed record ActionOption(
    string Category,
    string Title,
    KeyBindingKind Kind,
    byte TargetCode = 0,
    ModifierFlags Modifiers = ModifierFlags.None,
    byte[]? ChordKeys = null);

public static class KeyboardLayoutCatalog
{
    public const double CanvasWidth = 602;
    public const double CanvasHeight = 258;

    /// <summary>
    /// Exact 88-key layout of AJAZZ QS87 Three-Mode Non-Backlit (kb-k600t),
    /// with 2-3px overlapping rects in the vendor XML cleaned up for crisp rendering.
    /// </summary>
    public static readonly IReadOnlyList<PhysicalKeySpec> Keys = new List<PhysicalKeySpec>
    {
        // Row 0: Esc, F1..F12, F13(K45), PrtSc, ScrLk, Pause
        new(0,  0x29, "Esc", "",      18, 16, 30, 30, true, "Fn+Esc：恢复默认/灯效快捷键（硬件保留）"),
        new(1,  0x3A, "F1", "",       58, 16, 29, 30),
        new(2,  0x3B, "F2", "",       89, 16, 29, 30),
        new(3,  0x3C, "F3", "",      120, 16, 29, 30),
        new(4,  0x3D, "F4", "",      151, 16, 29, 30),
        new(5,  0x3E, "F5", "",      189, 16, 29, 30),
        new(6,  0x3F, "F6", "",      220, 16, 29, 30),
        new(7,  0x40, "F7", "",      251, 16, 29, 30),
        new(8,  0x41, "F8", "",      282, 16, 29, 30),
        new(9,  0x42, "F9", "",      320, 16, 29, 30),
        new(10, 0x43, "F10", "",     351, 16, 29, 30),
        new(11, 0x44, "F11", "",     382, 16, 29, 30),
        new(12, 0x45, "F12", "",     413, 16, 29, 30),
        new(13, 0x64, "F13", "K45",  451, 16, 30, 30),
        new(14, 0x46, "PrtSc", "",   492, 16, 30, 30),
        new(15, 0x47, "ScrLk", "",   524, 16, 30, 30),
        new(16, 0x48, "Pause", "",   556, 16, 30, 30),

        // Row 1: Number row + Ins/Home/PgUp
        new(17, 0x35, "` ~", "",      18, 56, 29, 30),
        new(18, 0x1E, "1 !", "",      49, 56, 29, 30),
        new(19, 0x1F, "2 @", "",      80, 56, 29, 30),
        new(20, 0x20, "3 #", "",     111, 56, 29, 30),
        new(21, 0x21, "4 $", "",     142, 56, 29, 30),
        new(22, 0x22, "5 %", "",     173, 56, 29, 30),
        new(23, 0x23, "6 ^", "",     204, 56, 29, 30),
        new(24, 0x24, "7 &", "",     235, 56, 29, 30),
        new(25, 0x25, "8 *", "",     266, 56, 29, 30),
        new(26, 0x26, "9 (", "",     297, 56, 29, 30),
        new(27, 0x27, "0 )", "",     328, 56, 29, 30),
        new(28, 0x2D, "- _", "",     359, 56, 29, 30),
        new(29, 0x2E, "= +", "",     390, 56, 29, 30),
        new(30, 0x2A, "Backspace", "", 421, 56, 60, 30),
        new(31, 0x49, "Ins", "",     492, 56, 30, 30),
        new(32, 0x4A, "Home", "",    524, 56, 30, 30),
        new(33, 0x4B, "PgUp", "",    556, 56, 30, 30),

        // Row 2: Tab + QWERTY + Del/End/PgDn
        new(34, 0x2B, "Tab", "",      18, 90, 44, 30),
        new(35, 0x14, "Q", "BT1",     64, 90, 29, 30, true, "Fn+Q：蓝牙通道 1 切换/配对（硬件保留）"),
        new(36, 0x1A, "W", "BT2",     95, 90, 29, 30, true, "Fn+W：蓝牙通道 2 切换/配对（硬件保留）"),
        new(37, 0x08, "E", "BT3",    126, 90, 29, 30, true, "Fn+E：蓝牙通道 3 切换/配对（硬件保留）"),
        new(38, 0x15, "R", "2.4G",   157, 90, 29, 30, true, "Fn+R：2.4G 无线模式切换/配对（硬件保留）"),
        new(39, 0x17, "T", "",       188, 90, 29, 30),
        new(40, 0x1C, "Y", "",       219, 90, 29, 30),
        new(41, 0x18, "U", "",       250, 90, 29, 30),
        new(42, 0x0C, "I", "",       281, 90, 29, 30),
        new(43, 0x12, "O", "",       312, 90, 29, 30),
        new(44, 0x13, "P", "",       343, 90, 29, 30),
        new(45, 0x2F, "[ {", "",     374, 90, 29, 30),
        new(46, 0x30, "] }", "",     405, 90, 29, 30),
        new(47, 0x31, "\\ |", "",    436, 90, 45, 30),
        new(48, 0x4C, "Del", "",     492, 90, 30, 30, true, "Fn+Del：硬件功能保留"),
        new(49, 0x4D, "End", "",     524, 90, 30, 30),
        new(50, 0x4E, "PgDn", "",    556, 90, 30, 30),

        // Row 3: CapsLock + ASDF + Enter
        new(51, 0x39, "Caps", "",     18, 124, 52, 30),
        new(52, 0x04, "A", "",        72, 124, 29, 30),
        new(53, 0x16, "S", "",       103, 124, 29, 30),
        new(54, 0x07, "D", "",       134, 124, 29, 30),
        new(55, 0x09, "F", "",       165, 124, 29, 30),
        new(56, 0x0A, "G", "",       196, 124, 29, 30),
        new(57, 0x0B, "H", "",       227, 124, 29, 30),
        new(58, 0x0D, "J", "",       258, 124, 29, 30),
        new(59, 0x0E, "K", "",       289, 124, 29, 30),
        new(60, 0x0F, "L", "",       320, 124, 29, 30),
        new(61, 0x33, "; :", "",     351, 124, 29, 30),
        new(62, 0x34, "' \"", "",    382, 124, 29, 30),
        new(63, 0x28, "Enter", "",   413, 124, 68, 30),

        // Row 4: LShift + ZXCV + RShift + Up
        new(64, 0xE1, "LShift", "",   18, 158, 68, 30),
        new(65, 0x1D, "Z", "",        88, 158, 29, 30),
        new(66, 0x1B, "X", "",       119, 158, 29, 30),
        new(67, 0x06, "C", "",       150, 158, 29, 30),
        new(68, 0x19, "V", "",       181, 158, 29, 30),
        new(69, 0x05, "B", "",       212, 158, 29, 30),
        new(70, 0x11, "N", "",       243, 158, 29, 30),
        new(71, 0x10, "M", "",       274, 158, 29, 30),
        new(72, 0x36, ", <", "",     305, 158, 29, 30),
        new(73, 0x37, ". >", "",     336, 158, 29, 30),
        new(74, 0x38, "/ ?", "",     367, 158, 29, 30),
        new(75, 0xE5, "RShift", "",  398, 158, 83, 30),
        new(76, 0x52, "↑", "",       524, 158, 30, 30, true, "Fn+↑：硬件系统控制保留"),

        // Row 5: Bottom modifiers + Space + Left/Down/Right
        new(77, 0xE0, "LCtrl", "",    18, 192, 38, 30),
        new(78, 0xE3, "Win", "",      58, 192, 38, 30, true, "Fn+Win：锁定/解锁 Win 键（硬件保留）"),
        new(79, 0xE2, "LAlt", "",     98, 192, 38, 30),
        new(80, 0x2C, "Space", "",   138, 192, 188, 30, true, "Fn+Space：长按 3 秒恢复出厂设置（硬件保留）"),
        new(81, 0xE6, "RAlt", "",    328, 192, 36, 30),
        new(82, 0xAF, "Fn", "",      366, 192, 36, 30, true, "Fn 层切换键"),
        new(83, 0x65, "Menu", "",    404, 192, 37, 30),
        new(84, 0xE4, "RCtrl", "",   443, 192, 38, 30),
        new(85, 0x50, "←", "",       492, 192, 30, 30, true, "Fn+←：硬件系统控制保留"),
        new(86, 0x51, "↓", "",       524, 192, 30, 30, true, "Fn+↓：硬件系统控制保留"),
        new(87, 0x4F, "→", "",       556, 192, 30, 30, true, "Fn+→：硬件系统控制保留")
    };

    /// <summary>
    /// Firmware-supported Multimedia, System, and Browser codes (0xE8..0xF9) verified from DeviceDriver.exe 0x434058.
    /// Fixes CustomKeyDlg Bug A & Bug C where wrong values (1..8 or SQLite row IDs) were sent instead!
    /// </summary>
    public static readonly IReadOnlyList<ActionOption> MediaAndSystemOptions = new List<ActionOption>
    {
        new("多媒体控制", "音量 + (Volume Up)",       KeyBindingKind.MediaOrSystem, 0xEA),
        new("多媒体控制", "音量 - (Volume Down)",     KeyBindingKind.MediaOrSystem, 0xE9),
        new("多媒体控制", "静音切换 (Mute)",          KeyBindingKind.MediaOrSystem, 0xEB),
        new("多媒体控制", "播放 / 暂停 (Play/Pause)", KeyBindingKind.MediaOrSystem, 0xEE),
        new("多媒体控制", "上一曲 (Prev Track)",      KeyBindingKind.MediaOrSystem, 0xED),
        new("多媒体控制", "下一曲 (Next Track)",      KeyBindingKind.MediaOrSystem, 0xEF),
        new("多媒体控制", "停止播放 (Stop)",          KeyBindingKind.MediaOrSystem, 0xEC),
        new("多媒体控制", "打开播放器 (Media Player)",KeyBindingKind.MediaOrSystem, 0xE8),

        new("系统快捷工具", "计算器 (Calculator)",        KeyBindingKind.MediaOrSystem, 0xF2),
        new("系统快捷工具", "我的电脑 / 资源管理器",      KeyBindingKind.MediaOrSystem, 0xF9),
        new("系统快捷工具", "默认邮箱 (Mail)",            KeyBindingKind.MediaOrSystem, 0xF0),

        new("浏览器控制", "浏览器主页 (Home)",      KeyBindingKind.MediaOrSystem, 0xF1),
        new("浏览器控制", "网页刷新 (Refresh)",     KeyBindingKind.MediaOrSystem, 0xF6),
        new("浏览器控制", "网页后退 (Back)",        KeyBindingKind.MediaOrSystem, 0xF3),
        new("浏览器控制", "网页前进 (Forward)",     KeyBindingKind.MediaOrSystem, 0xF4),
        new("浏览器控制", "网页停止加载 (Stop)",    KeyBindingKind.MediaOrSystem, 0xF5),
        new("浏览器控制", "网页收藏夹 (Favorites)", KeyBindingKind.MediaOrSystem, 0xF8),
        new("浏览器控制", "网页搜索 (Search)",      KeyBindingKind.MediaOrSystem, 0xF7)
    };

    /// <summary>
    /// Hardware onboard shortcut presets (encoded via 3-packet 0x00..0x02 sequence, works on any PC without driver running!).
    /// </summary>
    public static readonly IReadOnlyList<ActionOption> ShortcutPresets = new List<ActionOption>
    {
        new("编辑快捷键", "复制 (Ctrl + C)",       KeyBindingKind.ModifierCombo, 0, ModifierFlags.Ctrl, new byte[] { 0x06 }),
        new("编辑快捷键", "粘贴 (Ctrl + V)",       KeyBindingKind.ModifierCombo, 0, ModifierFlags.Ctrl, new byte[] { 0x19 }),
        new("编辑快捷键", "剪切 (Ctrl + X)",       KeyBindingKind.ModifierCombo, 0, ModifierFlags.Ctrl, new byte[] { 0x1B }),
        new("编辑快捷键", "全选 (Ctrl + A)",       KeyBindingKind.ModifierCombo, 0, ModifierFlags.Ctrl, new byte[] { 0x04 }),
        new("编辑快捷键", "撤销 (Ctrl + Z)",       KeyBindingKind.ModifierCombo, 0, ModifierFlags.Ctrl, new byte[] { 0x1D }),
        new("编辑快捷键", "重做 (Ctrl + Y)",       KeyBindingKind.ModifierCombo, 0, ModifierFlags.Ctrl, new byte[] { 0x1C }),
        new("编辑快捷键", "保存 (Ctrl + S)",       KeyBindingKind.ModifierCombo, 0, ModifierFlags.Ctrl, new byte[] { 0x16 }),
        new("编辑快捷键", "查找 (Ctrl + F)",       KeyBindingKind.ModifierCombo, 0, ModifierFlags.Ctrl, new byte[] { 0x09 }),

        new("Windows 系统", "系统截图 (Win + Shift + S)", KeyBindingKind.ModifierCombo, 0, ModifierFlags.Win | ModifierFlags.Shift, new byte[] { 0x16 }),
        new("Windows 系统", "显示桌面 (Win + D)",         KeyBindingKind.ModifierCombo, 0, ModifierFlags.Win, new byte[] { 0x07 }),
        new("Windows 系统", "锁定电脑 (Win + L)",         KeyBindingKind.ModifierCombo, 0, ModifierFlags.Win, new byte[] { 0x0F }),
        new("Windows 系统", "任务视图 (Win + Tab)",       KeyBindingKind.ModifierCombo, 0, ModifierFlags.Win, new byte[] { 0x2B }),
        new("Windows 系统", "剪贴板历史 (Win + V)",       KeyBindingKind.ModifierCombo, 0, ModifierFlags.Win, new byte[] { 0x19 }),
        new("Windows 系统", "切换窗口 (Alt + Tab)",       KeyBindingKind.ModifierCombo, 0, ModifierFlags.Alt, new byte[] { 0x2B }),
        new("Windows 系统", "关闭当前窗口 (Alt + F4)",    KeyBindingKind.ModifierCombo, 0, ModifierFlags.Alt, new byte[] { 0x3D }),
        new("Windows 系统", "任务管理器 (Ctrl+Shift+Esc)",KeyBindingKind.ModifierCombo, 0, ModifierFlags.Ctrl | ModifierFlags.Shift, new byte[] { 0x29 }),
        new("Windows 系统", "窗口最大化 (Alt+Space+X)",   KeyBindingKind.ModifierCombo, 0, ModifierFlags.Alt, new byte[] { 0x2C, 0x1B }),
        new("Windows 系统", "窗口最小化 (Alt+Space+N)",   KeyBindingKind.ModifierCombo, 0, ModifierFlags.Alt, new byte[] { 0x2C, 0x11 })
    };

    /// <summary>
    /// Standard USB HID Keyboard usages selectable as single-key targets or combo chord keys.
    /// </summary>
    public static readonly IReadOnlyList<(byte Code, string Group, string Name)> StandardHidKeys = new List<(byte, string, string)>
    {
        // Letters
        (0x04, "字母键", "A"), (0x05, "字母键", "B"), (0x06, "字母键", "C"), (0x07, "字母键", "D"),
        (0x08, "字母键", "E"), (0x09, "字母键", "F"), (0x0A, "字母键", "G"), (0x0B, "字母键", "H"),
        (0x0C, "字母键", "I"), (0x0D, "字母键", "J"), (0x0E, "字母键", "K"), (0x0F, "字母键", "L"),
        (0x10, "字母键", "M"), (0x11, "字母键", "N"), (0x12, "字母键", "O"), (0x13, "字母键", "P"),
        (0x14, "字母键", "Q"), (0x15, "字母键", "R"), (0x16, "字母键", "S"), (0x17, "字母键", "T"),
        (0x18, "字母键", "U"), (0x19, "字母键", "V"), (0x1A, "字母键", "W"), (0x1B, "字母键", "X"),
        (0x1C, "字母键", "Y"), (0x1D, "字母键", "Z"),

        // Top row numbers
        (0x1E, "主键盘数字", "1 !"), (0x1F, "主键盘数字", "2 @"), (0x20, "主键盘数字", "3 #"),
        (0x21, "主键盘数字", "4 $"), (0x22, "主键盘数字", "5 %"), (0x23, "主键盘数字", "6 ^"),
        (0x24, "主键盘数字", "7 &"), (0x25, "主键盘数字", "8 *"), (0x26, "主键盘数字", "9 ("),
        (0x27, "主键盘数字", "0 )"),

        // Function keys F1..F24
        (0x3A, "F 功能键", "F1"),  (0x3B, "F 功能键", "F2"),  (0x3C, "F 功能键", "F3"),  (0x3D, "F 功能键", "F4"),
        (0x3E, "F 功能键", "F5"),  (0x3F, "F 功能键", "F6"),  (0x40, "F 功能键", "F7"),  (0x41, "F 功能键", "F8"),
        (0x42, "F 功能键", "F9"),  (0x43, "F 功能键", "F10"), (0x44, "F 功能键", "F11"), (0x45, "F 功能键", "F12"),
        (0x68, "F 功能键", "F13 (标准 0x68)"), (0x69, "F 功能键", "F14"), (0x6A, "F 功能键", "F15"), (0x6B, "F 功能键", "F16"),
        (0x6C, "F 功能键", "F17"), (0x6D, "F 功能键", "F18"), (0x6E, "F 功能键", "F19"), (0x6F, "F 功能键", "F20"),
        (0x70, "F 功能键", "F21"), (0x71, "F 功能键", "F22"), (0x72, "F 功能键", "F23"), (0x73, "F 功能键", "F24"),

        // Control & Navigation
        (0x28, "控制与编辑", "Enter (回车)"), (0x29, "控制与编辑", "Esc"), (0x2A, "控制与编辑", "Backspace (退格)"),
        (0x2B, "控制与编辑", "Tab"), (0x2C, "控制与编辑", "Space (空格)"), (0x39, "控制与编辑", "CapsLock"),
        (0x46, "控制与编辑", "PrintScreen"), (0x47, "控制与编辑", "ScrollLock"), (0x48, "控制与编辑", "Pause"),
        (0x49, "控制与编辑", "Insert"), (0x4A, "控制与编辑", "Home"), (0x4B, "控制与编辑", "PageUp"),
        (0x4C, "控制与编辑", "Delete"), (0x4D, "控制与编辑", "End"),  (0x4E, "控制与编辑", "PageDown"),
        (0x52, "控制与编辑", "↑ (Up)"), (0x51, "控制与编辑", "↓ (Down)"), (0x50, "控制与编辑", "← (Left)"), (0x4F, "控制与编辑", "→ (Right)"),

        // Symbols
        (0x35, "符号标点", "` ~"), (0x2D, "符号标点", "- _"), (0x2E, "符号标点", "= +"),
        (0x2F, "符号标点", "[ {"), (0x30, "符号标点", "] }"), (0x31, "符号标点", "\\ |"),
        (0x64, "符号标点", "K45 / Non-US \\ (0x64)"),
        (0x33, "符号标点", "; :"), (0x34, "符号标点", "' \""),
        (0x36, "符号标点", ", <"), (0x37, "符号标点", ". >"), (0x38, "符号标点", "/ ?"),

        // Numpad (great for TKL keyboards!)
        (0x53, "数字小键盘", "NumLock"), (0x54, "数字小键盘", "Num /"), (0x55, "数字小键盘", "Num *"), (0x56, "数字小键盘", "Num -"),
        (0x57, "数字小键盘", "Num +"),   (0x58, "数字小键盘", "Num Enter"), (0x63, "数字小键盘", "Num ."),
        (0x62, "数字小键盘", "Num 0"),   (0x59, "数字小键盘", "Num 1"), (0x5A, "数字小键盘", "Num 2"), (0x5B, "数字小键盘", "Num 3"),
        (0x5C, "数字小键盘", "Num 4"),   (0x5D, "数字小键盘", "Num 5"), (0x5E, "数字小键盘", "Num 6"),
        (0x5F, "数字小键盘", "Num 7"),   (0x60, "数字小键盘", "Num 8"), (0x61, "数字小键盘", "Num 9"),

        // Modifiers
        (0xE0, "修饰键", "Left Ctrl"),  (0xE1, "修饰键", "Left Shift"), (0xE2, "修饰键", "Left Alt"),  (0xE3, "修饰键", "Left Win"),
        (0xE4, "修饰键", "Right Ctrl"), (0xE5, "修饰键", "Right Shift"),(0xE6, "修饰键", "Right Alt"), (0xE7, "修饰键", "Right Win"),
        (0x65, "修饰键", "Menu / App"), (0xAF, "修饰键", "Fn")
    };

    private static readonly Dictionary<byte, string> CodeNameLookup = BuildCodeNameLookup();

    private static Dictionary<byte, string> BuildCodeNameLookup()
    {
        var map = new Dictionary<byte, string> { [0x00] = "禁用" };
        foreach (var (code, _, name) in StandardHidKeys)
            map[code] = name;
        foreach (var opt in MediaAndSystemOptions)
            map[opt.TargetCode] = opt.Title.Split('(')[0].Trim();
        return map;
    }

    public static string GetHidCodeName(byte code) =>
        CodeNameLookup.TryGetValue(code, out var name) ? name : $"0x{code:X2}";

    public static bool TryMapWpfKeyToHid(Key wpfKey, out byte hidCode)
    {
        hidCode = wpfKey switch
        {
            >= Key.A and <= Key.Z => (byte)(0x04 + (wpfKey - Key.A)),
            Key.D1 => 0x1E, Key.D2 => 0x1F, Key.D3 => 0x20, Key.D4 => 0x21, Key.D5 => 0x22,
            Key.D6 => 0x23, Key.D7 => 0x24, Key.D8 => 0x25, Key.D9 => 0x26, Key.D0 => 0x27,
            Key.Return => 0x28, Key.Escape => 0x29, Key.Back => 0x2A, Key.Tab => 0x2B, Key.Space => 0x2C,
            Key.OemMinus => 0x2D, Key.OemPlus => 0x2E, Key.OemOpenBrackets => 0x2F, Key.OemCloseBrackets => 0x30,
            Key.Oem5 => 0x31, Key.Oem1 => 0x33, Key.OemQuotes => 0x34, Key.Oem3 => 0x35,
            Key.OemComma => 0x36, Key.OemPeriod => 0x37, Key.OemQuestion => 0x38, Key.CapsLock => 0x39,
            >= Key.F1 and <= Key.F12 => (byte)(0x3A + (wpfKey - Key.F1)),
            >= Key.F13 and <= Key.F24 => (byte)(0x68 + (wpfKey - Key.F13)),
            Key.Snapshot => 0x46, Key.Scroll => 0x47, Key.Pause => 0x48,
            Key.Insert => 0x49, Key.Home => 0x4A, Key.PageUp => 0x4B,
            Key.Delete => 0x4C, Key.End => 0x4D, Key.PageDown => 0x4E,
            Key.Right => 0x4F, Key.Left => 0x50, Key.Down => 0x51, Key.Up => 0x52,
            Key.NumLock => 0x53, Key.Divide => 0x54, Key.Multiply => 0x55, Key.Subtract => 0x56,
            Key.Add => 0x57, Key.Decimal => 0x63, Key.NumPad0 => 0x62,
            >= Key.NumPad1 and <= Key.NumPad9 => (byte)(0x59 + (wpfKey - Key.NumPad1)),
            Key.OemBackslash => 0x64,
            Key.Apps => 0x65,
            Key.LeftCtrl => 0xE0, Key.LeftShift => 0xE1, Key.LeftAlt => 0xE2, Key.LWin => 0xE3,
            Key.RightCtrl => 0xE4, Key.RightShift => 0xE5, Key.RightAlt => 0xE6, Key.RWin => 0xE7,
            _ => (byte)0
        };
        return hidCode != 0;
    }
}
