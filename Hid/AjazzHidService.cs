using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using AjazzQS87Driver.Models;
using AjazzQS87Driver.Protocol;

namespace AjazzQS87Driver.Hid;

public sealed record HidStatusSnapshot(
    DeviceOnlineState OnlineState,
    ConnectionTransport Transport,
    int? BatteryPercent,
    bool IsBatteryCached,
    DateTime? LastBatteryRefreshLocal,
    string DevicePath,
    ushort ProductId,
    ushort VersionNumber,
    int PendingSyncCount,
    string StatusHeadline,
    string StatusDetail);

public sealed class AjazzHidService : IDisposable
{
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private readonly AppStateConfig _appState;
    private readonly CancellationTokenSource _cts = new();

    private SafeFileHandle? _readHandle;
    private SafeFileHandle? _writeHandle;
    private SafeFileHandle? _wakeNotifyHandle;
    private CancellationTokenSource? _wakeListenerCts;

    private string _activeDevicePath = string.Empty;
    private ushort _activePid;
    private ushort _activeVersion;
    private DeviceOnlineState _onlineState = DeviceOnlineState.Disconnected;
    private ConnectionTransport _transport = ConnectionTransport.None;
    private bool _isBatteryCached = true;
    private bool _disposed;

    public event Action<HidStatusSnapshot>? StatusChanged;
    public event Action<string>? LogMessage;

    public AjazzHidService(AppStateConfig appState)
    {
        _appState = appState;
        _transport = appState.LastKnownTransport;
    }

    public void StartBackgroundMonitor()
    {
        _ = Task.Run(() => MonitorLoopAsync(_cts.Token));
    }

    private void Log(string msg)
    {
        string line = $"[{DateTime.Now:HH:mm:ss.fff}] {msg}";
        LogMessage?.Invoke(line);
    }

    public HidStatusSnapshot GetCurrentSnapshot()
    {
        int pending;
        lock (_appState.PendingQueue)
        {
            pending = _appState.PendingQueue.Count;
        }

        string headline;
        string detail;

        switch (_onlineState)
        {
            case DeviceOnlineState.OnlineAwake:
                headline = _transport == ConnectionTransport.UsbWired
                    ? "USB 有线已连接（实时在线）"
                    : "2.4G 无线已唤醒（实时在线）";
                detail = pending > 0
                    ? $"正在同步 {pending} 项配置..."
                    : $"PID=0x{_activePid:X4} REV=0x{_activeVersion:X4} · 双向通信正常";
                break;

            case DeviceOnlineState.ReceiverSleeping:
                headline = "2.4G 接收器就绪 · 键盘省电休眠中";
                detail = pending > 0
                    ? $"⏳ 有 {pending} 项改键/设置等待写入——请按一下键盘任意键唤醒，唤醒瞬间自动写入！"
                    : "显示上次缓存电量 · 按一下键盘任意键即可唤醒刷新";
                break;

            default:
                headline = "未检测到键盘或 2.4G 接收器";
                detail = pending > 0
                    ? $"已保存 {pending} 项待同步修改，插入接收器或连接 USB 后将自动写入"
                    : "请插入 2.4G 无线接收器或连接 USB 数据线";
                break;
        }

        return new HidStatusSnapshot(
            _onlineState,
            _transport,
            _appState.LastKnownBatteryPercent,
            _isBatteryCached,
            _appState.LastBatteryUpdatedLocal,
            _activeDevicePath,
            _activePid,
            _activeVersion,
            pending,
            headline,
            detail);
    }

    private void PublishSnapshot()
    {
        StatusChanged?.Invoke(GetCurrentSnapshot());
    }

    /// <summary>
    /// One-shot non-destructive status probe for CLI --status diagnostics.
    /// </summary>
    public async Task<HidStatusSnapshot> ProbeOnceAsync()
    {
        await RefreshStatusAsync(userInitiated: true).ConfigureAwait(false);
        return GetCurrentSnapshot();
    }

    public async Task<bool> RefreshStatusAsync(bool userInitiated = false)
    {
        await _ioLock.WaitAsync(_cts.Token).ConfigureAwait(false);
        try
        {
            if (!EnsureDeviceOpenedLocked())
            {
                if (_onlineState != DeviceOnlineState.Disconnected)
                {
                    Log("设备已断开连接。");
                }
                _onlineState = DeviceOnlineState.Disconnected;
                _isBatteryCached = true;
                PublishSnapshot();
                return false;
            }

            bool awake = await QueryBatteryAndFlushPendingLockedAsync(userInitiated).ConfigureAwait(false);
            PublishSnapshot();
            return awake;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<(bool SentImmediately, string Message)> EnqueueAndSyncAsync(PendingSyncItem item)
    {
        lock (_appState.PendingQueue)
        {
            int idx = _appState.PendingQueue.FindIndex(x => x.Key == item.Key);
            if (idx >= 0)
                _appState.PendingQueue[idx] = item;
            else
                _appState.PendingQueue.Add(item);

            ConfigStore.Save(_appState);
        }

        PublishSnapshot();

        await _ioLock.WaitAsync(_cts.Token).ConfigureAwait(false);
        try
        {
            if (!EnsureDeviceOpenedLocked())
            {
                _onlineState = DeviceOnlineState.Disconnected;
                _isBatteryCached = true;
                PublishSnapshot();
                Log($"已加入待同步队列（设备未连接）：{item.Description}");
                return (false, $"已保存本地并加入待同步队列：{item.Description}（连接键盘后自动写入）");
            }

            bool awake = await QueryBatteryAndFlushPendingLockedAsync(userInitiated: true).ConfigureAwait(false);
            PublishSnapshot();

            if (awake)
            {
                return (true, $"✅ 已成功写入键盘板载存储：{item.Description}");
            }
            else
            {
                return (false, $"⏳ 已加入自动同步队列：{item.Description} —— 键盘当前处于 2.4G 省电休眠，请按一下键盘任意键唤醒，将自动完成写入！");
            }
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<(bool SentImmediately, string Message)> EnqueueBatchAndSyncAsync(
        IEnumerable<PendingSyncItem> items,
        string batchSummary,
        bool clearExistingQueue = false)
    {
        lock (_appState.PendingQueue)
        {
            if (clearExistingQueue)
                _appState.PendingQueue.Clear();

            foreach (var item in items)
            {
                int idx = _appState.PendingQueue.FindIndex(x => x.Key == item.Key);
                if (idx >= 0)
                    _appState.PendingQueue[idx] = item;
                else
                    _appState.PendingQueue.Add(item);
            }
            ConfigStore.Save(_appState);
        }

        PublishSnapshot();

        await _ioLock.WaitAsync(_cts.Token).ConfigureAwait(false);
        try
        {
            if (!EnsureDeviceOpenedLocked())
            {
                _onlineState = DeviceOnlineState.Disconnected;
                _isBatteryCached = true;
                PublishSnapshot();
                return (false, $"已保存 {batchSummary}，连接键盘后将自动同步。");
            }

            bool awake = await QueryBatteryAndFlushPendingLockedAsync(userInitiated: true).ConfigureAwait(false);
            PublishSnapshot();

            return awake
                ? (true, $"✅ 已完成全量板载写入：{batchSummary}")
                : (false, $"⏳ 已排队 {batchSummary} —— 键盘正处于 2.4G 休眠，请按键盘任意键唤醒后自动同步！");
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private async Task MonitorLoopAsync(CancellationToken ct)
    {
        try
        {
            await RefreshStatusAsync(userInitiated: false).ConfigureAwait(false);

            while (!ct.IsCancellationRequested)
            {
                int pendingCount;
                lock (_appState.PendingQueue)
                {
                    pendingCount = _appState.PendingQueue.Count;
                }

                // Fast poll (1.0s) when changes are waiting for 2.4G wakeup; gentle poll (12s) otherwise
                int delayMs = _onlineState == DeviceOnlineState.Disconnected
                    ? 2500
                    : (pendingCount > 0 ? 1000 : 12000);

                await Task.Delay(delayMs, ct).ConfigureAwait(false);
                await RefreshStatusAsync(userInitiated: false).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
        catch (Exception ex)
        {
            Log($"后台监控异常：{ex.Message}");
        }
    }

    private async Task<bool> QueryBatteryAndFlushPendingLockedAsync(bool userInitiated)
    {
        var (ok, pct, rawStatus, transport, elapsedMs, deviceRemoved) = await QueryBatteryInternalLockedAsync(230).ConfigureAwait(false);

        if (deviceRemoved)
        {
            CloseDeviceLocked();
            _onlineState = DeviceOnlineState.Disconnected;
            _isBatteryCached = true;
            Log("设备句柄失效（接收器或数据线已拔出）。");
            return false;
        }

        if (!ok)
        {
            // Receiver is plugged in (WriteFile succeeded), but keyboard RF is in power-save sleep!
            var prev = _onlineState;
            _onlineState = DeviceOnlineState.ReceiverSleeping;
            _transport = _activePid == AjazzProtocol.PidWireless24G
                ? ConnectionTransport.Wireless24G
                : ConnectionTransport.UsbWired;
            _isBatteryCached = true;

            if (userInitiated || prev != DeviceOnlineState.ReceiverSleeping)
            {
                string cachedInfo = _appState.LastKnownBatteryPercent.HasValue
                    ? $"保持上次电量 {_appState.LastKnownBatteryPercent}%"
                    : "暂无历史电量";
                Log($"0x0E 查询超时 ({elapsedMs}ms)：2.4G 接收器在线，键盘处于无线休眠省电状态（{cachedInfo}，绝不清零）。");
            }
            return false;
        }

        // Keyboard is AWAKE and responded!
        bool wokeUp = _onlineState != DeviceOnlineState.OnlineAwake;
        _onlineState = DeviceOnlineState.OnlineAwake;
        _transport = transport;
        _isBatteryCached = false;
        _appState.LastKnownBatteryPercent = pct;
        _appState.LastBatteryUpdatedLocal = DateTime.Now;
        _appState.LastKnownTransport = transport;
        ConfigStore.Save(_appState);

        if (userInitiated || wokeUp)
        {
            string modeStr = transport == ConnectionTransport.UsbWired ? "USB有线" : "2.4G无线";
            Log($"0x0E 电量刷新成功 ({elapsedMs}ms)：电量 = {pct}%，状态 = 0x{rawStatus:X2} ({modeStr})");
        }

        // Immediately flush any queued key remaps / macros / settings while RF is awake!
        List<PendingSyncItem> toSend;
        lock (_appState.PendingQueue)
        {
            toSend = _appState.PendingQueue.ToList();
        }

        if (toSend.Count > 0)
        {
            Log($"检测到键盘已唤醒，开始写入 {toSend.Count} 项待同步配置...");
            var succeededKeys = new HashSet<string>();

            foreach (var item in toSend)
            {
                bool itemOk = true;
                for (int i = 0; i < item.Packets.Count; i++)
                {
                    var pkt = item.Packets[i];
                    var (writeOk, removed) = WriteReportLocked(pkt, 300);
                    if (!writeOk)
                    {
                        itemOk = false;
                        if (removed)
                        {
                            CloseDeviceLocked();
                            _onlineState = DeviceOnlineState.Disconnected;
                        }
                        Log($"❌ 写入数据包失败：{item.Description}");
                        break;
                    }

                    if (i + 1 < item.Packets.Count)
                        await Task.Delay(28).ConfigureAwait(false);
                }

                if (!itemOk)
                    break;

                await Task.Delay(Math.Max(25, item.PostDelayMs)).ConfigureAwait(false);
                succeededKeys.Add(item.Key);
                Log($"✅ 已下发：{item.Description} ({item.Packets.Count} 帧)");
            }

            // Verify keyboard was still awake at the end of transmission
            var verify = await QueryBatteryInternalLockedAsync(250).ConfigureAwait(false);
            if (verify.Ok)
            {
                _appState.LastKnownBatteryPercent = verify.BatteryPercent;
                _appState.LastBatteryUpdatedLocal = DateTime.Now;
                lock (_appState.PendingQueue)
                {
                    _appState.PendingQueue.RemoveAll(x => succeededKeys.Contains(x.Key));
                    ConfigStore.Save(_appState);
                }
                Log($"✅ 板载写入校验通过（共完成 {succeededKeys.Count} 项，当前电量 {verify.BatteryPercent}%）。");
            }
            else
            {
                Log("⚠️ 下发中途键盘进入休眠或未响应校验，保留队列以便下次唤醒自动重发。");
                _onlineState = DeviceOnlineState.ReceiverSleeping;
                _isBatteryCached = true;
                return false;
            }
        }

        return true;
    }

    private Task<(bool Ok, int BatteryPercent, byte RawStatus, ConnectionTransport Transport, long ElapsedMs, bool DeviceRemoved)>
        QueryBatteryInternalLockedAsync(int readTimeoutMs)
    {
        return Task.Run(() =>
        {
            if (_readHandle == null || _writeHandle == null || _readHandle.IsInvalid || _writeHandle.IsInvalid)
                return (false, 0, (byte)0, ConnectionTransport.None, 0L, true);

            var sw = Stopwatch.StartNew();

            // Flush any stale input reports before sending 0x0E so we read the fresh reply
            NativeHid.HidD_FlushQueue(_readHandle);

            byte[] req = AjazzProtocol.BuildQueryBattery();
            var (writeOk, writeRemoved) = WriteReportLocked(req, 250);
            if (!writeOk)
                return (false, 0, (byte)0, ConnectionTransport.None, sw.ElapsedMilliseconds, writeRemoved);

            // Read up to 2 reports within timeout budget in case an unrelated vendor report was in flight
            int remainingMs = readTimeoutMs;
            for (int attempt = 0; attempt < 2 && remainingMs > 20; attempt++)
            {
                var (readOk, buf, readRemoved) = ReadReportLocked(remainingMs);
                if (readRemoved)
                    return (false, 0, (byte)0, ConnectionTransport.None, sw.ElapsedMilliseconds, true);
                if (!readOk || buf == null)
                    break;

                if (AjazzProtocol.TryParseBatteryResponse(buf, out int pct, out byte rawStatus, out var transport))
                {
                    return (true, pct, rawStatus, transport, sw.ElapsedMilliseconds, false);
                }

                remainingMs = readTimeoutMs - (int)sw.ElapsedMilliseconds;
            }

            return (false, 0, (byte)0, ConnectionTransport.None, sw.ElapsedMilliseconds, false);
        });
    }

    private bool EnsureDeviceOpenedLocked()
    {
        // First enumerate matching interfaces so if user plugged in USB cable while 2.4G dongle is also in,
        // we seamlessly prefer USB wired (0xA032 / 0xAFFF) over 2.4G (0x8FFF)!
        var candidates = EnumerateAjazzInterfaces();
        var vendorBest = candidates
            .Where(c => c.UsagePage == AjazzProtocol.VendorUsagePage && c.Usage == AjazzProtocol.VendorUsage)
            .OrderByDescending(c => c.ProductId != AjazzProtocol.PidWireless24G) // Prefer USB wired when present
            .FirstOrDefault();

        if (vendorBest == null)
        {
            CloseDeviceLocked();
            return false;
        }

        if (_readHandle is { IsInvalid: false, IsClosed: false } &&
            _writeHandle is { IsInvalid: false, IsClosed: false } &&
            string.Equals(_activeDevicePath, vendorBest.DevicePath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        CloseDeviceLocked();

        var rHandle = NativeHid.CreateFileW(
            vendorBest.DevicePath,
            NativeHid.GENERIC_READ,
            NativeHid.FILE_SHARE_READ | NativeHid.FILE_SHARE_WRITE,
            IntPtr.Zero,
            NativeHid.OPEN_EXISTING,
            NativeHid.FILE_FLAG_OVERLAPPED,
            IntPtr.Zero);

        var wHandle = NativeHid.CreateFileW(
            vendorBest.DevicePath,
            NativeHid.GENERIC_WRITE,
            NativeHid.FILE_SHARE_READ | NativeHid.FILE_SHARE_WRITE,
            IntPtr.Zero,
            NativeHid.OPEN_EXISTING,
            NativeHid.FILE_FLAG_OVERLAPPED,
            IntPtr.Zero);

        if (rHandle.IsInvalid || wHandle.IsInvalid)
        {
            rHandle.Dispose();
            wHandle.Dispose();
            Log($"打开 HID 读写句柄失败 (Win32Error={Marshal.GetLastWin32Error()})：{vendorBest.DevicePath}");
            return false;
        }

        _readHandle = rHandle;
        _writeHandle = wHandle;
        _activeDevicePath = vendorBest.DevicePath;
        _activePid = vendorBest.ProductId;
        _activeVersion = vendorBest.VersionNumber;

        string modeDesc = _activePid == AjazzProtocol.PidWireless24G ? "2.4G 接收器" : "USB 有线";
        Log($"已连接 HID 通道：{modeDesc} (VID=0x1A2C, PID=0x{_activePid:X4}, REV=0x{_activeVersion:X4})");

        // Also attach optional FF01 wireless wakeup listener (accepts ANY Usage e.g. 0xFF01, fixing official driver bug!)
        var wakeCandidate = candidates.FirstOrDefault(c =>
            c.ProductId == _activePid && c.UsagePage == AjazzProtocol.WakeNotifyUsagePage);
        if (wakeCandidate != null)
        {
            StartWakeNotifyListenerLocked(wakeCandidate.DevicePath, wakeCandidate.InputReportLength);
        }

        return true;
    }

    private void StartWakeNotifyListenerLocked(string wakePath, ushort inputLen)
    {
        try
        {
            var hWake = NativeHid.CreateFileW(
                wakePath,
                NativeHid.GENERIC_READ,
                NativeHid.FILE_SHARE_READ | NativeHid.FILE_SHARE_WRITE,
                IntPtr.Zero,
                NativeHid.OPEN_EXISTING,
                NativeHid.FILE_FLAG_OVERLAPPED,
                IntPtr.Zero);

            if (hWake.IsInvalid)
            {
                hWake.Dispose();
                return;
            }

            _wakeNotifyHandle = hWake;
            _wakeListenerCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            var token = _wakeListenerCts.Token;
            int reportLen = Math.Max((int)inputLen, 5);

            _ = Task.Run(async () =>
            {
                while (!token.IsCancellationRequested && !hWake.IsClosed && !hWake.IsInvalid)
                {
                    bool signaled = ReadSingleWakeEvent(hWake, reportLen, 3000, token);
                    if (signaled && !token.IsCancellationRequested)
                    {
                        Log("收到无线辅助通道 (FF01) 唤醒事件，立即刷新电量与待同步队列...");
                        await RefreshStatusAsync(userInitiated: false).ConfigureAwait(false);
                    }
                }
            }, token);
        }
        catch
        {
            // Optional wakeup channel; safe to ignore if unavailable
        }
    }

    private static unsafe bool ReadSingleWakeEvent(SafeFileHandle handle, int reportLen, int timeoutMs, CancellationToken ct)
    {
        byte[] buffer = new byte[reportLen];
        using var evt = new ManualResetEvent(false);
        GCHandle pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            NativeOverlapped ov = default;
            ov.EventHandle = evt.SafeWaitHandle.DangerousGetHandle();

            bool immediate = NativeHid.ReadFile(
                handle,
                pin.AddrOfPinnedObject(),
                (uint)buffer.Length,
                out uint bytesRead,
                ref ov);

            if (!immediate)
            {
                int err = Marshal.GetLastWin32Error();
                if (err != NativeHid.ERROR_IO_PENDING)
                    return false;

                int waitIdx = WaitHandle.WaitAny(new[] { evt, ct.WaitHandle }, timeoutMs);
                if (waitIdx != 0)
                {
                    NativeHid.CancelIoEx(handle, ref ov);
                    NativeHid.GetOverlappedResult(handle, ref ov, out _, true);
                    return false;
                }

                if (!NativeHid.GetOverlappedResult(handle, ref ov, out bytesRead, false))
                    return false;
            }

            return bytesRead > 0;
        }
        finally
        {
            pin.Free();
        }
    }

    private (bool Ok, bool DeviceRemoved) WriteReportLocked(byte[] report65, int timeoutMs)
    {
        if (_writeHandle == null || _writeHandle.IsInvalid)
            return (false, true);

        using var evt = new ManualResetEvent(false);
        GCHandle pin = GCHandle.Alloc(report65, GCHandleType.Pinned);
        try
        {
            NativeOverlapped ov = default;
            ov.EventHandle = evt.SafeWaitHandle.DangerousGetHandle();

            bool ok = NativeHid.WriteFile(
                _writeHandle,
                pin.AddrOfPinnedObject(),
                (uint)report65.Length,
                out uint written,
                ref ov);

            if (!ok)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == NativeHid.ERROR_DEVICE_NOT_CONNECTED || err == NativeHid.ERROR_GEN_FAILURE)
                    return (false, true);
                if (err != NativeHid.ERROR_IO_PENDING)
                    return (false, false);

                if (!evt.WaitOne(timeoutMs))
                {
                    NativeHid.CancelIoEx(_writeHandle, ref ov);
                    NativeHid.GetOverlappedResult(_writeHandle, ref ov, out _, true);
                    return (false, false);
                }

                if (!NativeHid.GetOverlappedResult(_writeHandle, ref ov, out written, false))
                {
                    int err2 = Marshal.GetLastWin32Error();
                    bool removed = err2 == NativeHid.ERROR_DEVICE_NOT_CONNECTED;
                    return (false, removed);
                }
            }

            return (written == report65.Length, false);
        }
        finally
        {
            pin.Free();
        }
    }

    private (bool Ok, byte[]? Buffer, bool DeviceRemoved) ReadReportLocked(int timeoutMs)
    {
        if (_readHandle == null || _readHandle.IsInvalid)
            return (false, null, true);

        byte[] buf = new byte[AjazzProtocol.ReportLength];
        using var evt = new ManualResetEvent(false);
        GCHandle pin = GCHandle.Alloc(buf, GCHandleType.Pinned);
        try
        {
            NativeOverlapped ov = default;
            ov.EventHandle = evt.SafeWaitHandle.DangerousGetHandle();

            bool ok = NativeHid.ReadFile(
                _readHandle,
                pin.AddrOfPinnedObject(),
                (uint)buf.Length,
                out uint bytesRead,
                ref ov);

            if (!ok)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == NativeHid.ERROR_DEVICE_NOT_CONNECTED)
                    return (false, null, true);
                if (err != NativeHid.ERROR_IO_PENDING)
                    return (false, null, false);

                if (!evt.WaitOne(timeoutMs))
                {
                    NativeHid.CancelIoEx(_readHandle, ref ov);
                    NativeHid.GetOverlappedResult(_readHandle, ref ov, out _, true);
                    return (false, null, false);
                }

                if (!NativeHid.GetOverlappedResult(_readHandle, ref ov, out bytesRead, false))
                {
                    int err2 = Marshal.GetLastWin32Error();
                    bool removed = err2 == NativeHid.ERROR_DEVICE_NOT_CONNECTED;
                    return (false, null, removed);
                }
            }

            return bytesRead > 0 ? (true, buf, false) : (false, null, false);
        }
        finally
        {
            pin.Free();
        }
    }

    private void CloseDeviceLocked()
    {
        try { _wakeListenerCts?.Cancel(); } catch { }
        try { _wakeNotifyHandle?.Dispose(); } catch { }
        try { _readHandle?.Dispose(); } catch { }
        try { _writeHandle?.Dispose(); } catch { }

        _wakeListenerCts = null;
        _wakeNotifyHandle = null;
        _readHandle = null;
        _writeHandle = null;
        _activeDevicePath = string.Empty;
        _activePid = 0;
        _activeVersion = 0;
    }

    public sealed record HidInterfaceCandidate(
        string DevicePath,
        ushort VendorId,
        ushort ProductId,
        ushort VersionNumber,
        ushort UsagePage,
        ushort Usage,
        ushort InputReportLength,
        ushort OutputReportLength);

    public static List<HidInterfaceCandidate> EnumerateAjazzInterfaces()
    {
        var results = new List<HidInterfaceCandidate>();
        NativeHid.HidD_GetHidGuid(out Guid hidGuid);

        IntPtr devInfo = NativeHid.SetupDiGetClassDevs(
            ref hidGuid,
            IntPtr.Zero,
            IntPtr.Zero,
            NativeHid.DIGCF_PRESENT | NativeHid.DIGCF_DEVICEINTERFACE);

        if (devInfo == IntPtr.Zero || devInfo == new IntPtr(-1))
            return results;

        try
        {
            uint index = 0;
            while (true)
            {
                var ifaceData = new NativeHid.SP_DEVICE_INTERFACE_DATA
                {
                    cbSize = (uint)Marshal.SizeOf<NativeHid.SP_DEVICE_INTERFACE_DATA>()
                };

                if (!NativeHid.SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref hidGuid, index, ref ifaceData))
                    break;

                index++;

                NativeHid.SetupDiGetDeviceInterfaceDetail(devInfo, ref ifaceData, IntPtr.Zero, 0, out uint reqSize, IntPtr.Zero);
                if (reqSize == 0 || reqSize > 4096)
                    continue;

                IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                try
                {
                    // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W is 8 on x64 and 6 on x86
                    Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                    if (!NativeHid.SetupDiGetDeviceInterfaceDetail(devInfo, ref ifaceData, detailBuf, reqSize, out _, IntPtr.Zero))
                        continue;

                    string? devicePath = Marshal.PtrToStringUni(detailBuf + 4);
                    if (string.IsNullOrWhiteSpace(devicePath))
                        continue;

                    // Quick case-insensitive VID filter before opening metadata handle
                    if (!devicePath.Contains("1a2c", StringComparison.OrdinalIgnoreCase))
                        continue;

                    using var metaHandle = NativeHid.CreateFileW(
                        devicePath,
                        0, // Metadata-only query access so exclusive KbdClass interfaces never block
                        NativeHid.FILE_SHARE_READ | NativeHid.FILE_SHARE_WRITE,
                        IntPtr.Zero,
                        NativeHid.OPEN_EXISTING,
                        0,
                        IntPtr.Zero);

                    if (metaHandle.IsInvalid)
                        continue;

                    var attr = new NativeHid.HIDD_ATTRIBUTES
                    {
                        Size = (uint)Marshal.SizeOf<NativeHid.HIDD_ATTRIBUTES>()
                    };
                    if (!NativeHid.HidD_GetAttributes(metaHandle, ref attr))
                        continue;

                    if (attr.VendorID != AjazzProtocol.VendorId)
                        continue;

                    if (attr.ProductID != AjazzProtocol.PidWireless24G &&
                        attr.ProductID != AjazzProtocol.PidUsbWiredPrimary &&
                        attr.ProductID != AjazzProtocol.PidUsbWiredAlt)
                    {
                        continue;
                    }

                    if (!NativeHid.HidD_GetPreparsedData(metaHandle, out IntPtr preparsed) || preparsed == IntPtr.Zero)
                        continue;

                    try
                    {
                        if (NativeHid.HidP_GetCaps(preparsed, out var caps) == NativeHid.HIDP_STATUS_SUCCESS)
                        {
                            results.Add(new HidInterfaceCandidate(
                                devicePath,
                                attr.VendorID,
                                attr.ProductID,
                                attr.VersionNumber,
                                caps.UsagePage,
                                caps.Usage,
                                caps.InputReportByteLength,
                                caps.OutputReportByteLength));
                        }
                    }
                    finally
                    {
                        NativeHid.HidD_FreePreparsedData(preparsed);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuf);
                }
            }
        }
        finally
        {
            NativeHid.SetupDiDestroyDeviceInfoList(devInfo);
        }

        return results;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts.Cancel(); } catch { }
        CloseDeviceLocked();
        _cts.Dispose();
        _ioLock.Dispose();
    }
}

internal static class NativeHid
{
    public const uint GENERIC_READ = 0x80000000;
    public const uint GENERIC_WRITE = 0x40000000;
    public const uint FILE_SHARE_READ = 0x00000001;
    public const uint FILE_SHARE_WRITE = 0x00000002;
    public const uint OPEN_EXISTING = 3;
    public const uint FILE_FLAG_OVERLAPPED = 0x40000000;

    public const uint DIGCF_PRESENT = 0x00000002;
    public const uint DIGCF_DEVICEINTERFACE = 0x00000010;

    public const int ERROR_IO_PENDING = 997;
    public const int ERROR_DEVICE_NOT_CONNECTED = 1167;
    public const int ERROR_GEN_FAILURE = 31;
    public const int HIDP_STATUS_SUCCESS = 0x00110000;

    [StructLayout(LayoutKind.Sequential)]
    public struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HIDD_ATTRIBUTES
    {
        public uint Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll", SetLastError = true)]
    public static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    public static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_FlushQueue(SafeFileHandle hidDeviceObject);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr SetupDiGetClassDevs(
        ref Guid classGuid,
        IntPtr enumerator,
        IntPtr hwndParent,
        uint flags);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet,
        IntPtr deviceInfoData,
        ref Guid interfaceClassGuid,
        uint memberIndex,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool SetupDiGetDeviceInterfaceDetail(
        IntPtr deviceInfoSet,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize,
        out uint requiredSize,
        IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool WriteFile(
        SafeFileHandle hFile,
        IntPtr lpBuffer,
        uint nNumberOfBytesToWrite,
        out uint lpNumberOfBytesWritten,
        ref NativeOverlapped lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool ReadFile(
        SafeFileHandle hFile,
        IntPtr lpBuffer,
        uint nNumberOfBytesToRead,
        out uint lpNumberOfBytesRead,
        ref NativeOverlapped lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool GetOverlappedResult(
        SafeFileHandle hFile,
        ref NativeOverlapped lpOverlapped,
        out uint lpNumberOfBytesTransferred,
        [MarshalAs(UnmanagedType.Bool)] bool bWait);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool CancelIoEx(
        SafeFileHandle hFile,
        ref NativeOverlapped lpOverlapped);
}
