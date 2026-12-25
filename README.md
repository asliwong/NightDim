# NightDim 一键护眼

Windows 桌面小面板：一个窗口调齐亮度、音量、麦克风和暖色，晚上点一下「一键护眼」就暗下来。单文件 exe，免安装。

A tiny Windows desktop panel: brightness, volume, microphone and warm tint in one window. One click dims everything for the night. Single exe, no installer.

当前版本 / Version: **v1.4.2**

## 功能 / Features

- **亮度**：通过 DDC/CI 直接调显示器背光（多显示器同步），不是盖一层黑纱
  **Brightness**: real monitor backlight via DDC/CI (all monitors at once), not a dark overlay
- **音量 / 麦克风**：系统播放音量和麦克风音量滑杆，各带静音开关
  **Volume / Microphone**: system output and mic level sliders, each with a mute toggle
- **暖色**：gamma 暖光，减少蓝光，强度可调（多屏同步）
  **Warm tint**: gamma-based warm filter to cut blue light, adjustable, applied to every screen
- **一键护眼**：亮度压到 55% 以内 + 暖色拉满，再点一下还原到之前的亮度/暖色
  **One-click eye mode**: caps brightness at 55% and maxes the warm tint; click again to restore your previous settings
- **深色模式**：一键切换 Windows 系统深色/浅色主题
  **Dark mode**: toggle the Windows system dark/light theme in one click
- **定时护眼**：设定时段（如 22:00–07:00），到点自动开护眼、到点自动还原；点时段文字可修改
  **Schedule**: set a time window (e.g. 22:00–07:00) and eye mode turns on/off automatically; click the time label to edit
- **钉死桌面**（默认开）：面板钉在桌面上，Win+D 显示桌面时不消失，别的窗口能盖住它，不置顶、不抢焦点
  **Pin to desktop** (on by default): the panel stays on the desktop through Win+D, other windows can cover it, never always-on-top, never steals focus
- **不置顶模式**：关掉钉死桌面后可切换为普通不置顶窗口，或两者都关变成置顶浮窗
  **Non-topmost mode**: turn off desktop pinning for a normal window, or turn both off for an always-on-top floater
- **更新检测**（v1.4.2 新增）：启动时后台查 GitHub Releases，有新版时面板标题旁出现「有新版，点击下载」链接，托盘也会弹气泡并在右键菜单加一项，点击打开下载页；无网或检查失败时静默，不弹窗打扰
  **Update check** (new in v1.4.2): on startup it checks GitHub Releases in the background; if a newer version exists, a clickable download link appears on the panel plus a tray balloon and menu item. Offline or failed checks stay silent
- **开机自启**、托盘常驻、单实例（重复运行只唤起已有面板）
  **Start with Windows**, tray resident, single instance (re-launching just summons the panel)

## 使用 / Usage

1. 双击 `NightDim.exe` 即可，面板出现在屏幕右下角，可拖动，位置会被记住。
   Double-click `NightDim.exe`. The panel appears at the bottom-right and can be dragged; its position is remembered.
2. 快捷键 **Ctrl+Alt+N** 显示/唤起面板；双击托盘图标也可以。
   Press **Ctrl+Alt+N** to summon the panel, or double-click the tray icon.
3. 点右上角 × 只是隐藏面板（程序还在托盘）；彻底退出点面板上的「退出」或托盘右键菜单。
   The × button only hides the panel (it stays in the tray); use “退出” (Exit) or the tray menu to quit.
4. 升级时先退出旧版再运行新版，否则单实例机制只会唤起旧版。
   Quit the old version before running a new one, otherwise the single-instance guard just summons the old panel.

设置保存在 `%LocalAppData%\NightDim\`（亮度、暖色、定时、窗口模式、位置）。
Settings are stored in `%LocalAppData%\NightDim\` (brightness, warm tint, schedule, window mode, position).

## 系统要求 / Requirements

- Windows 10/11，.NET Framework 4.8（Win10/11 一般自带）
  Windows 10/11 with .NET Framework 4.8 (usually preinstalled)
- 亮度调节需要显示器支持 DDC/CI 且在显示器菜单里开启；不支持时亮度滑杆可能无效，其他功能不受影响
  Brightness control needs a DDC/CI-capable monitor with DDC/CI enabled in its OSD menu; other features work regardless

## 从源码编译 / Build from source

源码只有一个文件 `NightDim.cs`。在 Windows 上双击 `build.bat`，用系统自带的 csc 编译出 `NightDim.exe`，不需要装 Visual Studio。
The source is a single file, `NightDim.cs`. On Windows, double-click `build.bat` to compile `NightDim.exe` with the built-in csc — no Visual Studio needed.

## 更新日志 / Changelog

- **v1.4.2**：新增启动时更新检测（GitHub Releases），有新版时面板链接 + 托盘气泡/菜单提示，点击打开下载页，无网静默。
  Added startup update check against GitHub Releases with a clickable panel link and tray notification; silent when offline.
- **v1.4.1**：修复「钉死桌面」在 Win+D 后消失的问题（去可最小化样式 + owner 设为桌面 + 沉到桌面正上方 + 拦截最小化 + 快巡检）。
  Fixed desktop-pinned panel disappearing after Win+D.
