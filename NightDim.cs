// NightDim 一键护眼面板 v1.4.3 (.NET Framework 4.8 WinForms)
// v1.4.3 新增：面板「支持一下」按钮，微信收款码嵌入 exe，点击弹出，自愿打赏不拦功能。
// v1.4.2 新增：启动时后台查 GitHub Releases 最新版，有新版时面板标题旁出现可点击链接
//   + 托盘气泡/菜单提示，点击打开 Release 页；无网/失败/无新版一律静默，不打扰。
// 窗口模式三选一：
//   钉死桌面（默认开）：普通顶层窗口（绝不 SetParent 挂 WorkerW/Progman，那样控件不绘制、黑/白窗），
//     靠多层防御实现 Win+D 后仍在桌面可见、别的窗口能盖住它、不置顶：
//     去 WS_MINIMIZEBOX（shell 不再把它当可最小化窗口）+ owner 设为 Progman（owned 窗口恒在
//     桌面之上）+ Z 序沉到「桌面正上方」而非 HWND_BOTTOM（沉到底会被 Win+D 提起的桌面盖住，
//     这正是 v1.4.0 失效的根因）+ WndProc 拦截最小化/隐藏 + 前台变化钩子 + 250ms 巡检恢复。
//   不置顶：普通窗口，TopMost=false。  两者都关：置顶浮窗。
// 钉死桌面与不置顶互斥：钉桌面开时「不置顶」禁用（钉桌面本身就不置顶）。
using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyVersion("1.4.3.0")]
[assembly: AssemblyFileVersion("1.4.3.0")]
[assembly: AssemblyTitle("NightDim 一键护眼")]

namespace NightDim
{
    // ---------------- 显示器背光 (DDC/CI) ----------------
    // 枚举所有显示器逐台打开物理句柄，Set 对全部生效，Get 取第一台（主屏优先排在前面）。
    // 原版只开主屏第一台、且多余物理句柄从不 DestroyPhysicalMonitor（句柄泄漏），这里一并修掉。
    static class Mon
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct PHYSICAL_MONITOR
        {
            public IntPtr hPhysicalMonitor;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szPhysicalMonitorDescription;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);

        [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);

        [StructLayout(LayoutKind.Sequential)]
        struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr hm, ref MONITORINFO mi);
        [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, ref uint num);
        [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint num, [Out] PHYSICAL_MONITOR[] arr);
        [DllImport("dxva2.dll")] static extern bool GetMonitorBrightness(IntPtr h, ref uint min, ref uint cur, ref uint max);
        [DllImport("dxva2.dll")] static extern bool SetMonitorBrightness(IntPtr h, uint val);
        [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitor(IntPtr h);

        class Dev { public IntPtr H; public uint Min; public uint Max; }
        static readonly List<Dev> devs = new List<Dev>();
        public static bool Ready { get { return devs.Count > 0; } }
        static DateTime lastReopen = DateTime.MinValue;
        static bool everReady;

        public static bool Open()
        {
            Close();
            List<IntPtr> hmons = new List<IntPtr>();
            try
            {
                EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
                    delegate(IntPtr hm, IntPtr hdc, ref RECT r, IntPtr d) { hmons.Add(hm); return true; },
                    IntPtr.Zero);
            }
            catch { }
            hmons.Sort(delegate(IntPtr a, IntPtr b) { return IsPrimary(b).CompareTo(IsPrimary(a)); });
            foreach (IntPtr hm in hmons)
            {
                uint n = 0;
                try
                {
                    if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hm, ref n) || n == 0) continue;
                    PHYSICAL_MONITOR[] arr = new PHYSICAL_MONITOR[n];
                    if (!GetPhysicalMonitorsFromHMONITOR(hm, n, arr)) continue;
                    for (int i = 0; i < arr.Length; i++)
                    {
                        IntPtr h = arr[i].hPhysicalMonitor;
                        uint mn = 0, cur = 0, mx = 0;
                        bool ok = false;
                        try { ok = GetMonitorBrightness(h, ref mn, ref cur, ref mx) && mx > mn; } catch { }
                        if (ok) devs.Add(new Dev { H = h, Min = mn, Max = mx });
                        else { try { DestroyPhysicalMonitor(h); } catch { } }
                    }
                }
                catch { }
            }
            if (Ready) everReady = true;
            return Ready;
        }

        static bool IsPrimary(IntPtr hm)
        {
            try
            {
                MONITORINFO mi = new MONITORINFO();
                mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                return GetMonitorInfo(hm, ref mi) && (mi.dwFlags & 1) != 0;   // MONITORINFOF_PRIMARY
            }
            catch { return false; }
        }

        public static void Close()
        {
            foreach (Dev d in devs) { try { DestroyPhysicalMonitor(d.H); } catch { } }
            devs.Clear();
        }

        // 睡眠唤醒 / 拔插显示器后句柄可能失效：失败时限流重开一次
        static bool ReopenThrottled()
        {
            if ((DateTime.Now - lastReopen).TotalSeconds < (everReady ? 5 : 30)) return Ready;
            lastReopen = DateTime.Now;
            return Open();
        }

        public static int Get()
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (devs.Count == 0) { if (!ReopenThrottled()) return -1; continue; }
                Dev d = devs[0];
                uint mn = 0, cur = 0, mx = 0;
                bool ok = false;
                try { ok = GetMonitorBrightness(d.H, ref mn, ref cur, ref mx) && mx > mn; } catch { }
                if (ok)
                {
                    if (cur < mn) cur = mn;
                    if (cur > mx) cur = mx;
                    return (int)Math.Round((cur - mn) * 100.0 / (mx - mn));
                }
                if (!ReopenThrottled()) return -1;
            }
            return -1;
        }

        public static void Set(int percent)
        {
            if (percent < 1) percent = 1;
            if (percent > 100) percent = 100;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (devs.Count == 0) { if (!ReopenThrottled()) return; continue; }
                bool anyOk = false;
                foreach (Dev d in devs)
                {
                    uint v = (uint)Math.Round(d.Min + percent / 100.0 * (d.Max - d.Min));
                    if (v < d.Min) v = d.Min;
                    if (v > d.Max) v = d.Max;
                    try { if (SetMonitorBrightness(d.H, v)) anyOk = true; } catch { }
                }
                if (anyOk) return;
                if (!ReopenThrottled()) return;
            }
        }
    }

    // ---------------- 暖光 (gamma ramp) ----------------
    // 原版 GetDC(null) 只改主屏；这里枚举每块显示设备逐个 CreateDC 应用，副屏也暖。
    static class Warm
    {
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
        [DllImport("gdi32.dll", CharSet = CharSet.Auto)] static extern IntPtr CreateDC(string driver, string device, string output, IntPtr devmode);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] static extern bool SetDeviceGammaRamp(IntPtr hdc, [In] ushort[] ramp);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        static extern bool EnumDisplayDevices(string device, uint index, ref DISPLAY_DEVICE dd, uint flags);

        const int DISPLAY_DEVICE_ATTACHED_TO_DESKTOP = 0x1;
        static List<string> deviceNames;   // 缓存，显示设置变化时由 RefreshDevices 清掉

        public static void RefreshDevices() { deviceNames = null; }

        static List<string> Devices()
        {
            if (deviceNames != null) return deviceNames;
            List<string> list = new List<string>();
            try
            {
                for (uint i = 0; ; i++)
                {
                    DISPLAY_DEVICE dd = new DISPLAY_DEVICE();
                    dd.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
                    if (!EnumDisplayDevices(null, i, ref dd, 0)) break;
                    if ((dd.StateFlags & DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) != 0 && !string.IsNullOrEmpty(dd.DeviceName))
                        list.Add(dd.DeviceName);
                }
            }
            catch { }
            if (list.Count > 0) deviceNames = list;
            return list;
        }

        // 返回是否至少一块屏应用成功（个别驱动会拒绝 gamma ramp，原版是静默吞掉）
        public static bool Apply(int percent)
        {
            if (percent < 0) percent = 0;
            if (percent > 100) percent = 100;

            double k = percent / 100.0;
            double gF = 1.0 - 0.14 * k;
            double bF = 1.0 - 0.40 * k;

            ushort[] ramp = new ushort[3 * 256];
            for (int i = 0; i < 256; i++)
            {
                int v = i * 257;
                ramp[i] = (ushort)Math.Min(65535, v);
                ramp[256 + i] = (ushort)Math.Min(65535, (int)Math.Round(v * gF));
                ramp[512 + i] = (ushort)Math.Min(65535, (int)Math.Round(v * bF));
            }

            bool any = false;
            List<string> devs = Devices();
            if (devs.Count == 0)
            {
                IntPtr hdc = IntPtr.Zero; try { hdc = GetDC(IntPtr.Zero); } catch { return false; }
                if (hdc != IntPtr.Zero)
                {
                    try { any = SetDeviceGammaRamp(hdc, ramp); } catch { }
                    ReleaseDC(IntPtr.Zero, hdc);
                }
                return any;
            }
            foreach (string name in devs)
            {
                IntPtr hdc = IntPtr.Zero;
                try { hdc = CreateDC(null, name, null, IntPtr.Zero); } catch { }
                if (hdc == IntPtr.Zero) continue;
                try { if (SetDeviceGammaRamp(hdc, ramp)) any = true; } catch { }
                try { DeleteDC(hdc); } catch { }
            }
            return any;
        }
    }

    // ---------------- 系统音量 / 麦克风 (Core Audio) ----------------
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        void _EnumAudioEndpoints();
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
        void _GetDevice();
        void _RegisterEndpointNotificationCallback();
        void _UnregisterEndpointNotificationCallback();
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        void _OpenPropertyStore();
        void _GetId();
        void _GetState();
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        void _RegisterControlChangeNotify();
        void _UnregisterControlChangeNotify();
        void _GetChannelCount();
        void _SetMasterVolumeLevel();
        [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        void _GetMasterVolumeLevel();
        [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
        void _SetChannelVolumeLevel();
        void _SetChannelVolumeLevelScalar();
        void _GetChannelVolumeLevel();
        void _GetChannelVolumeLevelScalar();
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        void _GetVolumeStepInfo();
        void _VolumeStepUp();
        void _VolumeStepDown();
        void _QueryHardwareSupport();
        void _GetVolumeRange();
    }

    static class Audio
    {
        const int eRender = 0, eCapture = 1, eConsole = 0, CLSCTX_ALL = 23;

        // 原版把 endpoint 永久缓存：插拔耳机/切换默认设备后还控制旧设备，且 COM 对象不释放。
        // 现在：缓存保留（拖滑杆不反复建 COM），但调用失败即失效重取，同步定时器也会定期刷新。
        static IAudioEndpointVolume _vol, _mic;

        static void Release(ref IAudioEndpointVolume e)
        {
            if (e == null) return;
            try { Marshal.ReleaseComObject(e); } catch { }
            e = null;
        }

        public static void RefreshEndpoints()
        {
            Release(ref _vol);
            Release(ref _mic);
        }

        static IAudioEndpointVolume GetEndpoint(int flow)
        {
            IMMDeviceEnumerator en = null;
            IMMDevice dev = null;
            try
            {
                en = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                if (en.GetDefaultAudioEndpoint(flow, eConsole, out dev) != 0 || dev == null) return null;
                Guid iid = typeof(IAudioEndpointVolume).GUID;
                object o;
                if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out o) != 0 || o == null) return null;
                return (IAudioEndpointVolume)o;
            }
            catch { return null; }
            finally
            {
                if (dev != null) { try { Marshal.ReleaseComObject(dev); } catch { } }
                if (en != null) { try { Marshal.ReleaseComObject(en); } catch { } }
            }
        }

        // flow: 0=播放 1=麦克风。取缓存，失败由调用方 Invalidate 后重试一次。
        static IAudioEndpointVolume Endpoint(int flow)
        {
            if (flow == eRender) { if (_vol == null) _vol = GetEndpoint(eRender); return _vol; }
            if (_mic == null) _mic = GetEndpoint(eCapture);
            return _mic;
        }

        static void Invalidate(int flow)
        {
            if (flow == eRender) Release(ref _vol); else Release(ref _mic);
        }

        static int GetPct(int flow)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                IAudioEndpointVolume e = Endpoint(flow);
                if (e == null) return -1;
                try
                {
                    float f;
                    if (e.GetMasterVolumeLevelScalar(out f) == 0)
                        return (int)Math.Round(f * 100f);
                }
                catch { }
                Invalidate(flow);
            }
            return -1;
        }

        static void SetPct(int flow, int pct)
        {
            if (pct < 0) pct = 0;
            if (pct > 100) pct = 100;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                IAudioEndpointVolume e = Endpoint(flow);
                if (e == null) return;
                try
                {
                    Guid g = Guid.Empty;
                    if (e.SetMasterVolumeLevelScalar(pct / 100f, ref g) == 0) return;
                }
                catch { }
                Invalidate(flow);
            }
        }

        static bool GetMute(int flow)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                IAudioEndpointVolume e = Endpoint(flow);
                if (e == null) return false;
                try
                {
                    bool b;
                    if (e.GetMute(out b) == 0) return b;
                }
                catch { }
                Invalidate(flow);
            }
            return false;
        }

        static void SetMute(int flow, bool m)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                IAudioEndpointVolume e = Endpoint(flow);
                if (e == null) return;
                try
                {
                    Guid g = Guid.Empty;
                    if (e.SetMute(m, ref g) == 0) return;
                }
                catch { }
                Invalidate(flow);
            }
        }

        public static int Volume { get { return GetPct(eRender); } }
        public static void SetVolume(int p) { SetPct(eRender, p); }
        public static bool VolMuted { get { return GetMute(eRender); } }
        public static void ToggleVolMute() { SetMute(eRender, !GetMute(eRender)); }

        public static int MicLevel { get { return GetPct(eCapture); } }
        public static void SetMic(int p) { SetPct(eCapture, p); }
        public static bool MicMuted { get { return GetMute(eCapture); } }
        public static void ToggleMicMute() { SetMute(eCapture, !GetMute(eCapture)); }
    }

    // ---------------- 面板 ----------------
    public class DimPanel : Form
    {
        class Row
        {
            public TrackBar Bar;
            public Label Pct;
            public Button Mute;
        }

        Row rowB, rowV, rowM, rowW;
        Button eyeBtn, darkBtn, exitBtn, tipsDonate;
        CheckBox chkStartup, chkTop, chkAuto, chkDesk;
        Label lblAuto;
        NotifyIcon tray;
        ToolStripMenuItem trayShowItem, trayUpdateItem;
        Label updateLink;
        string updateUrl;
        bool updateCheckStarted;
        const string CurrentVersion = "1.4.3";
        const string LatestReleaseApi = "https://api.github.com/repos/asliwong/NightDim/releases/latest";
        const string LatestReleasePage = "https://github.com/asliwong/NightDim/releases/latest";
        ToolTip tips;
        System.Windows.Forms.Timer sync, cmdTimer, deskTimer, pubTimer, guardTimer;
        string widgetDir, stateFile, cmdFile;
        long cmdStamp; bool pubBusy; long cmdPos = -1;
        bool dragB, dragV, dragM, dragging;
        bool eyeOn, pinned, pendingPin;
        // 钉死桌面状态：deskOn=开关，deskAttached=已应用钉桌面样式/owner，deskOwner=Progman 句柄
        bool deskOn, deskAttached, wantVisible = true, quitting, deskRaiseOnce;
        Rectangle lastScreenRect;
        bool hasLastScreenRect;
        IntPtr deskOwner = IntPtr.Zero;
        IntPtr fgHook = IntPtr.Zero, minHook = IntPtr.Zero;
        WinEventProc winEventProc;   // 必须持有引用，否则委托被 GC 后钩子回调崩溃
        bool suppressBar, loadingCfg, schedEyeOn, pendingHwFix, showThreadStarted;
        bool? lastInWin;
        DateTime lastWatchLog = DateTime.MinValue, lastDeskLog = DateTime.MinValue, lastGuardLog = DateTime.MinValue;
        int savedBright, savedWarm;
        string cfgDir, pinFile, startupLnk, schedFile, deskFile, posFile;
        Point dragStartCursor, dragStartLoc;

        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        const int WM_HOTKEY = 0x0312;
        const uint MOD_ALT = 1, MOD_CONTROL = 2;

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

        // ---- 钉死桌面 (Win32) ----
        [DllImport("user32.dll", CharSet = CharSet.Auto)] static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder buf, int max);
        [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr hWnd);
        [DllImport("user32.dll")] static extern IntPtr SetParent(IntPtr child, IntPtr parent);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
        [DllImport("user32.dll")] static extern IntPtr GetTopWindow(IntPtr hWnd);
        [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hWnd, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hWnd, int index, int value);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")] static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int index, IntPtr value);
        [DllImport("user32.dll", EntryPoint = "SetWindowLong")] static extern int SetWindowLong32(IntPtr hWnd, int index, int value);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] static extern uint RegisterWindowMessage(string msg);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool InvalidateRect(IntPtr h, IntPtr r, bool erase);

        delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);

        [StructLayout(LayoutKind.Sequential)]
        struct WRECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out WRECT rect);

        [StructLayout(LayoutKind.Sequential)]
        struct WINDOWPOS
        {
            public IntPtr hwnd;
            public IntPtr hwndInsertAfter;
            public int x, y, cx, cy;
            public uint flags;
        }

        const int GWL_STYLE = -16, GWL_EXSTYLE = -20, GWL_HWNDPARENT = -8;
        const int WS_CHILD = 0x40000000;
        const int WS_POPUP = unchecked((int)0x80000000);
        const int WS_MINIMIZEBOX = 0x00020000, WS_MAXIMIZEBOX = 0x00010000;
        const int WS_EX_TOPMOST = 0x00000008, WS_EX_TOOLWINDOW = 0x00000080, WS_EX_APPWINDOW = 0x00040000;
        const uint GW_HWNDNEXT = 2, GW_HWNDPREV = 3, GW_OWNER = 4;
        const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
        const uint SWP_FRAMECHANGED = 0x0020, SWP_SHOWWINDOW = 0x0040, SWP_HIDEWINDOW = 0x0080;
        const uint SWP_STATECHANGED = 0x8000;   // 未公开：最小化/最大化走 SetWindowPos 时带的标志
        static readonly IntPtr HWND_TOP = IntPtr.Zero;
        static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        const int WM_SIZE = 0x0005, SIZE_MINIMIZED = 1;
        const int WM_WINDOWPOSCHANGING = 0x0046;
        const int WM_SYSCOMMAND = 0x0112, SC_MINIMIZE = 0xF020;
        const int SW_SHOWNOACTIVATE = 4;        // 恢复最小化且不抢焦点（SW_SHOWNA=8 不恢复最小化，别用错）
        const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        const uint EVENT_SYSTEM_MINIMIZESTART = 0x0016, EVENT_SYSTEM_MINIMIZEEND = 0x0017;
        const uint WINEVENT_OUTOFCONTEXT = 0x0000;

        // 设/清 owner（不是 parent！窗口仍是顶层窗口，控件照常绘制）。
        // owned 窗口在 Z 序上恒在 owner 之上：owner=Progman 时 Win+D 把桌面提起也盖不住面板。
        static void SetOwner(IntPtr h, IntPtr owner)
        {
            if (IntPtr.Size == 8) SetWindowLongPtr64(h, GWL_HWNDPARENT, owner);
            else SetWindowLong32(h, GWL_HWNDPARENT, owner.ToInt32());
        }

        int taskbarCreatedMsg;

        EventWaitHandle showEv;

        int startHour = 22, startMin = 0, endHour = 7, endMin = 0;

        public DimPanel(string[] args)
        {
            cfgDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NightDim");
            Directory.CreateDirectory(cfgDir);
            pinFile = Path.Combine(cfgDir, "pin.txt");
            schedFile = Path.Combine(cfgDir, "schedule.txt");
            deskFile = Path.Combine(cfgDir, "desk.txt");
            posFile = Path.Combine(cfgDir, "pos.txt");
            // 小组件通道路径提前定死，不再靠 PublishWidget 的副作用赋值
            widgetDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NightEye", "widget");
            stateFile = Path.Combine(widgetDir, "widget-state.json");
            cmdFile = Path.Combine(widgetDir, "command.json");
            try { taskbarCreatedMsg = (int)RegisterWindowMessage("TaskbarCreated"); } catch { }
            startupLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "屏幕亮度.lnk");

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            ClientSize = new Size(460, 300);
            BackColor = Color.FromArgb(30, 30, 33);
            StartPosition = FormStartPosition.Manual;
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - 500, wa.Bottom - 350);
            Point savedPos;
            if (TryLoadPos(out savedPos)) Location = savedPos;   // 记住上次拖到的位置（含副屏）
            ClampToScreens();
            DoubleBuffered = true;

            Label title = new Label();
            title.Text = "护眼 · 亮度 · 声音";
            title.ForeColor = Color.FromArgb(190, 190, 196);
            title.Font = new Font("Microsoft YaHei UI", 9F);
            title.SetBounds(16, 10, 240, 20);
            title.MouseDown += DragDown;
            title.MouseMove += DragMove;
            title.MouseUp += DragUp;
            Controls.Add(title);

            // 用带下划线的 Label 而不是 LinkLabel：绘制行为在各环境下更可控
            updateLink = new Label();
            updateLink.Text = "";
            updateLink.Visible = false;
            updateLink.ForeColor = Color.FromArgb(140, 230, 180);
            updateLink.Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Underline);
            updateLink.TextAlign = ContentAlignment.MiddleRight;
            updateLink.AutoSize = false;
            updateLink.Cursor = Cursors.Hand;
            updateLink.SetBounds(222, 10, 200, 20);
            updateLink.Click += delegate { OpenUpdatePage(); };
            Controls.Add(updateLink);

            Button closeBtn = new Button();
            closeBtn.Text = "×";
            closeBtn.FlatStyle = FlatStyle.Flat;
            closeBtn.FlatAppearance.BorderSize = 0;
            closeBtn.ForeColor = Color.FromArgb(150, 150, 156);
            closeBtn.SetBounds(426, 4, 30, 26);
            closeBtn.Click += delegate { Hide(); };
            Controls.Add(closeBtn);

            rowB = MakeRow("亮", 34);
            rowV = MakeRow("音", 82);
            rowM = MakeRow("麦", 130);
            rowW = MakeRow("暖", 178);

            rowB.Mute.Visible = false;
            rowB.Bar.Minimum = 5;
            rowB.Bar.ValueChanged += delegate
            {
                rowB.Pct.Text = rowB.Bar.Value + "%";
                if (suppressBar) return;
                Mon.Set(rowB.Bar.Value);
                if (!eyeOn) SaveValue("bright.txt", rowB.Bar.Value.ToString());
                PublishSoon();
            };
            rowB.Bar.MouseDown += delegate { dragB = true; };
            rowB.Bar.MouseUp += delegate { dragB = false; };

            rowW.Mute.Visible = false;
            rowW.Bar.ValueChanged += delegate
            {
                rowW.Pct.Text = rowW.Bar.Value + "%";
                if (suppressBar) return;
                Warm.Apply(rowW.Bar.Value);
                if (!eyeOn) SaveValue("warm.txt", rowW.Bar.Value.ToString());
                PublishSoon();
            };

            rowV.Bar.ValueChanged += delegate
            {
                rowV.Pct.Text = rowV.Bar.Value + "%";
                if (suppressBar) return;
                Audio.SetVolume(rowV.Bar.Value);
                PublishSoon();
            };
            rowV.Bar.MouseDown += delegate { dragV = true; };
            rowV.Bar.MouseUp += delegate { dragV = false; };
            rowV.Mute.Click += delegate { Audio.ToggleVolMute(); RefreshMute(); PublishWidget(); };

            rowM.Bar.ValueChanged += delegate
            {
                rowM.Pct.Text = rowM.Bar.Value + "%";
                if (suppressBar) return;
                Audio.SetMic(rowM.Bar.Value);
                PublishSoon();
            };
            rowM.Bar.MouseDown += delegate { dragM = true; };
            rowM.Bar.MouseUp += delegate { dragM = false; };
            rowM.Mute.Click += delegate { Audio.ToggleMicMute(); RefreshMute(); PublishWidget(); };

            eyeBtn = new Button();
            eyeBtn.FlatStyle = FlatStyle.Flat;
            eyeBtn.FlatAppearance.BorderColor = Color.FromArgb(90, 160, 120);
            eyeBtn.ForeColor = Color.FromArgb(140, 230, 180);
            eyeBtn.Font = new Font("Microsoft YaHei UI", 9F);
            eyeBtn.SetBounds(14, 222, 130, 34);
            eyeBtn.Click += delegate { SetEye(!eyeOn); };
            Controls.Add(eyeBtn);

            darkBtn = new Button();
            darkBtn.FlatStyle = FlatStyle.Flat;
            darkBtn.FlatAppearance.BorderColor = Color.FromArgb(70, 70, 76);
            darkBtn.ForeColor = Color.FromArgb(210, 210, 216);
            darkBtn.Font = new Font("Microsoft YaHei UI", 9F);
            darkBtn.SetBounds(152, 222, 104, 34);
            darkBtn.Click += delegate { ToggleDark(); };
            Controls.Add(darkBtn);

            Button donateBtn = new Button();
            donateBtn.Text = "支持一下";
            donateBtn.FlatStyle = FlatStyle.Flat;
            donateBtn.FlatAppearance.BorderColor = Color.FromArgb(70, 70, 76);
            donateBtn.ForeColor = Color.FromArgb(140, 230, 180);
            donateBtn.Font = new Font("Microsoft YaHei UI", 9F);
            donateBtn.SetBounds(264, 222, 120, 34);
            donateBtn.Click += delegate { ShowDonate(); };
            Controls.Add(donateBtn);
            tipsDonate = donateBtn;

            exitBtn = new Button();
            exitBtn.Text = "退出";
            exitBtn.FlatStyle = FlatStyle.Flat;
            exitBtn.FlatAppearance.BorderSize = 0;
            exitBtn.ForeColor = Color.FromArgb(120, 120, 126);
            exitBtn.SetBounds(396, 222, 50, 34);
            exitBtn.Click += delegate { Quit(); };
            Controls.Add(exitBtn);

            chkStartup = new CheckBox();
            chkStartup.Text = "开机自启";
            chkStartup.ForeColor = Color.FromArgb(210, 210, 216);
            chkStartup.Font = new Font("Microsoft YaHei UI", 8.5F);
            chkStartup.SetBounds(14, 266, 78, 24);
            // 快捷方式在但指向旧路径（exe 挪过窝）时自动修复，而不是勾着却不生效
            bool lnkExists = File.Exists(startupLnk);
            chkStartup.Checked = lnkExists;
            chkStartup.CheckedChanged += delegate { if (!loadingCfg) SetStartup(chkStartup.Checked); };
            Controls.Add(chkStartup);
            if (lnkExists && !StartupPointsHere()) SetStartup(true);

            chkDesk = new CheckBox();
            chkDesk.Text = "钉死桌面";
            chkDesk.ForeColor = Color.FromArgb(140, 230, 180);
            chkDesk.Font = new Font("Microsoft YaHei UI", 8.5F);
            chkDesk.SetBounds(94, 266, 78, 24);
            chkDesk.CheckedChanged += delegate { if (!loadingCfg) SetDesk(chkDesk.Checked, true); };
            Controls.Add(chkDesk);

            chkTop = new CheckBox();
            chkTop.Text = "不置顶";
            chkTop.ForeColor = Color.FromArgb(210, 210, 216);
            chkTop.Font = new Font("Microsoft YaHei UI", 8.5F);
            chkTop.SetBounds(174, 266, 64, 24);
            chkTop.CheckedChanged += delegate { Pin(chkTop.Checked); };
            Controls.Add(chkTop);

            chkAuto = new CheckBox();
            chkAuto.Text = "定时护眼";
            chkAuto.ForeColor = Color.FromArgb(210, 210, 216);
            chkAuto.Font = new Font("Microsoft YaHei UI", 8.5F);
            chkAuto.SetBounds(240, 266, 78, 24);
            chkAuto.CheckedChanged += delegate
            {
                if (loadingCfg) return;
                SaveSchedule();
                lastInWin = null;                 // 立刻按当前时段重新判定
                if (chkAuto.Checked) CheckSchedule();
                else if (schedEyeOn && eyeOn) { SetEyeCore(false); schedEyeOn = false; }
            };
            Controls.Add(chkAuto);

            tips = new ToolTip();
            tips.SetToolTip(chkDesk, "钉在桌面上：Win+D 不消失，别的窗口能盖住它，不置顶");
            tips.SetToolTip(chkTop, "普通窗口但不置顶（钉死桌面开时此项失效）");

            lblAuto = new Label();
            lblAuto.ForeColor = Color.FromArgb(140, 200, 255);
            lblAuto.Font = new Font("Microsoft YaHei UI", 8.5F);
            lblAuto.TextAlign = ContentAlignment.MiddleLeft;
            lblAuto.SetBounds(320, 266, 126, 24);
            lblAuto.Cursor = Cursors.Hand;
            lblAuto.Click += delegate { EditSchedule(); };
            Controls.Add(lblAuto);

            MouseDown += DragDown;
            MouseMove += DragMove;
            MouseUp += DragUp;

            tray = new NotifyIcon();
            tray.Text = "护眼·亮度·声音 v" + CurrentVersion + "  Ctrl+Alt+N";
            tray.Icon = SystemIcons.Information;
            tray.Visible = true;
            ContextMenuStrip menu = new ContextMenuStrip();
            trayShowItem = new ToolStripMenuItem("显示面板", null, delegate { if (Visible) Hide(); else Pop(); });
            menu.Items.Add(trayShowItem);
            trayUpdateItem = new ToolStripMenuItem("有新版，点击下载", null, delegate { OpenUpdatePage(); });
            trayUpdateItem.Visible = false;
            menu.Items.Add(trayUpdateItem);
            menu.Items.Add("一键护眼", null, delegate { SetEye(!eyeOn); });
            menu.Items.Add("退出", null, delegate { Quit(); });
            menu.Opening += delegate { trayShowItem.Text = Visible ? "隐藏面板" : "显示面板"; };
            tray.ContextMenuStrip = menu;
            tray.MouseDoubleClick += delegate { Pop(); };
            tray.BalloonTipClicked += delegate { OpenUpdatePage(); };

            Mon.Open();

            int b = ReadInt("bright.txt", -1);
            if (b < 0)
            {
                int cur = Mon.Get();
                b = cur > 0 ? cur : 70;
            }
            SetBar(rowB, b);
            Mon.Set(rowB.Bar.Value);

            int w = ReadInt("warm.txt", 0);
            SetBar(rowW, w);
            Warm.Apply(rowW.Bar.Value);

            int vv = Audio.Volume;
            if (vv >= 0) SetBar(rowV, vv);
            else { rowV.Bar.Enabled = false; rowV.Mute.Enabled = false; rowV.Pct.Text = "—"; }

            int mv = Audio.MicLevel;
            if (mv >= 0) SetBar(rowM, mv);
            else { rowM.Bar.Enabled = false; rowM.Mute.Enabled = false; rowM.Pct.Text = "—"; }

            LoadSchedule();
            RefreshMute();
            UpdateDarkText();
            UpdateEyeText();
            CheckSchedule();   // 启动就在护眼时段内则立刻生效，不等 20 秒同步

            // 钉死桌面默认开（desk.txt 不存在即开）；写过 0 才关
            bool deskInit = true;
            try { if (File.Exists(deskFile)) deskInit = File.ReadAllText(deskFile).Trim() != "0"; } catch { }
            loadingCfg = true; chkDesk.Checked = deskInit; loadingCfg = false;
            SetDesk(deskInit, false);

            if (File.Exists(pinFile)) { pendingPin = true; chkTop.Checked = true; }
            foreach (string a in args)
            {
                if (a == "-desk") { loadingCfg = true; chkDesk.Checked = true; loadingCfg = false; SetDesk(true, false); }
                if (a == "-nodesk") { loadingCfg = true; chkDesk.Checked = false; loadingCfg = false; SetDesk(false, false); }
                if (a == "-pin")
                {
                    // 旧参数：不置顶。与钉桌面冲突时以 -pin 为准，本次不钉桌面
                    loadingCfg = true; chkDesk.Checked = false; loadingCfg = false; SetDesk(false, false);
                    pendingPin = true; chkTop.Checked = true;
                }
                if (a == "-eye") SetEye(true);
            }

            if (!deskOn && pinned) TopMost = false;   // 不置顶模式首次显示前就去掉置顶，免得闪一下

            sync = new System.Windows.Forms.Timer();
            sync.Interval = 20000;
            sync.Tick += delegate { SyncFromSystem(); CheckSchedule(); };
            sync.Start();

            cmdTimer = new System.Windows.Forms.Timer();
            cmdTimer.Interval = 150;
            cmdTimer.Tick += delegate { WatchCommand(); };
            cmdTimer.Start();

            // 钉桌面守护：250ms 巡检（Win+D 后快速恢复，2 秒太慢用户会以为没了）；
            // 顺带处理资源管理器重启、睡眠唤醒/显示设置变化后的硬件重开
            deskTimer = new System.Windows.Forms.Timer();
            deskTimer.Interval = 250;
            deskTimer.Tick += delegate { HouseTick(); };
            deskTimer.Start();

            // 前台变化/最小化事件后延迟 120ms 再沉底：Win+D 时桌面提起发生在事件之后，
            // 立即处理可能赶在桌面提起之前，延迟一拍 + 250ms 巡检双保险
            guardTimer = new System.Windows.Forms.Timer();
            guardTimer.Interval = 120;
            guardTimer.Tick += delegate { guardTimer.Stop(); DeskGuard(true); };

            pubTimer = new System.Windows.Forms.Timer();
            pubTimer.Interval = 350;
            pubTimer.Tick += delegate { pubTimer.Stop(); PublishWidget(); };

            try
            {
                SystemEvents.PowerModeChanged += OnPowerMode;
                SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            }
            catch { }

            ClearQueue();
            PublishWidget();
        }

        // 启动时把读指针放到末尾：面板没开的时候点的按钮不该在开机后一次性全部回放
        void ClearQueue()
        {
            try
            {
                string lg = Path.Combine(widgetDir, "commands.log");
                cmdPos = File.Exists(lg) ? new FileInfo(lg).Length : 0;
                string q = Path.Combine(widgetDir, "queue");
                if (Directory.Exists(q))
                {
                    foreach (string p in Directory.GetFiles(q, "cmd-*.json")) { try { File.Delete(p); } catch { } }
                }
                if (File.Exists(cmdFile)) { try { File.Delete(cmdFile); } catch { } }
                Log("启动，读指针定位到 " + cmdPos);
            }
            catch { }
        }

        static int Clamp(TrackBar tb, int v)
        {
            if (v < tb.Minimum) return tb.Minimum;
            if (v > tb.Maximum) return tb.Maximum;
            return v;
        }

        Row MakeRow(string caption, int top)
        {
            Row r = new Row();

            Label cap = new Label();
            cap.Text = caption;
            cap.ForeColor = Color.FromArgb(150, 150, 156);
            cap.Font = new Font("Microsoft YaHei UI", 9F);
            cap.TextAlign = ContentAlignment.MiddleCenter;
            cap.SetBounds(4, top + 4, 22, 22);
            Controls.Add(cap);

            r.Bar = new TrackBar();
            r.Bar.Minimum = 0;
            r.Bar.Maximum = 100;
            r.Bar.TickStyle = TickStyle.None;
            r.Bar.SetBounds(24, top, 314, 32);
            Controls.Add(r.Bar);

            r.Pct = new Label();
            r.Pct.ForeColor = Color.FromArgb(255, 190, 90);
            r.Pct.Font = new Font("Consolas", 11F, FontStyle.Bold);
            r.Pct.TextAlign = ContentAlignment.MiddleRight;
            r.Pct.SetBounds(342, top + 3, 54, 26);
            Controls.Add(r.Pct);

            r.Mute = new Button();
            r.Mute.Text = "开";
            r.Mute.FlatStyle = FlatStyle.Flat;
            r.Mute.FlatAppearance.BorderColor = Color.FromArgb(64, 64, 70);
            r.Mute.ForeColor = Color.FromArgb(200, 200, 206);
            r.Mute.Font = new Font("Microsoft YaHei UI", 9F);
            r.Mute.SetBounds(400, top + 3, 42, 26);
            Controls.Add(r.Mute);

            return r;
        }

        // 程序化设滑杆：只更新界面，不回触发硬件写入/存盘（调用方自己显式 Apply）
        void SetBar(Row r, int v)
        {
            suppressBar = true;
            try { r.Bar.Value = Clamp(r.Bar, v); }
            finally { suppressBar = false; }
            r.Pct.Text = r.Bar.Value + "%";
        }

        // 拖滑杆时状态文件防抖写，避免每格都写盘惊动小组件
        void PublishSoon()
        {
            if (pubTimer == null) { PublishWidget(); return; }
            pubTimer.Stop();
            pubTimer.Start();
        }

        void PublishWidget()
        {
            if (pubBusy) return;
            pubBusy = true;
            try
            {
                Directory.CreateDirectory(widgetDir);

                string ie = eyeOn ? "（护眼）" : "";
                string value = "亮度 " + rowB.Bar.Value + "% " + ie;
                string sub = "暖光 " + rowW.Bar.Value + "% · 音量 " + rowV.Pct.Text + " · 麦 " + rowM.Pct.Text;

                string json = "{\"version\":1,\"updatedAt\":\"" + DateTime.Now.ToString("o") +
                              "\",\"template\":\"control\",\"data\":{\"title\":\"护眼面板 · 点按钮直接调\"," +
                              "\"value\":\"" + value.Replace("\"", "") + "\",\"sub\":\"" + sub.Replace("\"", "") + "\"}}";

                string tmp = stateFile + ".tmp";
                File.WriteAllText(tmp, json, new System.Text.UTF8Encoding(false));
                // 原子替换，读者不会撞见文件不存在的瞬间（原版先删后移有空窗）
                if (File.Exists(stateFile)) File.Replace(tmp, stateFile, null);
                else File.Move(tmp, stateFile);
            }
            catch { }
            finally { pubBusy = false; }
        }

        void WatchCommand()
        {
            try
            {
                string dir = widgetDir;

                // 主通道：追加日志 + 读指针。
                // 每按一次按钮，provider 往 commands.log 追加一行 verb；面板只按字节偏移往后读。
                // 不做“先删文件再执行”，所以不存在“文件删了、指令没执行”的丢单。
                string lg = Path.Combine(dir, "commands.log");
                if (File.Exists(lg))
                {
                    using (FileStream fs = new FileStream(lg, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        long len = fs.Length;
                        if (cmdPos < 0 || cmdPos > len) cmdPos = len;
                        if (len > cmdPos)
                        {
                            // 单次最多读 64KB，防止日志异常膨胀时一次性分配巨型数组卡死 UI
                            long want = Math.Min(len - cmdPos, 65536);
                            fs.Seek(cmdPos, SeekOrigin.Begin);
                            byte[] buf = new byte[want];
                            int read = fs.Read(buf, 0, buf.Length);
                            int lastNl = -1;
                            for (int i = read - 1; i >= 0; i--) { if (buf[i] == 10) { lastNl = i; break; } }
                            if (lastNl >= 0)
                            {
                                string text = System.Text.Encoding.UTF8.GetString(buf, 0, lastNl + 1);
                                cmdPos += lastNl + 1;
                                foreach (string raw in text.Split('\n'))
                                {
                                    string v = raw.Trim();
                                    if (v.Length == 0) continue;
                                    ApplyVerb(v);
                                }
                            }
                            else if (read == buf.Length && len - cmdPos > buf.Length)
                            {
                                cmdPos += read;   // 超长无换行的垃圾行，跳过免得永远堵住
                            }
                        }
                    }
                }

                // 兼容：老版本留下的一次性指令文件（先执行，再删）
                string q = Path.Combine(dir, "queue");
                if (Directory.Exists(q))
                {
                    string[] files = Directory.GetFiles(q, "cmd-*.json");
                    if (files.Length > 0)
                    {
                        Array.Sort(files, StringComparer.Ordinal);
                        foreach (string f in files)
                        {
                            string v = ReadVerbFrom(f);
                            if (v.Length > 0) ApplyVerb(v);
                            try { File.Delete(f); } catch { }
                        }
                    }
                }

                if (!File.Exists(cmdFile)) return;
                long t = File.GetLastWriteTimeUtc(cmdFile).Ticks;
                if (t == cmdStamp) return;
                cmdStamp = t;
                string legacy = ReadVerbFrom(cmdFile);
                if (legacy.Length > 0) ApplyVerb(legacy);
                try { File.Delete(cmdFile); } catch { }
            }
            catch (Exception ex)
            {
                // 150ms 轮询下持续异常会把日志刷爆，限流到一分钟一条
                if ((DateTime.Now - lastWatchLog).TotalSeconds > 60)
                {
                    lastWatchLog = DateTime.Now;
                    Log("!! WatchCommand 异常: " + ex.Message);
                }
            }
        }

        static string ReadVerbFrom(string path)
        {
            string text = File.ReadAllText(path);
            int iv = text.IndexOf("\"verb\"", StringComparison.Ordinal);
            if (iv < 0) return "";
            int colon = text.IndexOf(':', iv);
            if (colon < 0) return "";
            int q1 = text.IndexOf('"', colon + 1);
            if (q1 < 0) return "";
            int q2 = text.IndexOf('"', q1 + 1);
            if (q2 <= q1) return "";
            return text.Substring(q1 + 1, q2 - q1 - 1);
        }

        void ApplyVerb(string verb)
        {
            int before = rowB.Bar.Value;
            try
            {
                switch (verb)
                {
                    case "eye": SetEye(!eyeOn); break;

                    case "b-":
                    case "b+":
                        {
                            // 以硬件真实值为基准，避免滑杆和实际背光脱节后越点越偏
                            int cur = Mon.Get();
                            if (cur < 0) cur = rowB.Bar.Value;
                            int step = verb == "b+" ? 20 : -20;
                            int nb = cur + step;
                            if (nb < rowB.Bar.Minimum) nb = rowB.Bar.Minimum;
                            if (nb > rowB.Bar.Maximum) nb = rowB.Bar.Maximum;

                            SetBar(rowB, nb);
                            Mon.Set(nb);
                            Thread.Sleep(60);
                            int chk = Mon.Get();
                            if (chk >= 0 && Math.Abs(chk - nb) > 2)
                            {
                                Mon.Set(nb);                        // 第一次没吃进去，重试一次
                                Thread.Sleep(80);
                                chk = Mon.Get();
                            }
                            if (chk >= 0) SetBar(rowB, chk);
                            Log("b " + verb + " " + cur + " -> " + nb + " 实际 " + chk);
                        }
                        break;

                    case "w-":
                    case "w+":
                        {
                            int step = verb == "w+" ? 20 : -20;
                            int nw = rowW.Bar.Value + step;
                            if (nw < 0) nw = 0;
                            if (nw > 100) nw = 100;
                            SetBar(rowW, nw);
                            Warm.Apply(nw);
                            Log("w " + verb + " -> " + nw);
                        }
                        break;

                    case "v-":
                    case "v+":
                        {
                            int cv = Audio.Volume;
                            if (cv < 0) cv = rowV.Bar.Value;
                            int nv = cv + (verb == "v+" ? 10 : -10);
                            if (nv < 0) nv = 0;
                            if (nv > 100) nv = 100;
                            SetBar(rowV, nv);
                            Audio.SetVolume(nv);
                            Log("v " + verb + " -> " + nv);
                        }
                        break;

                    case "dark": ToggleDark(); break;
                }
            }
            catch (Exception ex)
            {
                Log("!! " + verb + " 异常: " + ex.GetType().Name + " " + ex.Message);
            }
            if (verb.StartsWith("b") || verb == "eye")
            {
                if (Math.Abs(before - rowB.Bar.Value) > 0) Log("亮度 " + before + "% -> " + rowB.Bar.Value + "%");
            }
            PublishWidget();
        }

        // 指令执行留痕，出问题直接看这个文件，不用再猜
        void Log(string s)
        {
            try
            {
                Directory.CreateDirectory(cfgDir);
                string p = Path.Combine(cfgDir, "panel.log");
                if (File.Exists(p) && new FileInfo(p).Length > 200 * 1024)
                {
                    string old = p + ".old";
                    try { if (File.Exists(old)) File.Delete(old); File.Move(p, old); } catch { }
                }
                File.AppendAllText(p, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + s + "\r\n", new System.Text.UTF8Encoding(false));
            }
            catch { }
        }

        // 手动开关护眼：清掉“定时开的”标记，之后定时到点不会替用户做主
        void SetEye(bool on)
        {
            schedEyeOn = false;
            SetEyeCore(on);
        }

        void SetEyeCore(bool on)
        {
            if (on && !eyeOn)
            {
                savedBright = rowB.Bar.Value;
                savedWarm = rowW.Bar.Value;
                eyeOn = true;                       // 先置位，避免调滑杆时把护眼值写进配置文件
                int nb = Math.Min(savedBright, 55);
                SetBar(rowB, nb);
                Mon.Set(rowB.Bar.Value);
                int nw = Math.Max(savedWarm, 70);
                SetBar(rowW, nw);
                Warm.Apply(rowW.Bar.Value);
                try { tray.ShowBalloonTip(1200, "护眼已开", "亮度 " + rowB.Bar.Value + "% + 暖光 " + rowW.Bar.Value + "%，再点一下还原", ToolTipIcon.Info); } catch { }
            }
            else if (!on && eyeOn)
            {
                eyeOn = false;
                SetBar(rowB, savedBright);
                Mon.Set(rowB.Bar.Value);
                SetBar(rowW, savedWarm);
                Warm.Apply(rowW.Bar.Value);
                SaveValue("bright.txt", rowB.Bar.Value.ToString());
                SaveValue("warm.txt", rowW.Bar.Value.ToString());
            }
            UpdateEyeText();
            PublishWidget();
        }

        void UpdateEyeText()
        {
            eyeBtn.Text = eyeOn ? "护眼：开（还原）" : "一键护眼";
            eyeBtn.BackColor = eyeOn ? Color.FromArgb(24, 62, 46) : Color.FromArgb(30, 30, 33);
        }

        void LoadSchedule()
        {
            try
            {
                if (File.Exists(schedFile))
                {
                    string[] p = File.ReadAllText(schedFile).Split('|');
                    if (p.Length >= 3)
                    {
                        // 先解析时间再设勾选：原版先设 Checked 触发 SaveSchedule，
                        // 会用默认 22:00-07:00 把用户自定义时段覆盖掉
                        ParseTime(p[1], ref startHour, ref startMin);
                        ParseTime(p[2], ref endHour, ref endMin);
                        loadingCfg = true;
                        chkAuto.Checked = p[0] == "1";
                        loadingCfg = false;
                    }
                }
            }
            catch (Exception ex) { Log("读定时设置失败: " + ex.Message); }
            lblAuto.Text = FmtTime(startHour, startMin) + "-" + FmtTime(endHour, endMin);
        }

        void SaveSchedule()
        {
            try
            {
                File.WriteAllText(schedFile, (chkAuto.Checked ? "1" : "0") + "|" + FmtTime(startHour, startMin) + "|" + FmtTime(endHour, endMin));
            }
            catch { }
            lblAuto.Text = FmtTime(startHour, startMin) + "-" + FmtTime(endHour, endMin);
        }

        static bool ParseTime(string s, ref int h, ref int m)
        {
            string[] a = s.Trim().Split(':');
            if (a.Length == 2)
            {
                int hh, mm;
                if (int.TryParse(a[0], out hh) && int.TryParse(a[1], out mm)
                    && hh >= 0 && hh <= 23 && mm >= 0 && mm <= 59)
                {
                    h = hh; m = mm; return true;
                }
            }
            return false;
        }

        static string FmtTime(int h, int m) { return h.ToString("00") + ":" + m.ToString("00"); }

        void EditSchedule()
        {
            string cur = FmtTime(startHour, startMin) + "-" + FmtTime(endHour, endMin);
            string r = Microsoft.VisualBasic.Interaction.InputBox("输入护眼时段，例如 22:30-07:00", "定时护眼", cur);
            if (string.IsNullOrEmpty(r)) return;
            string[] p = r.Replace("－", "-").Replace("—", "-").Split('-');
            int sh = startHour, sm = startMin, eh = endHour, em = endMin;
            if (p.Length == 2 && ParseTime(p[0], ref sh, ref sm) && ParseTime(p[1], ref eh, ref em))
            {
                if (sh == eh && sm == em)
                {
                    MessageBox.Show("开始和结束时间不能相同。", "定时护眼");
                    return;
                }
                startHour = sh; startMin = sm; endHour = eh; endMin = em;
                loadingCfg = true; chkAuto.Checked = true; loadingCfg = false;
                SaveSchedule();
                lastInWin = null;
                CheckSchedule();
            }
            else
            {
                MessageBox.Show("格式不对，请输入例如 22:30-07:00", "定时护眼");
            }
        }

        void CheckSchedule()
        {
            if (!chkAuto.Checked) return;
            int nowMin = DateTime.Now.Hour * 60 + DateTime.Now.Minute;
            int s = startHour * 60 + startMin;
            int e = endHour * 60 + endMin;
            // 跨午夜（如 22:00-07:00）原版已处理；起止相同视为不启用（编辑时已拦截）
            bool inWin = s == e ? false : (s < e ? (nowMin >= s && nowMin < e) : (nowMin >= s || nowMin < e));
            // 只在进出时段的瞬间动作：原版每 20 秒强制纠正，用户手动开关会被立刻改回去
            if (lastInWin.HasValue && lastInWin.Value == inWin) return;
            lastInWin = inWin;
            if (inWin)
            {
                if (!eyeOn) { SetEyeCore(true); schedEyeOn = true; }
            }
            else
            {
                if (schedEyeOn && eyeOn) SetEyeCore(false);
                schedEyeOn = false;
            }
        }


        // ================= 钉死桌面 =================
        // Win+D（Show Desktop）的真实机制（微软 Old New Thing 有说明）：
        //   1) 先最小化所有「可最小化」的窗口（带 WS_MINIMIZEBOX 的）；
        //   2) 再把桌面窗口（Progman）提到 Z 序最前。
        // v1.4.0 为什么无效：只拦 WM_SYSCOMMAND/SC_MINIMIZE 挡不住第 2 步——面板沉在
        // HWND_BOTTOM（桌面之下），桌面一提起就把面板整个盖住；面板没被最小化、
        // IsIconic=false，2 秒巡检的 ShowWindow 恢复无事可做，反而每 2 秒再沉一次底，
        // 把面板重新埋到桌面下面。所以用户看到「按 Win+D 面板消失且不回来」。
        //
        // v1.4.1 多层防御（绝不 SetParent 挂 WorkerW/Progman——WinForms 顶层窗改子窗口后
        // 控件不绘制，黑/白窗，前车之鉴）：
        //   a) 去 WS_MINIMIZEBOX/WS_MAXIMIZEBOX + WS_EX_TOOLWINDOW：shell 不再把面板当
        //      可最小化窗口，Win+D/Win+M 第 1 步直接跳过它（面板本就是托盘程序，
        //      不进任务栏/Alt-Tab 无副作用；ShowInTaskbar=false 本来就带 TOOLWINDOW）。
        //   b) owner 设为 Progman（GWLP_HWNDPARENT，不是 parent，仍是顶层窗口）：
        //      owned 窗口 Z 序恒在 owner 之上，Win+D 提起桌面也盖不住面板。
        //   c) Z 序沉到「桌面正上方」而不是 HWND_BOTTOM：普通窗口照样能盖住它、不置顶。
        //   d) WndProc 拦截：SC_MINIMIZE 吞掉；WM_WINDOWPOSCHANGING 里剥掉
        //      SWP_HIDEWINDOW 和最小化式的状态变更，并把抬升 Z 序的请求改写为沉到桌面正上方
        //      （点面板不会把它抬到别的窗口上面）；WM_SIZE/SIZE_MINIMIZED 立即恢复。
        //   e) WinEvent 钩子监听前台变化 + 最小化起止，事件后 120ms 沉底/恢复；
        //      250ms 巡检兜底：被最小化/隐藏就 SW_SHOWNOACTIVATE 无焦点恢复，
        //      掉到桌面之下就重新沉到桌面正上方，样式/owner 漂移就补回。
        // 关掉开关：清 owner、恢复 WS_MINIMIZEBOX、按「不置顶」恢复普通窗口行为。
        static string ClassOf(IntPtr h)
        {
            try
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder(64);
                if (GetClassName(h, sb, sb.Capacity) > 0) return sb.ToString();
            }
            catch { }
            return "";
        }

        // 桌面窗口 = Progman（shell 窗口）。缓存校验：资源管理器重启后句柄失效则重找。
        IntPtr FindDesktop()
        {
            try
            {
                if (deskOwner != IntPtr.Zero && IsWindow(deskOwner) && ClassOf(deskOwner) == "Progman")
                    return deskOwner;
                IntPtr p = FindWindow("Progman", null);
                if (p == IntPtr.Zero) p = GetShellWindow();
                if (p != IntPtr.Zero) deskOwner = p;
                return p;
            }
            catch { return IntPtr.Zero; }
        }

        void LogDeskThrottled(string msg)
        {
            if ((DateTime.Now - lastDeskLog).TotalSeconds > 60)
            {
                lastDeskLog = DateTime.Now;
                Log(msg);
            }
        }

        void LogGuardThrottled(string msg)
        {
            if ((DateTime.Now - lastGuardLog).TotalSeconds > 5)
            {
                lastGuardLog = DateTime.Now;
                Log(msg);
            }
        }

        Rectangle ScreenRect()
        {
            if (IsHandleCreated)
            {
                WRECT r;
                if (GetWindowRect(Handle, out r))
                    return new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
            }
            return new Rectangle(Location, Size);
        }

        // 句柄（重）建时就带对样式，免得先以可最小化形态闪现再被巡检修正
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                if (deskOn)
                {
                    cp.Style &= ~(WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_CHILD);
                    cp.ExStyle |= WS_EX_TOOLWINDOW;
                    cp.ExStyle &= ~(WS_EX_APPWINDOW | WS_EX_TOPMOST);
                }
                return cp;
            }
        }

        // 沉到桌面正上方该插在谁后面：桌面上方最低的那个非置顶窗口。
        // 不能无脑用桌面紧挨着的上一个窗口——那常常是置顶带里的任务栏，
        // 插到它后面会把面板带进置顶带（实测 exstyle 多出 WS_EX_TOPMOST）。
        // 桌面上方只有置顶窗口时用 HWND_NOTOPMOST：非置顶带最前、置顶带之后，
        // 正好在桌面之上，且此时没有普通窗口在桌面之上，不会盖住谁。
        // 返回 Handle 表示面板已在理想位置（桌面上方最低的非置顶窗口就是它自己）。
        IntPtr AboveDesktopInsertAfter()
        {
            IntPtr desk = FindDesktop();
            if (desk == IntPtr.Zero) return HWND_BOTTOM;
            int guard = 0;
            for (IntPtr h = GetWindow(desk, GW_HWNDPREV); h != IntPtr.Zero && guard++ < 10000; h = GetWindow(h, GW_HWNDPREV))
            {
                if (h == Handle) return Handle;
                if ((GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TOPMOST) == 0) return h;
            }
            return HWND_NOTOPMOST;
        }

        void SinkAboveDesktop()
        {
            if (!IsHandleCreated) return;
            IntPtr after = AboveDesktopInsertAfter();
            if (after == Handle) return;                 // 已在桌面正上方
            SetWindowPos(Handle, after, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        bool IsBelowDesktop()
        {
            IntPtr desk = FindDesktop();
            if (desk == IntPtr.Zero || !IsHandleCreated) return false;
            int guard = 0;
            for (IntPtr h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero && guard++ < 10000; h = GetWindow(h, GW_HWNDNEXT))
            {
                if (h == Handle) return false;           // 面板在桌面之上，正常
                if (h == desk) return true;              // 先撞到桌面：面板被桌面盖住了
            }
            return false;
        }

        void ApplyDeskStyles()
        {
            int style = GetWindowLong(Handle, GWL_STYLE);
            SetWindowLong(Handle, GWL_STYLE, (style & ~WS_CHILD & ~WS_MINIMIZEBOX & ~WS_MAXIMIZEBOX) | WS_POPUP);
            int ex = GetWindowLong(Handle, GWL_EXSTYLE);
            SetWindowLong(Handle, GWL_EXSTYLE, (ex | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW & ~WS_EX_TOPMOST);
        }

        // syncVis=false 用于句柄刚创建时（外层 Show 还没走完，不抢着改可见性）
        bool AttachDesk(bool syncVis)
        {
            if (!IsHandleCreated) return false;
            try
            {
                // 历史版本曾 SetParent 挂桌面层；若 somehow 还有父窗口，先脱离，绝不再挂
                if (GetParent(Handle) != IntPtr.Zero) SetParent(Handle, IntPtr.Zero);
                TopMost = false;
                ApplyDeskStyles();
                // 手动改过 exstyle 后 WinForms 的 TopMost 字段可能与真实样式脱节，
                // TopMost=false 未必真的退出置顶带，显式 HWND_NOTOPMOST 强制一次
                SetWindowPos(Handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                IntPtr desk = FindDesktop();
                if (desk != IntPtr.Zero && desk != Handle && GetWindow(Handle, GW_OWNER) != desk)
                    SetOwner(Handle, desk);
                deskAttached = true;
                if (syncVis && wantVisible)
                {
                    if (IsIconic(Handle) || !IsWindowVisible(Handle)) ShowWindow(Handle, SW_SHOWNOACTIVATE);
                    if (!Visible) Show();
                }
                SinkAboveDesktop();
                Invalidate(true); Update();
                return true;
            }
            catch (Exception ex) { LogDeskThrottled("钉死桌面失败: " + ex.Message); return false; }
        }

        void DetachDesk(bool syncVis)
        {
            deskAttached = false;
            if (!IsHandleCreated) { deskOwner = IntPtr.Zero; return; }
            try
            {
                Rectangle scr = ScreenRect();
                lastScreenRect = scr;
                hasLastScreenRect = true;
                if (GetWindow(Handle, GW_OWNER) != IntPtr.Zero) SetOwner(Handle, IntPtr.Zero);
                if (GetParent(Handle) != IntPtr.Zero) SetParent(Handle, IntPtr.Zero);
                // 恢复普通窗口：可最小化（TOOLWINDOW 保留，ShowInTaskbar=false 本来就有）
                int style = GetWindowLong(Handle, GWL_STYLE);
                SetWindowLong(Handle, GWL_STYLE, ((style & ~WS_CHILD) | WS_POPUP | WS_MINIMIZEBOX) & ~WS_MAXIMIZEBOX);
                SetWindowPos(Handle, chkTop.Checked ? HWND_NOTOPMOST : HWND_TOP,
                             scr.X, scr.Y, scr.Width, scr.Height, SWP_NOACTIVATE | SWP_FRAMECHANGED);
                TopMost = !chkTop.Checked;
                if (syncVis && wantVisible && !Visible) Show();
                Log("钉死桌面：已关闭，恢复普通窗口（" + (chkTop.Checked ? "不置顶" : "置顶") + "）");
            }
            catch (Exception ex) { LogDeskThrottled("关闭钉死桌面失败: " + ex.Message); }
            deskOwner = IntPtr.Zero;
        }

        void SetDesk(bool on, bool save)
        {
            deskOn = on;
            chkTop.Enabled = !on;      // 钉桌面时不置顶被覆盖，禁用防误解；原勾选保留，关钉桌面后恢复
            if (save)
            {
                try { File.WriteAllText(deskFile, on ? "1" : "0"); }
                catch (Exception ex) { Log("保存钉桌面设置失败: " + ex.Message); }
            }
            if (on)
            {
                TopMost = false;
                if (IsHandleCreated) AttachDesk(true);
                // 句柄未建：OnHandleCreated 里应用；失败由 250ms 巡检重试
            }
            else
            {
                if (IsHandleCreated) DetachDesk(true);
                else { TopMost = !chkTop.Checked; pendingPin = false; }
            }
        }

        // 钉桌面守护（250ms 巡检 + 事件后延迟调用）：恢复被最小化/隐藏的面板，
        // 把掉到桌面之下的面板重新沉到桌面正上方，补回漂移的样式/owner。
        // forceSink=true 时无条件沉底（前台变化后，含 Win+D 提起桌面）。
        void DeskGuard(bool forceSink)
        {
            if (quitting || !deskOn || !IsHandleCreated) return;
            try
            {
                int style = GetWindowLong(Handle, GWL_STYLE);
                int exStyle = GetWindowLong(Handle, GWL_EXSTYLE);
                if ((style & (WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_CHILD)) != 0
                    || (exStyle & WS_EX_TOPMOST) != 0)
                {
                    ApplyDeskStyles();
                    SetWindowPos(Handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                    forceSink = true;
                }
                IntPtr desk = FindDesktop();
                if (desk != IntPtr.Zero && desk != Handle && GetWindow(Handle, GW_OWNER) != desk)
                {
                    SetOwner(Handle, desk);              // 资源管理器重启后 owner 失效，补上
                    forceSink = true;
                }
                if (!wantVisible) return;                // 用户主动隐藏（×/托盘）时不自作主张显示
                if (IsIconic(Handle) || !IsWindowVisible(Handle))
                {
                    ShowWindow(Handle, SW_SHOWNOACTIVATE);   // 无焦点恢复，不抢前台
                    if (!Visible) Show();
                    SinkAboveDesktop();
                    Invalidate(true); Update();
                    LogGuardThrottled("钉死桌面：面板被最小化/隐藏，已恢复到桌面之上（Win+D 后应仍可见）");
                    return;
                }
                if (forceSink || IsBelowDesktop())
                {
                    bool below = IsBelowDesktop();
                    SinkAboveDesktop();
                    if (below) LogGuardThrottled("钉死桌面：面板被桌面盖住，已重新沉到桌面正上方");
                }
            }
            catch (Exception ex) { LogDeskThrottled("钉死桌面巡检异常: " + ex.Message); }
        }

        void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            // out-of-context 钩子回调在 UI 线程消息循环里执行，可直接碰定时器
            try
            {
                if (quitting || !deskOn) return;
                if (eventType == EVENT_SYSTEM_FOREGROUND && IsHandleCreated && hwnd == Handle) return;
                if ((eventType == EVENT_SYSTEM_MINIMIZESTART || eventType == EVENT_SYSTEM_MINIMIZEEND)
                    && (!IsHandleCreated || hwnd != Handle)) return;
                if (guardTimer != null) { guardTimer.Stop(); guardTimer.Start(); }
            }
            catch { }
        }

        void InstallWinEventHooks()
        {
            if (fgHook != IntPtr.Zero) return;
            try
            {
                if (winEventProc == null) winEventProc = new WinEventProc(OnWinEvent);
                fgHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND,
                                         IntPtr.Zero, winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT);
                minHook = SetWinEventHook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND,
                                          IntPtr.Zero, winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT);
                if (fgHook == IntPtr.Zero) Log("钉死桌面：前台变化钩子安装失败，靠 250ms 巡检兜底");
            }
            catch (Exception ex) { Log("钉死桌面：WinEvent 钩子异常 " + ex.Message + "，靠 250ms 巡检兜底"); }
        }

        // 每 250ms：硬件待修复项 + 钉桌面守护
        void HouseTick()
        {
            if (quitting) return;
            if (pendingHwFix)
            {
                pendingHwFix = false;
                try
                {
                    Mon.Open();
                    Warm.RefreshDevices();
                    if (!Warm.Apply(rowW.Bar.Value)) Log("暖光 gamma 应用失败（驱动可能拒绝）");
                    Audio.RefreshEndpoints();
                    ClampToScreens();
                    SyncFromSystem();
                }
                catch { }
            }
            if (!deskOn) return;
            try
            {
                if (!IsHandleCreated)
                {
                    // 资源管理器重启会把 owner=Progman 的面板句柄一起带走，
                    // 定时器窗口独立于面板句柄，靠它把面板句柄重建并重新钉桌面
                    Log("钉死桌面：面板句柄已丢失（资源管理器重启？），重建中");
                    bool want = wantVisible;   // 重建过程可能改动可见状态，以重建前的意愿为准
                    RecreateHandle();
                    wantVisible = want;
                    if (want) Show(); else Hide();
                    SyncFromSystem();
                    return;
                }
                if (!deskAttached) AttachDesk(true);
                else DeskGuard(false);
            }
            catch (Exception ex) { LogDeskThrottled("钉死桌面巡检异常: " + ex.Message); }
        }

        void OnPowerMode(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume) pendingHwFix = true;   // 唤醒后 DDC/gamma/音频句柄常失效
        }

        void OnDisplayChanged(object sender, EventArgs e)
        {
            pendingHwFix = true;   // 拔插显示器/改分辨率后重开 DDC、重刷 gamma、位置钳回屏幕内
        }

        // ---- 拖动（空白处 + 标题栏；桌面子窗口与普通窗口共用，增量算法与坐标系无关）----
        void DragDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            dragging = true;
            dragStartCursor = Cursor.Position;
            dragStartLoc = Location;
        }

        void DragMove(object sender, MouseEventArgs e)
        {
            if (!dragging) return;
            Point c = Cursor.Position;
            Location = new Point(dragStartLoc.X + c.X - dragStartCursor.X,
                                 dragStartLoc.Y + c.Y - dragStartCursor.Y);
        }

        void DragUp(object sender, MouseEventArgs e)
        {
            if (!dragging) return;
            dragging = false;
            ClampToScreens();
            SavePos();
        }

        // 至少留 80x40 在虚拟桌面内，免得拖没了/拔掉副屏后找不回来
        void ClampToScreens()
        {
            try
            {
                Rectangle scr = ScreenRect();
                Rectangle vs = SystemInformation.VirtualScreen;
                int dx = 0, dy = 0;
                if (scr.Right < vs.Left + 80) dx = vs.Left + 80 - scr.Right;
                else if (scr.Left > vs.Right - 80) dx = vs.Right - 80 - scr.Left;
                if (scr.Bottom < vs.Top + 40) dy = vs.Top + 40 - scr.Bottom;
                else if (scr.Top > vs.Bottom - 40) dy = vs.Bottom - 40 - scr.Top;
                if (dx != 0 || dy != 0) Location = new Point(Location.X + dx, Location.Y + dy);
            }
            catch { }
        }

        bool TryLoadPos(out Point pos)
        {
            pos = Point.Empty;
            try
            {
                if (!File.Exists(posFile)) return false;
                string[] a = File.ReadAllText(posFile).Trim().Split(',');
                int x, y;
                if (a.Length == 2 && int.TryParse(a[0], out x) && int.TryParse(a[1], out y))
                {
                    pos = new Point(x, y);
                    return true;
                }
            }
            catch { }
            return false;
        }

        void SavePos()
        {
            try
            {
                Rectangle scr = ScreenRect();   // 永远存屏幕坐标，挂/脱桌面都不受影响
                lastScreenRect = scr;
                hasLastScreenRect = true;
                File.WriteAllText(posFile, scr.X + "," + scr.Y);
            }
            catch { }
        }

        void Pin(bool on)
        {
            pinned = on;
            try
            {
                if (on) { if (!File.Exists(pinFile)) File.WriteAllText(pinFile, "1"); }
                else { if (File.Exists(pinFile)) File.Delete(pinFile); }
            }
            catch { }
            if (deskOn) { pendingPin = false; return; }   // 钉桌面开时不置顶只记录偏好，不动窗口（钉桌面本身就不置顶）
            if (!IsHandleCreated) { pendingPin = on; return; }
            TopMost = !on;
            Pop();
        }

        void SyncFromSystem()
        {
            if (!Visible) return;
            if (Control.MouseButtons == MouseButtons.None)
                dragB = dragV = dragM = false;   // 防 MouseUp 丢失后拖动标记卡死、同步永久停摆
            Audio.RefreshEndpoints();   // 定期重取默认设备，插拔耳机后跟得上
            int v = Audio.Volume;
            rowV.Bar.Enabled = v >= 0;
            rowV.Mute.Enabled = v >= 0;
            if (v >= 0) { if (!dragV && v != rowV.Bar.Value) SetBar(rowV, v); }
            else rowV.Pct.Text = "—";
            int m = Audio.MicLevel;
            rowM.Bar.Enabled = m >= 0;
            rowM.Mute.Enabled = m >= 0;
            if (m >= 0) { if (!dragM && m != rowM.Bar.Value) SetBar(rowM, m); }
            else rowM.Pct.Text = "—";
            if (!dragB && !eyeOn)
            {
                int b2 = Mon.Get();
                if (b2 > 0 && Math.Abs(b2 - rowB.Bar.Value) > 3) SetBar(rowB, b2);
            }
            RefreshMute();
        }

        void RefreshMute()
        {
            if (Audio.Volume < 0) { rowV.Mute.Text = "—"; }
            else
            {
                bool vm = Audio.VolMuted;
                rowV.Mute.Text = vm ? "静" : "开";
                rowV.Mute.ForeColor = vm ? Color.FromArgb(255, 110, 110) : Color.FromArgb(200, 200, 206);
            }
            if (Audio.MicLevel < 0) { rowM.Mute.Text = "—"; }
            else
            {
                bool mm = Audio.MicMuted;
                rowM.Mute.Text = mm ? "静" : "开";
                rowM.Mute.ForeColor = mm ? Color.FromArgb(255, 110, 110) : Color.FromArgb(200, 200, 206);
            }
        }

        // ---------------- 更新检测 (GitHub Releases) ----------------
        // 后台线程查 latest release，比较 tag 与当前版本；有新版才提示，
        // 无网/超时/API 异常/解析失败全部静默，绝不弹窗打扰、绝不影响面板本身。
        class UpdateWebClient : WebClient
        {
            protected override WebRequest GetWebRequest(Uri address)
            {
                WebRequest req = base.GetWebRequest(address);
                if (req != null) req.Timeout = 8000;
                return req;
            }
        }

        void CheckForUpdateAsync()
        {
            Thread t = new Thread(delegate()
            {
                try
                {
                    try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }   // TLS 1.2，GitHub 必需
                    string json;
                    using (UpdateWebClient wc = new UpdateWebClient())
                    {
                        wc.Encoding = System.Text.Encoding.UTF8;
                        wc.Headers[HttpRequestHeader.UserAgent] = "NightDim/" + CurrentVersion;   // GitHub API 无 UA 会 403
                        wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
                        json = wc.DownloadString(LatestReleaseApi);
                    }
                    string tag = JsonString(json, "tag_name");
                    if (string.IsNullOrEmpty(tag)) return;
                    if (!IsNewerVersion(tag, CurrentVersion)) return;
                    string url = JsonString(json, "html_url");
                    // 只认本仓库的链接，防止异常响应把用户带去别处
                    if (string.IsNullOrEmpty(url) ||
                        !url.StartsWith("https://github.com/asliwong/NightDim/", StringComparison.OrdinalIgnoreCase))
                        url = LatestReleasePage;
                    string ver = tag.Trim().TrimStart('v', 'V');
                    BeginInvoke(new MethodInvoker(delegate { ShowUpdate(ver, url); }));
                }
                catch { }   // 静默：无网、被墙、限流、没发过 release(404) 都当没事发生
            });
            t.IsBackground = true;
            t.Start();
        }

        void ShowUpdate(string ver, string url)
        {
            try
            {
                updateUrl = url;
                updateLink.Text = "有新版 v" + ver + "，点击下载";
                updateLink.Visible = true;
                trayUpdateItem.Text = "有新版 v" + ver + "，点击下载";
                trayUpdateItem.Visible = true;
                Log("更新检测：发现新版 v" + ver + "（当前 v" + CurrentVersion + "）");
                try { tray.ShowBalloonTip(8000, "NightDim 有新版 v" + ver, "当前 v" + CurrentVersion + "，点击打开下载页", ToolTipIcon.Info); } catch { }
            }
            catch { }
        }

        void ShowDonate()
        {
            // 自愿打赏：收款码嵌入 exe 资源，不打赏也全功能可用，只弹码不拦操作
            Form win = new Form();
            win.Text = "支持一下";
            win.FormBorderStyle = FormBorderStyle.FixedDialog;
            win.MaximizeBox = false;
            win.MinimizeBox = false;
            win.StartPosition = FormStartPosition.CenterScreen;
            win.ClientSize = new Size(340, 420);
            win.BackColor = Color.White;
            win.TopMost = true;
            Label tip = new Label();
            tip.Text = "觉得好用，微信扫码请作者喝杯茶\n不打赏也全功能可用，谢谢支持";
            tip.TextAlign = ContentAlignment.MiddleCenter;
            tip.Font = new Font("Microsoft YaHei UI", 10F);
            tip.SetBounds(10, 12, 320, 48);
            win.Controls.Add(tip);
            PictureBox pic = new PictureBox();
            pic.SetBounds(30, 66, 280, 280);
            pic.SizeMode = PictureBoxSizeMode.Zoom;
            try
            {
                using (Stream st = Assembly.GetExecutingAssembly().GetManifestResourceStream("donate_qr.png"))
                {
                    if (st != null) pic.Image = Image.FromStream(st);
                }
            }
            catch { }
            if (pic.Image == null)
            {
                Label miss = new Label();
                miss.Text = "收款码加载失败";
                miss.TextAlign = ContentAlignment.MiddleCenter;
                miss.SetBounds(30, 180, 280, 30);
                win.Controls.Add(miss);
            }
            win.Controls.Add(pic);
            Button ok = new Button();
            ok.Text = "关闭";
            ok.SetBounds(130, 360, 80, 34);
            ok.Click += delegate { win.Close(); };
            win.Controls.Add(ok);
            win.ShowDialog();
        }

        void OpenUpdatePage()
        {
            if (string.IsNullOrEmpty(updateUrl)) return;
            try { Process.Start(updateUrl); } catch { }
        }

        // 从 JSON 里取一个字符串字段（够用即可，不引第三方 JSON 库）
        static string JsonString(string json, string key)
        {
            if (string.IsNullOrEmpty(json)) return null;
            int i = json.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
            if (i < 0) return null;
            int colon = json.IndexOf(':', i + key.Length + 2);
            if (colon < 0) return null;
            int q1 = json.IndexOf('"', colon + 1);
            if (q1 < 0) return null;
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int k = q1 + 1; k < json.Length; k++)
            {
                char c = json[k];
                if (c == '\\' && k + 1 < json.Length) { sb.Append(json[k + 1]); k++; continue; }
                if (c == '"') return sb.ToString();
                sb.Append(c);
            }
            return null;
        }

        // tag 是否比当前版本新：容忍 v 前缀、缺段（1.5 = 1.5.0）、段尾后缀（2-beta 取 2）
        static bool IsNewerVersion(string tag, string current)
        {
            int[] a = ParseVersion(tag), b = ParseVersion(current);
            if (a == null || b == null) return false;
            for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                int x = i < a.Length ? a[i] : 0;
                int y = i < b.Length ? b[i] : 0;
                if (x != y) return x > y;
            }
            return false;
        }

        static int[] ParseVersion(string v)
        {
            if (string.IsNullOrEmpty(v)) return null;
            v = v.Trim().TrimStart('v', 'V');
            if (v.Length == 0) return null;
            string[] parts = v.Split('.');
            int[] nums = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                int n = 0; bool any = false;
                foreach (char c in parts[i])
                {
                    if (c < '0' || c > '9') break;
                    n = n * 10 + (c - '0'); any = true;
                }
                if (!any) return null;
                nums[i] = n;
            }
            return nums;
        }

        void Pop()
        {
            if (deskOn && IsHandleCreated && !deskAttached) AttachDesk(false);
            if (!deskOn && WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            Show();
            if (deskOn)
            {
                // 用户主动召唤（热键/托盘/再次运行）：临时抬到普通窗口之上（不置顶、不抢焦点），
                // 之后点别的窗口自然被盖住，前台变化时守护会把它沉回桌面正上方。
                try
                {
                    if (IsIconic(Handle)) ShowWindow(Handle, SW_SHOWNOACTIVATE);
                    deskRaiseOnce = true;
                    try { SetWindowPos(Handle, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE); }
                    finally { deskRaiseOnce = false; }
                    Invalidate(true);
                }
                catch { AttachDesk(true); }
            }
            else
            {
                if (!pinned) TopMost = true;
                BringToFront();
                try { SetForegroundWindow(Handle); } catch { }
            }
            SyncFromSystem();
        }

        int ReadInt(string file, int def)
        {
            try
            {
                string p = Path.Combine(cfgDir, file);
                if (File.Exists(p))
                {
                    int n;
                    if (int.TryParse(File.ReadAllText(p).Trim(), out n)) return n;
                }
            }
            catch { }
            return def;
        }

        void SaveValue(string file, string v)
        {
            try { File.WriteAllText(Path.Combine(cfgDir, file), v); } catch { }
        }

        bool IsDark()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (k == null) return false;
                    object o = k.GetValue("AppsUseLightTheme");
                    if (o == null) return false;
                    return Convert.ToInt32(o) == 0;
                }
            }
            catch { return false; }
        }

        void SetApps(bool dark)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    int val = dark ? 0 : 1;
                    k.SetValue("AppsUseLightTheme", val, RegistryValueKind.DWord);
                    k.SetValue("SystemUsesLightTheme", val, RegistryValueKind.DWord);
                }
                IntPtr r;
                SendMessageTimeout(new IntPtr(0xffff), 0x001A, IntPtr.Zero, "ImmersiveColorSet", 0x0002, 1000, out r);
            }
            catch (Exception ex) { Log("切换深色模式失败: " + ex.Message); }
        }

        void ToggleDark()
        {
            SetApps(!IsDark());
            UpdateDarkText();
        }

        void UpdateDarkText()
        {
            darkBtn.Text = IsDark() ? "深色：开" : "深色：关";
        }

        bool StartupPointsHere()
        {
            object shell = null, lnk = null;
            try
            {
                if (!File.Exists(startupLnk)) return false;
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                shell = Activator.CreateInstance(shellType);
                lnk = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { startupLnk });
                object target = lnk.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, lnk, null);
                return target != null && string.Equals(target.ToString(), Application.ExecutablePath, StringComparison.OrdinalIgnoreCase);
            }
            catch { return true; }   // 查不了就不折腾，免得误报
            finally
            {
                if (lnk != null) { try { Marshal.ReleaseComObject(lnk); } catch { } }
                if (shell != null) { try { Marshal.ReleaseComObject(shell); } catch { } }
            }
        }

        void SetStartup(bool on)
        {
            object shell = null, lnk = null;
            try
            {
                if (on)
                {
                    Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                    shell = Activator.CreateInstance(shellType);
                    lnk = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { startupLnk });
                    Type lt = lnk.GetType();
                    lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { Application.ExecutablePath });
                    lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk, new object[] { Path.GetDirectoryName(Application.ExecutablePath) });
                    lt.InvokeMember("Description", BindingFlags.SetProperty, null, lnk, new object[] { "护眼·亮度·声音 面板" });
                    lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
                }
                else
                {
                    if (File.Exists(startupLnk)) File.Delete(startupLnk);
                }
            }
            catch (Exception ex)
            {
                Log("设置开机自启失败: " + ex.Message);
                loadingCfg = true;
                chkStartup.Checked = File.Exists(startupLnk);   // 失败就把勾选改回真实状态，不骗人
                loadingCfg = false;
            }
            finally
            {
                if (lnk != null) { try { Marshal.ReleaseComObject(lnk); } catch { } }
                if (shell != null) { try { Marshal.ReleaseComObject(shell); } catch { } }
            }
        }

        void Quit()
        {
            if (quitting) return;
            quitting = true;
            SavePos();
            try { sync.Stop(); cmdTimer.Stop(); deskTimer.Stop(); pubTimer.Stop(); guardTimer.Stop(); } catch { }
            try
            {
                SystemEvents.PowerModeChanged -= OnPowerMode;
                SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            }
            catch { }
            try { Warm.Apply(0); } catch { }
            try { if (IsHandleCreated) UnregisterHotKey(Handle, 1); } catch { }
            try { if (fgHook != IntPtr.Zero) UnhookWinEvent(fgHook); } catch { }
            try { if (minHook != IntPtr.Zero) UnhookWinEvent(minHook); } catch { }
            fgHook = IntPtr.Zero; minHook = IntPtr.Zero;
            try { if (deskOn || deskAttached) DetachDesk(false); } catch { }
            try { Mon.Close(); } catch { }
            try { Audio.RefreshEndpoints(); } catch { }
            tray.Visible = false;
            tray.Dispose();
            Application.Exit();
        }

        protected override void SetVisibleCore(bool value)
        {
            wantVisible = value;   // 记住用户想不想看，句柄重建/重挂桌面后按此恢复
            base.SetVisibleCore(value);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { if (!RegisterHotKey(Handle, 1, MOD_CONTROL | MOD_ALT, (uint)Keys.N)) Log("Ctrl+Alt+N 注册失败，可能被别的程序占用"); } catch { }

            if (!showThreadStarted)
            {
                showThreadStarted = true;   // 句柄重建时不重复起线程（原版每次建句柄都多一条）
                try
                {
                    showEv = new EventWaitHandle(false, EventResetMode.AutoReset, "NightDim_ShowRequest");
                    Thread t = new Thread(delegate()
                    {
                        while (true)
                        {
                            showEv.WaitOne();
                            try { BeginInvoke(new MethodInvoker(delegate { Pop(); })); }
                            catch { break; }
                        }
                    });
                    t.IsBackground = true;
                    t.Start();
                }
                catch { }
            }

            if (!updateCheckStarted)
            {
                updateCheckStarted = true;   // 只在启动时查一次，句柄重建不重复查
                CheckForUpdateAsync();
            }

            InstallWinEventHooks();
            if (deskOn)
            {
                pendingPin = false;
                deskAttached = false;
                AttachDesk(false);   // 首次显示前就钉好，避免先闪一下浮窗；失败由巡检重试
                try
                {
                    BeginInvoke(new MethodInvoker(delegate
                    {
                        try { if (deskOn && deskAttached) { SinkAboveDesktop(); Invalidate(true); } } catch { }
                    }));
                }
                catch { }
            }
            else if (pendingPin)
            {
                pendingPin = false;
                BeginInvoke(new MethodInvoker(delegate { Pin(true); }));
            }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            try { UnregisterHotKey(Handle, 1); } catch { }
            if (deskOn && !quitting)
            {
                deskAttached = false;
                deskOwner = IntPtr.Zero;
                Log("钉死桌面：句柄被销毁（资源管理器重启？），巡检将重建");
            }
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (deskOn && !quitting)
            {
                // 最小化命令直接吞掉（Win+M / 系统菜单 / shell 发的 SC_MINIMIZE）
                if (m.Msg == WM_SYSCOMMAND && (m.WParam.ToInt32() & 0xFFF0) == SC_MINIMIZE)
                {
                    m.Result = IntPtr.Zero;
                    return;
                }
                // 绕过 SC_MINIMIZE 的最小化（ShowWindow SW_MINIMIZE 等）走到这里：
                // 剥掉隐藏标志和最小化式状态变更，窗口根本不进入最小化状态
                if (m.Msg == WM_WINDOWPOSCHANGING)
                {
                    try
                    {
                        WINDOWPOS wp = (WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(WINDOWPOS));
                        bool changed = false;
                        if (wantVisible)
                        {
                            if ((wp.flags & SWP_HIDEWINDOW) != 0)
                            {
                                wp.flags &= ~SWP_HIDEWINDOW;
                                wp.flags |= SWP_SHOWWINDOW;
                                changed = true;
                            }
                            bool minimizeLike = (wp.flags & SWP_STATECHANGED) != 0
                                                && (wp.x <= -30000 || wp.y <= -30000);
                            if (minimizeLike)
                            {
                                wp.flags &= ~SWP_STATECHANGED;
                                wp.flags |= SWP_NOMOVE | SWP_NOSIZE;
                                changed = true;
                            }
                        }
                        // 点面板/激活面板时系统想把它抬到最前：改写为沉到桌面正上方，
                        // 普通窗口照样能盖住它。用户主动召唤（Pop）时放行一次。
                        if (!deskRaiseOnce && (wp.flags & SWP_NOZORDER) == 0
                            && wp.hwndInsertAfter != HWND_BOTTOM)
                        {
                            IntPtr after = AboveDesktopInsertAfter();
                            if (after != Handle && wp.hwndInsertAfter != after)
                            {
                                wp.hwndInsertAfter = after;
                                changed = true;
                            }
                        }
                        if (changed) Marshal.StructureToPtr(wp, m.LParam, false);
                    }
                    catch { }
                }
                // 万一还是被最小化了（WM_SIZE/SIZE_MINIMIZED）：立刻无焦点恢复
                if (m.Msg == WM_SIZE && m.WParam.ToInt32() == SIZE_MINIMIZED && wantVisible)
                {
                    try { BeginInvoke(new MethodInvoker(delegate { DeskGuard(true); })); } catch { }
                }
            }
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == 1)
            {
                if (deskOn) Pop();   // 钉桌面时只显示/临时抬起，不隐藏（隐藏用 × 或托盘菜单）
                else if (Visible && !pinned) Hide();
                else Pop();
                return;
            }
            if (taskbarCreatedMsg != 0 && m.Msg == taskbarCreatedMsg && deskOn && !quitting)
            {
                // 资源管理器重启完成广播：立刻补 owner/沉底，不等巡检
                deskOwner = IntPtr.Zero;
                try { BeginInvoke(new MethodInvoker(delegate { HouseTick(); })); } catch { }
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && !quitting)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            try { Warm.Apply(0); } catch { }
            try { Mon.Close(); } catch { }
            base.OnFormClosing(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen p = new Pen(Color.FromArgb(58, 58, 64)))
            {
                e.Graphics.DrawRectangle(p, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            }
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            bool createdNew = false;
            Mutex mtx = new Mutex(true, "NightDimPanel_SingleInstance", out createdNew);
            if (!createdNew)
            {
                try
                {
                    EventWaitHandle ev;
                    if (EventWaitHandle.TryOpenExisting("NightDim_ShowRequest", out ev))
                    {
                        ev.Set();
                        Thread.Sleep(150);
                        ev.Dispose();
                    }
                }
                catch { }
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                Application.Run(new DimPanel(args));
            }
            catch (Exception ex)
            {
                try
                {
                    string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nightdim_err.txt");
                    System.IO.File.WriteAllText(path, ex.GetType().FullName + "\r\n" + ex.Message + "\r\n" + ex.StackTrace);
                }
                catch { }
                throw;
            }
            GC.KeepAlive(mtx);
        }
    }
}