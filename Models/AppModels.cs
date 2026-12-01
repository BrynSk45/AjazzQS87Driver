using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using AjazzQS87Driver.Protocol;

namespace AjazzQS87Driver.Models;

public enum AppThemeMode
{
    System = 0,
    Light = 1,
    Dark = 2
}

public enum KeyBindingKind
{
    Default = 0,
    Disabled = 1,
    SingleKey = 2,
    MediaOrSystem = 3,
    ModifierCombo = 4,
    HardwareMacro = 5
}

public sealed class KeyBindingConfig
{
    public byte Layer { get; set; } = 1; // 1 = Top, 2 = Fn
    public byte SrcKeyCode { get; set; }
    public KeyBindingKind Kind { get; set; } = KeyBindingKind.Default;
    public byte TargetKeyCode { get; set; }
    public ModifierFlags Modifiers { get; set; } = ModifierFlags.None;
    public List<byte> ChordKeys { get; set; } = new();
    public string? MacroId { get; set; }
    public string DisplayLabel { get; set; } = "默认";
    public bool DualWriteF13Alias { get; set; } = true;

    public KeyBindingConfig Clone() => new()
    {
        Layer = Layer,
        SrcKeyCode = SrcKeyCode,
        Kind = Kind,
        TargetKeyCode = TargetKeyCode,
        Modifiers = Modifiers,
        ChordKeys = new List<byte>(ChordKeys),
        MacroId = MacroId,
        DisplayLabel = DisplayLabel,
        DualWriteF13Alias = DualWriteF13Alias
    };
}

public sealed class MacroDefinition
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "新建宏";
    public byte RepeatCount { get; set; } = 1;
    public List<MacroActionStep> Steps { get; set; } = new();
}

public sealed class KeyboardProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "默认配置";
    public byte SleepTimeoutLevel { get; set; } = 2; // 1=5m, 2=15m, 3=30m, 4=Never
    public byte DebounceLevel { get; set; } = 1;     // 1=Fast, 2=Normal, 3=Stable
    public bool FnLocked { get; set; } = false;
    public List<KeyBindingConfig> Bindings { get; set; } = new();
}

public sealed class PendingSyncItem
{
    public string Key { get; set; } = string.Empty; // Deduplication key e.g. "KEY:1:0x64" or "SYS:SLEEP"
    public string Description { get; set; } = string.Empty;
    public List<byte[]> Packets { get; set; } = new();
    public int PostDelayMs { get; set; } = 35;
}

public sealed class AppStateConfig
{
    public string ActiveProfileId { get; set; } = "default";
    public List<KeyboardProfile> Profiles { get; set; } = new();
    public List<MacroDefinition> Macros { get; set; } = new();
    public int? LastKnownBatteryPercent { get; set; }
    public DateTime? LastBatteryUpdatedLocal { get; set; }
    public ConnectionTransport LastKnownTransport { get; set; } = ConnectionTransport.None;
    public bool CloseToTray { get; set; } = true;
    public AppThemeMode ThemeMode { get; set; } = AppThemeMode.System;
    public bool AutoStartSilentToTray { get; set; } = true;
    public List<PendingSyncItem> PendingQueue { get; set; } = new();

    public static AppStateConfig CreateDefault()
    {
        var defaultProfile = new KeyboardProfile
        {
            Id = "default",
            Name = "默认方案",
            SleepTimeoutLevel = 2,
            DebounceLevel = 1,
            FnLocked = false
        };

        var sampleMacro = new MacroDefinition
        {
            Id = "macro_hello",
            Name = "示例：一键复制并粘贴",
            RepeatCount = 1,
            Steps = new List<MacroActionStep>
            {
                new() { HidKeyCode = 0xE0, IsKeyUp = false, DelayMs = 10 },
                new() { HidKeyCode = 0x06, IsKeyUp = false, DelayMs = 10 },
                new() { HidKeyCode = 0x06, IsKeyUp = true, DelayMs = 20 },
                new() { HidKeyCode = 0x19, IsKeyUp = false, DelayMs = 10 },
                new() { HidKeyCode = 0x19, IsKeyUp = true, DelayMs = 10 },
                new() { HidKeyCode = 0xE0, IsKeyUp = true, DelayMs = 10 }
            }
        };

        return new AppStateConfig
        {
            ActiveProfileId = defaultProfile.Id,
            Profiles = new List<KeyboardProfile> { defaultProfile },
            Macros = new List<MacroDefinition> { sampleMacro }
        };
    }
}

public static class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string GetConfigPath()
    {
        try
        {
            string portableDir = Path.Combine(AppContext.BaseDirectory, "data");
            Directory.CreateDirectory(portableDir);
            string testFile = Path.Combine(portableDir, ".write_test");
            File.WriteAllText(testFile, "ok");
            File.Delete(testFile);
            return Path.Combine(portableDir, "qs87_state.json");
        }
        catch
        {
            string appData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AjazzQS87Standalone");
            Directory.CreateDirectory(appData);
            return Path.Combine(appData, "qs87_state.json");
        }
    }

    public static AppStateConfig Load()
    {
        string path = GetConfigPath();
        try
        {
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                var cfg = JsonSerializer.Deserialize<AppStateConfig>(json, JsonOptions);
                if (cfg != null && cfg.Profiles.Count > 0)
                    return cfg;
            }
        }
        catch
        {
            // Fall back to clean default state if corrupted
        }

        var fresh = AppStateConfig.CreateDefault();
        Save(fresh);
        return fresh;
    }

    public static void Save(AppStateConfig config)
    {
        string path = GetConfigPath();
        string tmp = path + ".tmp";
        string json = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, overwrite: true);
    }

    public static void ExportProfile(KeyboardProfile profile, string filePath)
    {
        string json = JsonSerializer.Serialize(profile, JsonOptions);
        File.WriteAllText(filePath, json);
    }

    public static KeyboardProfile? ImportProfile(string filePath)
    {
        string json = File.ReadAllText(filePath);
        return JsonSerializer.Deserialize<KeyboardProfile>(json, JsonOptions);
    }
}
