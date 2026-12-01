<p align="center">
  <img src="windows/assets/PhoneHub.png" width="96" height="96" alt="手机互通图标" />
</p>

<h1 align="center">手机互通（PhoneHub）</h1>

<p align="center">
  轻量、秒开、零系统路由侵入的 Windows 11 × Android 跨设备互通工具。<br/>
  剪贴板同步 · 相册与文件互传 · 手机消息 / 验证码弹窗 · 桌面快捷截图
</p>

---

## 为什么做这个项目

原本在 Windows 上使用 **OPPO 互联（O+Connect）**，但它与 **Clash Verge（mihomo）的 TUN 模式**存在严重的底层冲突：

- OPPO 互联的守护进程 `devicespace.exe` 会每隔几秒调用 Win32 `SetIpInterfaceEntry`，强行给本机几乎所有网卡开启 **IPv4 Forwarding（IP 转发）**；
- 当 Clash Verge（mihomo）开启 TUN 模式时，系统会存在默认路由 `0.0.0.0/0 → 198.18.0.2`（mihomo TUN）；
- 只要物理网卡同时开启了 IPv4 转发，mihomo 自身的出站连接就会被 Windows 转发回 TUN，触发 mihomo 的回环检测（`reject loopback connection`），直接导致**全网（含直连）超时、mihomo CPU 满载风暴、日志暴涨与鼠标明显卡顿**。

彻底禁用 OPPO 互联服务及其虚拟网卡 `vgate0` 后，我写了这套**纯用户态、不改系统路由、不碰 IPv4 转发、不建虚拟网卡**的轻量替代方案：

- **同 Wi-Fi 无线调试模式**：基于开源 `scrcpy` 无窗口模式与隔离端口 ADB（`127.0.0.1:5038`），**手机无需安装任何 App**；
- **手机热点模式**：通过配套的轻量 Android 控制面板 + TLS 1.3 加密热点组件，在手机开移动数据热点时同样可无缝使用；
- **内置只读网络守护**：启动与运行期间持续校验物理网卡 IPv4 转发状态，仅放行经特征核验的 `Mihomo` TUN 例外，绝不破坏梯子与系统网络。

---

## 核心功能

| 模块 | 说明 |
| --- | --- |
| **剪贴板双向同步** | 手机与电脑复制文本自动互通（Wi-Fi 无线调试 / USB / 手机热点均支持双向）。 |
| **相册与文件互传** | WebView2 现代界面，支持**列表 / 网格高清缩略图（240×180 JPEG）**切换、`Ctrl+F` 即时搜索、单选/多选（`Ctrl` / `Shift` / `Ctrl+A`）批量保存到电脑、**电脑 → 手机上传（按钮或直接拖拽文件入窗）**；上传到手机的文件自动刷新为当前传输时间并触发媒体库扫描，方便立刻找到。 |
| **手机消息与验证码弹窗** | 右下角纸白底 + 墨绿点缀非抢焦弹窗（默认 3 秒自动消失，鼠标悬停暂停、移开重新计时 3 秒，点击 `×` 或右键立刻关闭）。自动识别短信验证码提供一键「复制验证码」，微信 / QQ 提供「复制消息」，其余通知仅展示；托盘菜单提供纯内存「最近消息」抽屉（最多 15 条，退出即清空）。 |
| **轻量快捷截图** | `Ctrl+Alt+A`（QQ 运行时自动让位给 QQ）触发，支持窗口自动吸附（无吸附默认全屏）、圆角/阴影调节、画笔、文字、马赛克、二次裁剪、`Ctrl+Z` 撤销，完成后直接写入剪贴板或 `Ctrl+S` 保存 PNG。 |
| **轻量与极速启动** | 全量 C# 模块预编译 DLL 本地缓存（`PhoneHubCache.ps1`）、`手机互通.exe` 原生信号直唤已运行托盘、窗口隐藏常驻秒开、零 WMI 会话快路径、WLAN 指定网卡原生 mDNS 发现。 |

---

## 手机端应用与操作指南

本项目支持两种无线连接方式，电脑切换 Wi-Fi 时托盘会自动识别并切换：

### 方式一：同 Wi-Fi 无线调试（免装手机 App）

电脑和手机连在同一个路由器 Wi-Fi 下时，**无需安装任何手机端软件**：

1. 在手机「设置 → 开发者选项」中打开 **无线调试**；
2. 首次使用时按 [Android 无线调试文档](https://developer.android.com/tools/adb#wireless) 完成一次配对（或在 USB 已授权状态下自动读取序列号）；
3. 启动电脑端「手机互通」，等待状态变为 **「无线调试已连接」** 即可自动同步剪贴板、相册、文件与通知。

---

### 方式二：手机热点模式（配套 Android 控制面板 App）

当手机用移动数据开热点、电脑连手机热点时，手机端会使用本项目自带的轻量应用 **「手机互通」**（源码位于 `android/companion`，包名 `io.northcedar.phonehub`）配合加密热点后台组件（源码位于 `android/hotspot`）：

#### 1. 首次 USB 一键部署

1. 手机开启个人热点，电脑 Wi-Fi 连接该热点；
2. 用 USB 数据线将手机连到电脑，开启「USB 调试」并允许调试授权；
3. 在本仓库根目录使用 **PowerShell 7** 运行一次部署脚本：

```powershell
& ./windows/Test-PhoneHotspot.ps1 -Mode Setup
```

4. 该命令会自动安装手机端 `PhoneHubCompanion.apk`、生成 1 年期自签名 TLS 1.3 证书与随机 Token、通过指纹双向校验并完成配对。看到以下输出后即可拔掉数据线：

```text
PhonePanelPaired=True
Hotspot Setup Tls13 local=... phone=... port=...
```

#### 2. 手机端「手机互通」App 日常操作

打开手机桌面上的 **「手机互通」**（纸白/深绿极简卡片界面，支持浅色与深色模式）：

- **顶部状态卡片**：实时显示「手机热点」连接状态（如已连接、等待连接、已暂停、组件未运行等）；
- **「启用同步」开关**：
  - 打开：开启热点加密通道，电脑端托盘自动切换为 **「热点已连接」**；
  - 关闭：立即断开电脑连接，暂停剪贴板、文件与通知同步；
- **「重新连接」按钮**：切换网络或电脑重连热点后，点一下可主动触发重新接入；
- **后台与退出行为**：
  - 按 Home 键或切换到其他 App 时，同步在后台持续运行；
  - 从手机「最近任务」中划掉「手机互通」会暂停热点同步，重新打开 App 并开启「启用同步」即可恢复；
  - 手机重启或系统回收后台组件后，面板会提示 **「组件未运行」**——保持电脑连着手机热点、插一次 USB 重新执行上面的 `-Mode Setup` 即可恢复。
- **从电脑端主动停止手机热点后台组件**：

```powershell
& ./windows/Test-PhoneHotspot.ps1 -Mode Stop -Installed
```

---

## 电脑端日常使用

### 启动、托盘与窗口

- **启动 / 唤醒**：双击桌面或开始菜单中的「手机互通」（`windows/手机互通.exe`）；若托盘已在运行，会直接秒唤主窗口而不会重复冷启动 PowerShell；
- **托盘图标**：
  - **左键单击**：快速显示 / 置顶主窗口；
  - **右键单击**：打开菜单（打开手机互通、最近消息、截图、消息弹窗同步开关、连接/断开、退出手机互通）；
  - **鼠标悬停**：查看当前连接模式与状态。

### 相册与文件操作

- **视图与搜索**：相册视图右上角可切换 **「列表 / 网格缩略图」**，按 `Ctrl+F` 实时过滤当前列表（`Esc` 清空）；
- **预览与复制**：单击照片右侧预览，双击用系统默认应用打开；选中照片按 `Ctrl+C` 或点「复制图片」直接写入 Windows 图像剪贴板；
- **单选 / 批量保存**：选中文件点「保存到电脑」；按住 `Ctrl` / `Shift` 或 `Ctrl+A` 多选后一键「批量保存」到指定文件夹；
- **电脑传到手机**：点击工具栏 **「传到手机」** 或直接从 Windows 资源管理器**拖入窗口**，即可上传到当前浏览目录（相册视图默认传到手机「下载」目录），并自动把文件日期更新为传输时刻。

### 截图操作

- 托盘运行时按 `Ctrl+Alt+A`（或在托盘菜单点「截图」）；
- 鼠标移动自动吸附窗口（无吸附区域默认全屏），单击确认或拖拽自定义矩形；
- 支持圆角/阴影、画笔、文字（可调字号）、马赛克、二次裁剪、`Ctrl+Z` 撤销；
- 按 `Enter`、双击选区或点「完成」复制图片，`Ctrl+S` 保存 PNG，`Esc` 退出截屏。

---

## 环境依赖与部署说明

- **系统要求**：Windows 11 + PowerShell 7（`pwsh`）+ Android 12+（API 31+）；
- **外部工具**（未打包进仓库，请自行准备或通过参数指定路径）：
  - [scrcpy](https://github.com/Genymobile/scrcpy)（无窗口剪贴板同步，启动脚本支持 `-Scrcpy` 参数指定路径）；
  - [Android Platform Tools (`adb`)](https://developer.android.com/tools/releases/platform-tools)（本工具默认使用隔离端口 `127.0.0.1:5038`，启动脚本支持 `-Adb` 参数指定路径）；
- **注册开始菜单与桌面快捷方式**：

```powershell
& ./windows/launcher/Register-PhoneHub.ps1
```

- **命令行启动与控制示例**（在仓库根目录用 PowerShell 7 执行）：

```powershell
# 使用已授权的 USB 连接
& ./windows/Start-PhoneClipboard.ps1

# 使用已配对的无线调试启动托盘并打开窗口（序列号可通过 adb devices 查看）
$serial = Read-Host '输入手机序列号'
& ./windows/PhoneClipboardTray.ps1 -WirelessDeviceSerial $serial -OpenWindow

# 查询当前状态 / 停止同步
& ./windows/PhoneClipboardTray.ps1 -StatusOnly
& ./windows/Start-PhoneClipboard.ps1 -Stop
```

---

## 构建与自检

仓库已包含预构建好的 `windows/手机互通.exe`、`windows/helpers/PhoneHubHotspot.dex`、`windows/helpers/PhoneThumbnails.dex` 与 `windows/helpers/PhoneHubCompanion.apk`。如需从源码重新构建：

```powershell
# 重新构建 Windows 原生启动器（手机互通.exe）
& ./windows/launcher/Build-PhoneHub.ps1

# 重新构建手机端热点组件（PhoneHubHotspot.dex，需 OpenJDK + Google D8）
& ./windows/Build-PhoneHotspot.ps1

# 重新构建手机端控制面板（PhoneHubCompanion.apk，需 Android SDK 35 + Build Tools + OpenJDK + D8）
& ./windows/Build-PhoneCompanion.ps1
```

运行网络策略单元测试与 TUN 体检：

```powershell
& ./tests/Test-NetworkPolicy.ps1
& ./tests/Test-PhoneWirelessNetwork.ps1
& ./windows/Health.ps1 -Stage P1-file -TunProbe
```

---

## 目录结构

```text
.
├── android/
│   ├── companion/        # 手机端「手机互通」控制面板 App 源码（Android）
│   ├── hotspot/          # 手机端 TLS 1.3 热点服务端源码（剪贴板/相册/文件/上传/通知）
│   └── shared/           # 控制面板与热点组件共享协议定义
├── windows/
│   ├── assets/           # 应用与托盘图标（PhoneHub.ico / PhoneHub.png）
│   ├── helpers/          # 手机端预构建组件（.dex / .apk）与缩略图源码
│   ├── launcher/         # 手机互通.exe 原生启动器源码与快捷方式注册脚本
│   ├── ui/               # WebView2 前端界面（index.html / gallery.css / gallery.js）
│   ├── vendor/webview2/  # WebView2 运行时托管绑定库
│   └── *.ps1 / *.cs      # 托盘、连接会话、mDNS 发现、文件传输、通知弹窗、截图与缓存模块
└── tests/                # 网络策略与无线切换单元测试
```
