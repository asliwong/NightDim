# NightDim 一键护眼

Windows 桌面小面板：一个窗口调齐亮度、音量、麦克风和暖色，晚上点一下「一键护眼」就暗下来。单文件 exe，免安装。

A tiny Windows desktop panel: brightness, volume, microphone and warm tint in one window. One click dims everything for the night. Single exe, no installer.

当前版本 / Version: **v1.4.3**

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
- **支持一下**（v1.4.3 新增）：面板按钮点击弹出微信收款码，自愿打赏，不打赏也全功能可用
  **Support** (new in v1.4.3): panel button shows a WeChat tip QR code; optional, all features stay free
- **开机自启**、托盘常驻、单实例（重复运行只唤起已有面板）
  **Start with Windows**, tray resident, single instance (re-launching just summons the panel)

## 操作说明 / How to use

双击 `NightDim.exe` 启动（单文件、免安装），面板出现在屏幕右下角；**按住标题栏或面板空白处拖动**可移动位置，位置会被记住。重复双击 exe 只会唤起已运行的面板，不会开第二个；升级时先退出旧版再运行新版。
Double-click `NightDim.exe` (single file, no installer); the panel appears at the bottom-right. **Drag by the title bar or empty panel area** to move it; the position is remembered. Re-launching only summons the running panel; quit the old version before upgrading.

### 四条滑杆 / The four sliders

| 滑杆 | 拖动作用 | 旁边按钮 |
|---|---|---|
| **亮**（亮度 5%–100%） | 拖动即时调显示器真实背光（DDC/CI，多显示器同步），右边显示百分比；不是盖黑纱 | 无 |
| **音**（音量 0%–100%） | 拖动即时调系统播放音量，右边显示百分比 | **开 / 静**：点一下静音，再点恢复 |
| **麦**（麦克风 0%–100%） | 拖动即时调麦克风输入音量，右边显示百分比 | **开 / 静**：点一下麦克风静音，再点恢复 |
| **暖**（暖色 0%–100%） | 拖动即时调暖光强度（gamma，多屏同步），减少蓝光；0% 为原色 | 无 |

- **Brightness （亮）**: drag to set real monitor backlight via DDC/CI, all monitors at once.
- **Volume （音） / Microphone （麦）**: drag to set system output / mic level; the **开/静** button beside each toggles mute.
- **Warm tint （暖）**: drag to set warm-filter strength (gamma, every screen); 0% is the original color.

滑杆拖到哪、效果立刻跟到哪，不用点确认；亮度和暖色的数值会被记住，下次启动自动恢复。
Sliders apply live as you drag — no confirm button. Brightness and warm values are remembered across restarts.

### 按钮 / Buttons

| 按钮 | 作用 |
|---|---|
| **一键护眼** | 点一下：亮度压到 55% 以内 + 暖色拉满，按钮变成「护眼：开（还原）」；再点一下还原到点之前的亮度 / 暖色 |
| **深色：开 / 关** | 点一下切换 Windows 系统深色 / 浅色主题，按钮文字显示当前状态 |
| **退出** | 彻底退出程序（托盘图标也消失） |
| **×**（右上角） | 只隐藏面板，程序还在托盘里运行，不是退出 |
| **有新版，点击下载**（标题旁，有新版时才出现） | 点一下打开 GitHub Release 下载页 |

- **一键护眼 (Eye mode)**: one click caps brightness at 55% and maxes warm tint; click again (now labeled 还原） to restore your previous brightness/warm.
- **深色 (Dark)**: toggles the Windows dark/light theme. **退出 (Exit)** quits fully; **×** only hides the panel to the tray.

### 底部开关 / Bottom checkboxes

| 开关 | 作用 |
|---|---|
| **开机自启** | 勾上后开机自动启动并常驻托盘；取消勾选则不再自启 |
| **钉死桌面**（默认开） | 面板钉在桌面上：按 Win+D 显示桌面也不消失，别的窗口能盖住它，不置顶、不抢焦点 |
| **不置顶** | 关掉钉死桌面后生效：勾上 = 普通窗口不置顶；钉死桌面和不置顶都关 = 置顶浮窗（钉死桌面开时此项禁用） |
| **定时护眼** + 旁边的时间（如 22:00-07:00） | 勾上后到点自动开护眼、到点自动还原；**点时间文字**可修改时段（输入如 `22:30-07:00`）；时段内手动开关护眼后，定时不会再替你做主 |

- **开机自启**: start with Windows. **钉死桌面**: pin to desktop through Win+D, never always-on-top. **不置顶**: normal non-topmost window (both off = always-on-top floater; disabled while desktop pinning is on). **定时护眼**: schedule eye mode; click the time label to edit the window.

### 快捷键与托盘 / Shortcut & tray

| 操作 | 作用 |
|---|---|
| **Ctrl+Alt+N** | 显示 / 唤起面板（被别的程序占用时会注册失败，改用托盘双击） |
| **双击托盘图标** | 显示 / 唤起面板 |
| **右键托盘图标** | 菜单：显示 / 隐藏面板、一键护眼、退出；有新版时多一项「有新版，点击下载」 |
| **点更新气泡** | 打开 GitHub Release 下载页 |

**Ctrl+Alt+N** or double-clicking the tray icon summons the panel; right-click the tray icon for show/hide, eye mode, and exit (plus an update item when a newer version exists).

太暗了看不清时：按 Ctrl+Alt+N 唤起面板，把「亮」滑杆拖回去；或托盘右键「退出」后重新打开。
Too dark to see? Press Ctrl+Alt+N and drag the brightness slider back up, or quit from the tray and relaunch.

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

- **v1.4.3**：新增启动时更新检测（GitHub Releases），有新版时面板链接 + 托盘气泡/菜单提示，点击打开下载页，无网静默。
  Added startup update check against GitHub Releases with a clickable panel link and tray notification; silent when offline.
- **v1.4.1**：修复「钉死桌面」在 Win+D 后消失的问题（去可最小化样式 + owner 设为桌面 + 沉到桌面正上方 + 拦截最小化 + 快巡检）。
  Fixed desktop-pinned panel disappearing after Win+D.
