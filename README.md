<div align="center">
  <img src="Assets/logo.png" width="108" height="108" alt="AjazzQS87Driver Logo" />
  <h1>AJAZZ QS87 三模无光版 · 独立轻量增强驱动</h1>
  <p>针对黑爵 AJAZZ QS87 三模无光版（<code>kb-k600t</code> / <code>device_type=301</code>）重新构建的零依赖 Windows 原生独立驱动工具，由Gemini4Carbon一轮对话完成</p>
</div>

---

## ✨ 项目简介

官方原版驱动（`DeviceDriver.exe` v1.0.4.1）在 2.4G 无线模式下普遍存在**电池余量无法刷新、频繁误归零为 `0%`、后台轮询断连闪退、改键静默丢失、多媒体键/组合快捷键编码错误**等问题。

本项目基于 Windows 原生 `hid.dll` + `setupapi.dll` 重新实现了完整的双向 65 字节 HID 协议栈，采用**读写双句柄分离 + 2.4G 休眠感知自动同步队列**架构，并升级为**无边框 WinUI 3 (Fluent Design) 风格界面**（支持**浅色 / 深色 / 跟随系统实时切换**与**开机静默自启**），打包为免安装单文件可执行程序，开箱即用。

---

## 🔍 官方驱动失效根因与本项目的修复方案

| 问题现象 | 官方驱动根因 | 本独立版解决方案 |
| :--- | :--- | :--- |
| **电量无法刷新 / 突变为 `0%` / 界面重置回“请连接设备”** | 1. 单句柄共享异步读写且 `WriteFile` 使用 `OVERLAPPED.hEvent = NULL` 抢占句柄信号；<br>2. 初始化仅给 `10ms` 超时，且不校验返回值与 `AA 55 CC 33` 帧头，超时后将全零缓冲区误作 `0%` 电量；<br>3. 2.4G 键盘进入射频省电休眠时 `ReadFile` 超时，工作线程直接销毁句柄重置 UI；<br>4. 辅助唤醒通道硬编码 `Usage==0x0001`，与实际硬件 `UsagePage=0xFF01, Usage=0xFF01` 不匹配。 | 1. **读写分离双句柄 (`GENERIC_READ` + `GENERIC_WRITE`)** + 独立事件内核对象 + 信号量串行化；<br>2. 严格校验 `AA 55 CC 33 0E` 帧头与在线状态码，**区分「在线已唤醒」「2.4G 休眠缓存」「未连接」三态**，休眠时保留上次真实电量与更新时间，绝不误清零；<br>3. 兼容监听 `FF01` 无线唤醒事件并支持托盘图标实时显示状态与电量。 |
| **2.4G 模式下点击改键提示成功但实际无效** | 所有写指令（`0x04`、`0x00..0x02`）均设置 `bRead=0`（只发不验）。当用鼠标操作界面、键盘处于 2.4G 休眠时，USB 接收器在 `1ms` 内返回 `WriteFile` 成功，但键盘射频并未收到任何数据包。 | **休眠感知零丢包队列**：下发前先以 `0x0E` 确认无线链路唤醒，下发后二次校验；若键盘正在休眠，修改自动进入持久化队列，**按键盘任意键唤醒瞬间即自动写入板载闪存**。 |
| **多媒体键 / 计算器改键后变成打字 `A`/`B`/`C`** | 点击键盘图弹窗（`CustomKeyDlg`）将多媒体存为序号 `1..7`、系统工具存为数据库行号，`SendKeyRemap` 未做映射转换，直接作为普通 HID 键码 `0x04(A)`、`0x05(B)` 发送。 | 直接使用固件原生多媒体与系统控制码 **`0xE8..0xF9`**（如音量+ `0xEA`、静音 `0xEB`、播放/暂停 `0xEE`、计算器 `0xF2`、我的电脑 `0xF9` 等）。 |
| **组合快捷键（如 `Ctrl+C`）修饰符丢失** | `SendKeyRemap` 忽略了 `macro_value2` 中的 `Ctrl/Shift/Alt/Win` 修饰符掩码，仅按单键发送主键。 | 使用固件原生 **3 帧 162 字节硬件宏/组合键协议（`0x00..0x02`）** 写入完整按下/抬起序列，脱离驱动、换电脑同样硬件生效。 |
| **右上角 `F13 (K45)` 改键兼容性问题** | 官方布局 XML 中 `F12` 与 `F13` 存在重复 `key_index`，且不同批次矩阵可能使用 `0x64 (K45)` 或 `0x68 (F13)`。 | 内置 **F13 双码兼容开关**，默认同步写入 `0x64` 与 `0x68`，确保所有固件批次均可一键生效。 |

---

## 📡 硬件支持与 HID 协议概览

- **适用型号**：黑爵 AJAZZ QS87 三模无光版（`VID = 0x1A2C`）
  - 2.4G 无线接收器：`PID = 0x8FFF`（`MI_00`，`UsagePage = 0xFF02`，`Usage = 0x0002`）
  - USB 有线模式：`PID = 0xA032` / `0xAFFF`（`UsagePage = 0xFF02`，`Usage = 0x0002`）
- **帧结构**：65 字节 HID Report（`ReportID = 0x00` + `AA 55 CC 33` 魔数头 + 命令字 + 载荷）
  - `0x0E`：查询电量百分比（`0..100`）与连接状态（`0x01`=2.4G 在线，`0x03`=USB 有线）
  - `0x04`：单键 / 多媒体 / 禁用映射（支持 `Top` 层 `0x01` 与 `Fn` 层 `0x02`）
  - `0x00, 0x01, 0x02`：板载组合快捷键与最多 60 步硬件宏（3 × 54 字节分片）
  - `0x0C`：无线休眠时间（5分钟 / 15分钟 / 30分钟 / 不休眠）
  - `0x0D`：按键响应速度 / 消抖档位（1档 / 2档 / 3档）
  - `0x10`：`Fn` 键正常按住 / 开关锁定切换
  - `0x0F`：恢复出厂默认板载数据

---

## 🚀 下载与使用

1. 前往 [**Releases**](../../releases) 页面下载最新版的 `AjazzQS87Driver.exe`（或压缩包）。
2. 先退出官方旧版驱动，双击运行 `AjazzQS87Driver.exe`（已内置 .NET 运行时，无需额外安装框架或虚拟驱动）。
3. 若处于 2.4G 模式且顶部提示「键盘省电休眠中」，按一下键盘任意键即可立即唤醒并刷新实时电量与待同步配置。

---

## 🛠️ 从源码构建

环境要求：Windows 10/11 + [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（或更高版本）。

```powershell
# 开发调试构建
dotnet build -c Release

# 发布免安装单文件可执行程序
dotnet publish -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -o publish

# 运行协议与布局自检
.\publish\AjazzQS87Driver.exe --self-test
```

## 🤝 贡献者 (Contributors)

- **Antigravity (Google DeepMind)** — 官方驱动逆向根因分析、双句柄 HID 协议栈重构与无边框 WinUI 3 独立应用开发
- **[@BrynSk45](https://github.com/BrynSk45)** — 项目发起、QS87 真机联调验证与长离猫猫应用图标提供

## 📄 开源许可

本项目采用 [MIT License](LICENSE) 开源。
