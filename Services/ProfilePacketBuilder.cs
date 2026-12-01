using System;
using System.Collections.Generic;
using System.Linq;
using AjazzQS87Driver.Models;
using AjazzQS87Driver.Protocol;

namespace AjazzQS87Driver.Services;

public static class ProfilePacketBuilder
{
    public static PendingSyncItem BuildKeyBindingSyncItem(
        KeyBindingConfig binding,
        string physicalKeyName,
        IReadOnlyList<MacroDefinition> macros)
    {
        var packets = new List<byte[]>();
        string layerName = binding.Layer == 2 ? "Fn层" : "Top层";
        byte[] targetSrcCodes = (binding.SrcKeyCode == 0x64 && binding.DualWriteF13Alias)
            ? new byte[] { 0x64, 0x68 }
            : new byte[] { binding.SrcKeyCode };

        foreach (byte src in targetSrcCodes)
        {
            switch (binding.Kind)
            {
                case KeyBindingKind.Default:
                    packets.Add(AjazzProtocol.BuildSingleKeyRemap(binding.Layer, src, src));
                    break;

                case KeyBindingKind.Disabled:
                    packets.Add(AjazzProtocol.BuildSingleKeyRemap(binding.Layer, src, 0x00));
                    break;

                case KeyBindingKind.SingleKey:
                case KeyBindingKind.MediaOrSystem:
                    packets.Add(AjazzProtocol.BuildSingleKeyRemap(binding.Layer, src, binding.TargetKeyCode));
                    break;

                case KeyBindingKind.ModifierCombo:
                    var comboPkts = AjazzProtocol.BuildModifierComboPackets(
                        binding.Layer,
                        src,
                        binding.Modifiers,
                        binding.ChordKeys);
                    packets.AddRange(comboPkts);
                    break;

                case KeyBindingKind.HardwareMacro:
                    var macro = macros.FirstOrDefault(m => m.Id == binding.MacroId);
                    if (macro != null && macro.Steps.Count > 0)
                    {
                        var macroPkts = AjazzProtocol.BuildMacroPackets(
                            binding.Layer,
                            src,
                            macro.RepeatCount,
                            macro.Steps);
                        packets.AddRange(macroPkts);
                    }
                    else
                    {
                        packets.Add(AjazzProtocol.BuildSingleKeyRemap(binding.Layer, src, src));
                    }
                    break;
            }
        }

        int postDelay = binding.Kind is KeyBindingKind.ModifierCombo or KeyBindingKind.HardwareMacro ? 90 : 35;

        return new PendingSyncItem
        {
            Key = $"KEY:{binding.Layer}:0x{binding.SrcKeyCode:X2}",
            Description = $"[{layerName}] {physicalKeyName} (0x{binding.SrcKeyCode:X2}) → {binding.DisplayLabel}",
            Packets = packets,
            PostDelayMs = postDelay
        };
    }

    public static PendingSyncItem BuildSleepSyncItem(byte sleepLevel)
    {
        string text = sleepLevel switch
        {
            1 => "5 分钟",
            2 => "15 分钟",
            3 => "30 分钟",
            4 => "从不休眠",
            _ => $"{sleepLevel}"
        };

        return new PendingSyncItem
        {
            Key = "SYS:SLEEP",
            Description = $"无线休眠时间 → {text}",
            Packets = new List<byte[]> { AjazzProtocol.BuildSleepTimeout(sleepLevel) },
            PostDelayMs = 40
        };
    }

    public static PendingSyncItem BuildDebounceSyncItem(byte debounceLevel)
    {
        return new PendingSyncItem
        {
            Key = "SYS:DEBOUNCE",
            Description = $"按键响应速度 → {debounceLevel} 档",
            Packets = new List<byte[]> { AjazzProtocol.BuildDebounceLevel(debounceLevel) },
            PostDelayMs = 40
        };
    }

    public static PendingSyncItem BuildFnSwitchSyncItem(bool fnLocked)
    {
        return new PendingSyncItem
        {
            Key = "SYS:FNSWITCH",
            Description = $"Fn 模式 → {(fnLocked ? "Fn 开关锁定" : "正常按住触发")}",
            Packets = new List<byte[]> { AjazzProtocol.BuildFnSwitch(fnLocked) },
            PostDelayMs = 40
        };
    }

    public static PendingSyncItem BuildFactoryResetSyncItem()
    {
        return new PendingSyncItem
        {
            Key = "SYS:RESET",
            Description = "重置键盘全部板载键位与参数 (0x0F)",
            Packets = new List<byte[]> { AjazzProtocol.BuildResetKeyboard() },
            PostDelayMs = 120
        };
    }

    public static List<PendingSyncItem> BuildFullProfileSyncBatch(
        KeyboardProfile profile,
        IReadOnlyList<MacroDefinition> macros,
        bool includeResetFirst = true)
    {
        var list = new List<PendingSyncItem>();
        if (includeResetFirst)
        {
            list.Add(BuildFactoryResetSyncItem());
        }

        list.Add(BuildSleepSyncItem(profile.SleepTimeoutLevel));
        list.Add(BuildDebounceSyncItem(profile.DebounceLevel));
        list.Add(BuildFnSwitchSyncItem(profile.FnLocked));

        foreach (var b in profile.Bindings.Where(x => x.Kind != KeyBindingKind.Default))
        {
            var keySpec = KeyboardLayoutCatalog.Keys.FirstOrDefault(k => k.HidCode == b.SrcKeyCode);
            string keyName = keySpec?.TopLegend ?? $"0x{b.SrcKeyCode:X2}";
            list.Add(BuildKeyBindingSyncItem(b, keyName, macros));
        }

        return list;
    }
}
