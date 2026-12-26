<p align="center">
  <img src="icon.png" alt="GKME" width="128"/>
</p>

<h1 align="center">GKME（电脑端）</h1>

<p align="center">
  <strong>G</strong>amepad <strong>K</strong>eyboard <strong>M</strong>ouse <strong>E</strong>mulator<br/>
  also. <strong>G</strong>eneral <strong>K</strong>ey <strong>M</strong>apping <strong>E</strong>ngine
</p>

<p align="center">
  <a href="README.md">English</a> |
  <a href="README.zh-CN.md">简体中文</a>
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPLv3-blue.svg" alt="License: GPL v3"/></a>
  <a href="https://github.com/4zyz4/GKME-Windows/actions/workflows/ci.yml"><img src="https://github.com/4zyz4/GKME-Windows/actions/workflows/ci.yml/badge.svg" alt="CI"/></a>
  <a href="https://github.com/4zyz4/GKME-Windows/releases"><img src="https://img.shields.io/badge/download-Releases-blue?logo=github" alt="Download Releases"/></a>
  <img src="https://img.shields.io/badge/platform-Windows%20%7C%20Linux-lightgrey.svg" alt="Platforms"/>
</p>

把 Android 手机变成电脑上的虚拟游戏手柄 —— 也可以是虚拟键盘和鼠标。电脑端通过 WiFi 局域网、USB 直连（AOA 为默认且推荐的有线模式）、蓝牙（连接 GKME）或网页手柄接收手机发来的按键、摇杆、陀螺仪与触摸数据，再以虚拟 USB 设备的形式交给系统，游戏和软件看到的就是一台真实的 DualShock 4、DualSense、Xbox 或 Switch 手柄。

- 软件 QQ 群：**639317971**
- 手机端：[GKME](https://github.com/4zyz4/GKME)
- 网页手柄：[GKME-Web](https://github.com/4zyz4/GKME-Web)
- 虚拟设备引擎：[GKMD](https://github.com/4zyz4/GKMD)

## 目录

- [界面截图](#界面截图)
- [支持的平台](#支持的平台)
- [功能特性](#功能特性)
- [快速上手](#快速上手)
- [工作原理](#工作原理)
- [下载与安装](#下载与安装)
- [从源码构建](#从源码构建)
- [系统要求](#系统要求)
- [项目结构](#项目结构)
- [日志与排错](#日志与排错)
- [开源协议](#开源协议)
- [鸣谢](#鸣谢)

---

## 界面截图

<p align="center">
  <a href="docs/screenshots/zh/main.png"><img src="docs/screenshots/zh/main.png" alt="GKME 主界面" width="100%"/></a>
</p>

<p align="center"><strong>主界面</strong> — 手动输入 IP、带地址与二维码的网页手柄卡片，以及已经连接为虚拟手柄的浏览器会话</p>

| 手柄型号 | 界面语言 |
|:---:|:---:|
| <a href="docs/screenshots/zh/models.png"><img src="docs/screenshots/zh/models.png" alt="手柄型号菜单"/></a> | <a href="docs/screenshots/zh/language.png"><img src="docs/screenshots/zh/language.png" alt="语言菜单"/></a> |
| **手柄型号** — DualShock 4、DualSense、Xbox 360 / One / Series X\|S、Switch Pro 或双 Joy-Con，选择结果按设备记住 | **界面语言** — 跟随系统，或选择 English、简体中文、繁體中文（香港 / 台灣）、Русский、Français |

| 关于 | 诊断日志 |
|:---:|:---:|
| <a href="docs/screenshots/zh/about.png"><img src="docs/screenshots/zh/about.png" alt="关于对话框"/></a> | <a href="docs/screenshots/zh/log.png"><img src="docs/screenshots/zh/log.png" alt="诊断日志窗口"/></a> |
| **关于** — 连接方式、开源项目、GPLv3、检查更新与赞助入口 | **诊断日志** — 启动、传输、连接与手柄状态只保存在本次运行的内存中 |

---

## 支持的平台

| 平台 | 虚拟主机控制器 | 说明 |
|------|----------------|------|
| Windows 10 / 11（x64 / ARM64） | [usbip-win2](https://github.com/vadimgrn/usbip-win2) | 通过应用清单申请管理员权限；安装包会预装内嵌的签名驱动，运行中缺失或损坏时仍可在应用内按需修复 |
| Linux（主线内核 4.x+，x64 / ARM64） | 内核自带 `vhci_hcd`（USB/IP） | 挂载虚拟设备写入 root 所有的 sysfs 属性，因此需要 root 权限 |

虚拟设备引擎 [GKMD](GKMD)（本仓库子模块）以源码方式编译进同一个 NativeAOT 映像，Windows 与 Linux 共用同一套设备实现，只是换成各自的主机控制器后端。

---

## 功能特性

GKME 电脑端是 GKME 家族的接收端：发现控制器、接收它们的输入、把每台控制器以真实 USB HID 设备的形式交给系统，并把系统的反馈发回手机。**USB AOA 是默认且推荐的有线模式**；WiFi、BLE、内置网页手柄与作为备用的 ADB 覆盖其余场景。

### 连接方式

| 功能 | 说明 |
|------|------|
| **USB（AOA，推荐）** | 默认且推荐的 USB 传输方式：无需 adb，也无需 USB 调试。电脑端发送标准 AOA 握手，并通过配件的批量端点传输同样的 protobuf 帧。Windows 首次连接会提示通过 libwdi 为该手机绑定 WinUSB 驱动（x64 支持自动安装）；Linux 无需安装驱动，AppImage 已随包附带 libusb。AOA 使用期间 GKME 会暂停自己的 ADB 发现并停止 adb 以完成握手，结束后再恢复。 |
| **WiFi 局域网** | 自动发现或手动输入 IP，UDP + Protobuf 通信，断线自动重连 |
| **蓝牙（连接 GKME）** | 手机与被控端 GKME 通过 BLE GATT 直连（Windows 与 Linux/BlueZ）。支持手柄、键鼠、精确触摸板、震动与 LED；音频与麦克风使用 BLE 下的紧凑尽力而为流（下行 40 ms IMA-ADPCM：8 kHz 单声道扬声器 + 2 kHz 立体声音圈，约 6.5 KB/s；上行 4 kHz 8-bit，约 4.5 KB/s；输入合包且上限 60 Hz）。手机端选择「蓝牙 → 连接 GKME」并启动服务即可，无需配对或经典蓝牙可被发现。 |
| **网页手柄** | 内置 HTTP + WebSocket 服务（默认端口 `37285`），托管 [GKME-Web](https://github.com/4zyz4/GKME-Web)。手机浏览器打开地址或扫码即可当手柄用，无需安装客户端；卡片支持选择网卡，并可一键开启内置自签名 HTTPS，这是浏览器开放陀螺仪 / 加速度计（体感）的前提。 |
| **USB（ADB，备用）** | AOA 不可用或被系统限制时的备用 USB 传输方式。通过 `adb forward` 直连，无需局域网、延迟更低；优先使用已在运行的 adb，其次 `PATH` / Android SDK，最后回退到随程序附带的 `platform-tools`。手机端需开启 USB 调试。 |
| **手动连接** | 直接输入手机 IP 连接；广播与握手携带设备标识（MAC / adb serial），便于区分多台设备 |
| **多端点合并** | 同一台手机经多个网卡被扫到时合并为一张设备卡片，展开卡片即可逐个 IP 连接 |

### 虚拟手柄与共享 HID

| 功能 | 说明 |
|------|------|
| **多种手柄型号** | DualShock 4、DualSense、Xbox 360、Xbox One、Xbox Series X\|S、Switch Pro、双 Joy-Con |
| **双 Joy-Con** | 以左右两只独立的 USB HID 设备（`057E:2006` / `057E:2007`）呈现，可被识别为真正的两只 Joy-Con |
| **按设备记住型号** | 每张设备卡片可单独选择手柄型号，选择结果按设备 ID 保存在 `device-modes.json` 中，重连或自动恢复时沿用 |
| **多设备并行** | 可同时连接多台手机或多个浏览器，各自对应一个独立的虚拟手柄；手柄之间互不影响 |
| **完整输入** | ABXY、摇杆、十字键、线性扳机、肩键、L3/R3、分享键、DS4 触摸板、陀螺仪与加速度计 |
| **共享虚拟键盘与鼠标** | 所有已连接会话共享一套 USB HID 键盘/鼠标。修饰键按位或、按键取并集、鼠标按键按位或，而每个来源的相对位移、滚轮与横向滚动逐源透传；至少有一个会话在线时设备保持存在。 |
| **共享精确触摸板** | 所有会话共享一个 Windows 精确触摸板设备。各来源的多指原始触点按来源分配独立的 Contact ID 区段后再合并，光标移动、轻点、滚动与多指手势由系统识别。 |
| **Xbox GIP** | Xbox One / Series 以厂商类 GIP 设备呈现，Windows 由 `xboxgip.sys` + `xinputhid.sys` 原生识别为 XInput 设备 |

### 反馈、音频与状态

| 功能 | 说明 |
|------|------|
| **震动** | 把系统下发的强弱马达、左右扳机震动回传给手机，由手机或实体手柄的马达执行 |
| **LED / 玩家指示灯** | 转发手柄灯色与玩家编号，外观颜色可实时跟随 |
| **自适应扳机** | 将 DualSense 自适应扳机效果原样转发给手机 |
| **HD 震动** | 把 Switch Pro / Joy-Con 的 HD 震动频段与幅度参数（`HdRumble`）下发，由手机本地合成 |
| **音频** | DualSense 扬声器 / 音圈音频以 48 kHz PCM 下发（`AudioFrame`），DS4 为 32 kHz 耳机音频折叠为单声道；支持测试音 |
| **麦克风上行** | 手机麦克风流会重采样为虚拟手柄的采集格式（DS4 单声道 16 kHz，DualSense 立体声 48 kHz），作为该手柄的 USB 麦克风暴露给系统；BLE 下转发紧凑的 4 kHz 8-bit 尽力而为流。 |
| **电量上报** | 手机电量与充电状态写入虚拟手柄报文，Steam 等软件可直接读取 |

### 桌面体验

| 功能 | 说明 |
|------|------|
| **即插即用** | 无需安装 .NET 运行时，单个自包含 NativeAOT 可执行文件 |
| **多语言界面** | 跟随系统 / English / 简体中文 / 繁體中文（香港）/ 繁體中文（台灣）/ Русский / Français |
| **托盘常驻** | 关闭窗口隐藏到托盘而不是退出；Linux 下先检查 StatusNotifier 宿主，没有宿主时直接退出，避免窗口再也找不回来 |
| **单实例** | 检测到发现端口已被占用时提示「GKME 已在运行」，避免两个实例互相抢设备 |
| **驱动预装与修复** | Windows 安装时直接安装内嵌的 usbip-win2 UDE 驱动，卸载时一并删除；运行中缺失或损坏时弹出提示并从内嵌驱动包修复。Linux 直接或经 `pkexec` 执行 `modprobe vhci_hcd` 加载内核模块 |
| **随包附带 AOA 运行时** | Windows 包在可执行文件旁附带 `libusb-1.0.dll` 与 `libwdi.dll`（x64）；Linux AppImage 打包 `libusb-1.0.so.0`，AOA 无需额外下载。缺少运行时构建会直接失败。 |
| **帮助菜单** | 帮助菜单下包含「关于」与「显示日志窗口」 |
| **关于页** | 连接方式、开源项目、GPLv3 协议全文、检查更新、作者与赞助入口 |
| **更新检查** | 每 3 天通过 GitHub Releases API 静默检查一次新版本；发现更新时提示可前往官网下载，也可关闭该版本的提示（关于页可随时手动检查） |
| **诊断日志** | 启动横幅、传输状态、连接尝试、创建失败堆栈与安装进度；仅保存在本次运行的内存中，由「显示日志窗口」查看 |

---

## 快速上手

### 安装并运行

#### Windows

1. 安装并运行 GKME（会请求管理员权限；安装包会同时安装内嵌的 usbip-win2 USB/IP 驱动与 AOA 运行时）；
2. 如果安装或启动时提示需要重启，重启电脑后再连接；驱动缺失或损坏时应用内也可点击「安装」修复；
3. 继续阅读[连接手机](#连接手机)，随后在设备卡片上选择手柄型号并点击 **连接**。

#### Linux

```bash
sudo modprobe vhci_hcd        # 每次开机后挂载一次内核 USB/IP 主机控制器
chmod +x GKME-*.AppImage
./GKME-*.AppImage
```

AppImage 会在普通用户启动时通过 `pkexec` 重新执行自己以获得 root 权限，因此桌面上会弹出授权窗口，授权后程序自带所需权限，托盘图标仍注册在用户会话总线上。设置 `GKME_NO_ELEVATE=1` 可跳过提权，仅用于查看界面（此时无法创建虚拟手柄）。

### 连接手机

先在手机端启动 GKME 并选择对应模式。推荐顺序：

| 手机端方式 | 手机端操作 | 适用场景 |
|---|---|---|
| **USB（AOA）** | USB → AOA（默认）→ 启动服务 | 推荐的有线方式；无需 USB 调试或 adb |
| **WiFi 局域网** | WiFi → 启动服务 | 无需数据线；手机与电脑在同一局域网 |
| **蓝牙（连接 GKME）** | 蓝牙 → 连接 GKME → 启动服务 | 无需数据线和局域网；BLE 直连 |
| **网页手柄** | 局域网内任意浏览器 | 浏览器设备无需安装 App；适合快速使用 |
| **USB（ADB）** | USB → ADB → 启动服务 | AOA 不可用或被系统限制时的备用方式 |

#### USB 连接：AOA（推荐）

1. 在手机端打开 GKME，连接方式选择 **USB**（USB 模式下默认选中 **AOA** chip），点击 **启动服务**；
2. 手机的 USB 模式保持 **文件传输（MTP）**，让电脑能识别到设备，然后插线。**关闭 USB 调试**是最简单的用法，但也可以保持开启：手机会以「配件 + ADB」（`2D01`）重新枚举，Windows 下可能需要多安装一次 WinUSB 驱动；
3. 电脑端会出现一张 **AOA** 卡片，点击 **连接** 即可。如果 USB 调试开着，同一根线可能同时列出 **AOA** 与 **USB（ADB）** 两张卡片；同一时刻只能有一路传输生效，请选择与手机端 chip 对应的那张。

运行方式：

- 电脑端会发送标准的 AOA `GET_PROTOCOL → SEND_STRING → START` 握手，手机重新枚举为配件；GKME 用 USB 端口路径作为设备标识，因此卡片和会话在切换前后保持不变；
- Windows 下如果手机当前由 WPD/MTP/ADB 驱动占用，GKME 会提示通过 libwdi 为该手机安装 WinUSB 驱动；驱动的自动安装仅在 Windows x64 提供；
- Linux 下无需安装驱动：GKME 以 root 身份运行（AppImage 会自动通过 `pkexec` 提权），libusb 直接通过 `/dev/bus/usb` 访问手机，也不需要 udev 规则；占用接口的内核驱动（串口、网络共享等）会在 claim 前自动分离，并在释放后恢复；AOA 控制握手走 EP0，即使桌面 MTP 服务仍占着接口也能完成。AppImage 会随包附带 `libusb-1.0.so.0`；直接运行发布目录时，需安装发行版的 libusb 运行时（Debian/Ubuntu `libusb-1.0-0`，Fedora `libusb1`，Arch `libusb`）；
- USB 调试开启时，adb 服务通常占着手机的 USB 接口；GKME 会在 AOA 握手前暂停自己的 ADB 发现并停止 adb，释放接口，AOA 会话结束后再恢复 ADB 发现。GKME 不会修改手机的 USB 调试开关；
- AOA 与 ADB 是同一根数据线上的两种链路：启动一种会断开另一种，使用 AOA 后拔插一次数据线即可回到 MTP/文件传输。

如果电脑端出现 `bulk OUT failed: LIBUSB_ERROR_TIMEOUT` 并提示没有收到数据，说明手机端应用没有打开配件：请安装最新的 Android APK，先打开 GKME 并启动 USB 模式，再在电脑端点击 AOA 卡片；MIUI / HyperOS 还需允许 GKME 自启动和后台运行。电脑端会先等待手机主动发来的 `Hello`，再发送 `ServerHello`，因此缺少手机端应用时会立即暴露，而不是让 USB 端点一直阻塞。

#### WiFi 局域网

1. 把手机和电脑连入同一局域网；
2. 手机端打开 GKME，选择 **WiFi** 并点击 **启动服务**；
3. 电脑端会自动发现手机并显示设备卡片，选择手柄型号后点击 **连接**；也可以在主界面手动输入手机 IP；
4. 断线后会自动重连。

#### 蓝牙：连接 GKME

不需要数据线或局域网，手机和被控端 GKME 通过 BLE GATT 直连（支持 Windows 与带 BlueZ 的 Linux），支持震动、LED、精确触摸板；音频与麦克风在 BLE 下为紧凑的尽力而为流（下行 40 ms IMA-ADPCM：8 kHz 单声道扬声器 + 2 kHz 立体声音圈，约 6.5 KB/s；上行 4 kHz 8-bit，约 4.5 KB/s；输入合包且上限 60 Hz）：

1. 在手机端打开 GKME，连接方式选择 **蓝牙**，在「蓝牙传输方式」中选择 **连接 GKME**，点击 **启动服务**。无需系统「可被发现」弹窗或配对，手机会广播可连接的 BLE GKME GATT 服务；
2. 被控端 GKME 会自动发现这台手机并在设备列表中出现 **Bluetooth** 卡片，直接点击 **连接** 即可；
3. 若连接失败，请确认手机端 GKME 正在蓝牙「连接 GKME」模式下运行、距离足够近，Linux 端还需确认 BlueZ 正在运行。

#### 网页手柄

电脑端启动后，主界面会显示「网页手柄」卡片，可选择网卡并给出形如 `http://192.168.x.x:37285/` 的地址与二维码。手机与电脑在同一局域网时，用手机浏览器打开该地址（或扫码）即可把浏览器变成手柄，页面通过 `/ws` 上报输入并接收震动、灯色等反馈，无需安装任何 App。浏览器端的布局编辑器与宏见 [GKME-Web](https://github.com/4zyz4/GKME-Web)。

#### 网页手柄 HTTPS（体感必需）

浏览器只在**安全上下文**（`https://` 或 `localhost`）里开放 `DeviceMotion`，所以体感必须让页面走 HTTPS；同时 HTTPS 页面只能连 `wss://`，因此证书要配在电脑端，让页面和 `/ws` 仍然同源。

打开主界面的「网页手柄」卡片，勾选标题旁的 **开启 HTTPS**：

- 程序为**本机所有局域网 IPv4 地址**生成一张自签名证书，保存在 `%LOCALAPPDATA%\GKME\https\self-signed.pfx`；IPv4 地址变化或临近过期时会在下次启动时自动重新生成；
- 卡片地址与二维码变成 `https://192.168.x.x:37285/`，网卡选择仍然可用；
- 手机首次打开时浏览器会提示「您的连接不是私密连接」，点 **高级 → 继续访问 192.168.x.x（不安全）**（iOS：「显示详细信息 → 访问此网站」）即可。不需要安装证书，也不需要域名。

关闭这个开关就回到 HTTP：页面照常可用，但**浏览器不提供体感**（卡片上会注明这一点）。

> 自签名证书只证明「这台机器持有私钥」，不证明身份，仅用于局域网传输加密。Chrome 的证书例外通常按浏览器会话保留，重启浏览器后可能需要再点一次。

卡片在 HTTPS 模式下会显示一行橙色提示，说明手机首次访问需要点「高级 → 继续访问 192.168.x.x（不安全）」；证书文件更新后无需重启，内嵌服务会在下次连接时自动重新加载（最多延迟约 10 秒）。

注意事项：

- 端口固定为 `37285`，Windows 防火墙沿用已有规则。
- 开启 HTTPS 后，旧的 `http://` 地址会自动 302 跳到 `https://`（浏览器随后显示证书警告），不会再出现 `ERR_EMPTY_RESPONSE`。
- 自签名证书只覆盖**程序启动时**的本机 IPv4 地址；换了网卡或 DHCP 分配了新地址后，重启一次 GKME 即可让证书补齐。

#### USB 连接：ADB（备用）

当 AOA 不可用或被系统限制时使用 ADB。用数据线连接手机与电脑，在手机端 USB 模式下选择 **ADB**，并开启一次 USB 调试：

1. 打开「设置 → 关于手机」，连续点击「版本号」7 次开启开发者选项；
2. 回到「设置 → 系统 → 开发者选项」，打开「USB 调试」；
3. 用数据线连接电脑，并在手机上允许该电脑进行 USB 调试；
4. 在 GKME 中点击 **启动服务**，电脑端出现 USB（ADB）卡片后点击 **连接**。

电脑端会自动使用 `platform-tools` 中附带的 adb，无需另外安装 Android SDK。

---

## 工作原理

1. 电脑端启动后监听 UDP `37284`，广播携带 `GKME|` 前缀与设备标识，手机回应后出现在设备列表里；USB 发现同时跑两条路径：libusb 枚举 MTP 手机生成推荐的 **AOA** 卡片，`adb devices` + `adb forward` 生成备用的 **ADB** 卡片；蓝牙发现只扫描 BLE 广播中的 GKME 服务 UUID，手机端启动「连接 GKME」服务后即生成 Bluetooth 卡片，无需配对、无需经典蓝牙可被发现，也不受 300 秒可被发现窗口限制；
2. 连接时按接入方式建立会话：WiFi 走 UDP，USB 走 AOA 配件的批量端点或 adb 转发端口，蓝牙走 BLE GATT 字节流（TX Notify / RX Write，与 USB 相同的 `[4 字节长度][1 字节类型][protobuf]` 分帧），网页手柄走同源 WebSocket `/ws`；
3. 手机持续上传 `GamepadInput`（按键、摇杆、扳机、触摸、鼠标、键盘、姿态、电量），电脑端按所选型号把输入打包成对应的 USB HID 报文。每台手机的手柄独立，而一套共享虚拟键盘/鼠标与一个共享精确触摸板会在 `VirtualHidHub` 中合并所有会话的输入；
4. 报文经 USB/IP 交给 `usbip-win2` 虚拟主机控制器（Windows）或内核 `vhci_hcd`（Linux），设备被枚举成一棵真实的 USB 设备树；
5. 系统下发的输出报文（震动、灯色、扳机效果、音频）由电脑端解析成 `Vibration`、`LedState`、`TriggerEffects`、`HdRumble`、`AudioFrame`、`TestTone` 等消息回传给手机执行。

协议定义在 [`proto/gamepad_state.proto`](proto/gamepad_state.proto)，与手机端、网页端共用；传输层只在 WiFi / USB / 蓝牙 / WebSocket 之间替换分帧方式。

---

## 下载与安装

前往 [GitHub Releases](https://github.com/4zyz4/GKME-Windows/releases) 下载最新版本：

| 平台 | 产物 |
|------|------|
| Windows x64 | `GKME_Setup_<版本>_x64.exe` |
| Windows ARM64 | `GKME_Setup_<版本>_arm64.exe` |
| Linux x64 | `GKME-v<版本>-linux-x64.AppImage` |
| Linux ARM64 | `GKME-v<版本>-linux-arm64.AppImage` |

Windows 安装包会创建开始菜单项、桌面快捷方式与卸载程序，安装时预装内嵌的 usbip-win2 驱动，卸载时删除由 GKME 安装的驱动（其他程序安装的驱动不会被误删），并把随包分发的第三方协议文本放在安装目录的 `licenses\` 下。安装包还会把 AOA 运行时放到程序目录：`libusb-1.0.dll` 用于配件批量流，`libwdi.dll`（x64）用于首次绑定 WinUSB；构建脚本会检查这两个依赖，缺失时直接失败，避免安装包里悄悄缺少 AOA 支持。安装向导支持简体中文与 English 两种语言，按系统界面语言自动选择，其他语言回退到 English。AppImage 无需安装，赋予可执行权限后直接运行，并把内置的 `libusb-1.0.so.0` 打包到可执行文件旁供 AOA 使用（可通过 `GKME_LIBUSB_SO` 覆盖）。

---

## 从源码构建

### 目录布局

项目把 [GKMD](GKMD) 与网页手柄 [GKME-Web](GKME-Web) 都作为 Git 子模块放在本仓库根目录（`GKMD/`、`GKME-Web/`）。GKMD 的源码直接编译进同一个 NativeAOT 产物，GKME-Web 构建时打包进 `web\`。因此克隆本仓库时递归拉取子模块即可，不需要在同级目录另外准备 GKMD：

```
GKME-Windows/
├── GKME-Web/   # 子模块：网页手柄
└── GKMD/       # 子模块：虚拟设备引擎
```

首次克隆请加 `--recursive`；已经克隆但子模块目录为空时，在本仓库根目录执行 `git submodule update --init --recursive`。

### 前置条件

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- Windows：Visual Studio 2022 的 **使用 C++ 的桌面开发**（NativeAOT 需要 MSVC；构建 ARM64 还需 **MSVC ARM64/ARM64EC 生成工具**）
- Linux：`clang`、`zlib1g-dev`（AppImage 使用 `ThirdParty/libusb` 内置的 libusb；ARM64 交叉构建另需 `aarch64-linux-gnu-objcopy`）
- 构建 Linux 产物必须在 Linux 上执行，NativeAOT 不支持跨平台编译

### 在 Visual Studio 中调试

用 Visual Studio 打开仓库根目录下的 **`GKME.sln`**（不要用「打开文件夹」方式，文件夹视图不会把 SDK 风格的 C# 工程作为可启动的调试目标加载），确认启动项目为 **GKME** 后按 F5 即可调试运行。Debug 配置使用普通托管构建，不会触发 NativeAOT 发布；程序清单要求管理员权限，启动时 Windows 会弹出提权确认。

### 直接发布

同一个工程文件按 RID 派生目标框架与全部平台相关输入，一条命令对应一个平台：

```powershell
# Windows（在 Windows 上执行）
dotnet publish -c Release -r win-x64
dotnet publish -c Release -r win-arm64
```

```bash
# Linux（在 Linux 上执行）
dotnet publish -c Release -r linux-x64
dotnet publish -c Release -r linux-arm64
```

省略 `-r` 时使用当前机器的 RID，产物位于 `bin\Release\<tfm>\<rid>\publish`。

### 构建脚本（推荐）

```powershell
Install\Build-Installer.ps1                              # 默认构建全部四个平台
Install\Build-Installer.ps1 -Platform win-x64            # 只构建 Windows x64 安装包（需 Inno Setup 7）
Install\Build-Installer.ps1 -Platform win-arm64          # Windows ARM64 安装包
Install\Build-Installer.ps1 -Platform linux-x64          # 在 WSL 中构建 Linux AppImage
Install\Build-Installer.ps1 -Platform linux-x64 -Target Publish  # 只要发布目录，不打包 AppImage
Install\Build-Installer.ps1 -Platform win-x64,linux-x64  # 构建指定平台
Install\Build-Installer.ps1 -OutputDir D:\GKME-release -InstallDeps -Clean
```

`-Platform` 默认为 `all`，可选 `win-x64`、`win-arm64`、`linux-x64`、`linux-arm64`，支持逗号分隔。Linux 平台会把本仓库（连同 `GKME-Web`、`GKMD` 子模块）同步到 WSL 的 `~/gkme-build` 后再构建——从 `/mnt/c` 构建既慢又会丢失可执行位；可用 `-Distro`、`-BuildRoot`、`-InstallDeps`、`-Clean` 调整。各平台产物收集到 `Install\Output\<rid>\`，某个平台失败不会中断其余平台，但脚本最终会以非零码退出并在摘要中列出失败原因。Linux 上也可直接调用 shell 脚本：

```bash
./Install/Build-Linux-AppImage.sh linux-x64      # → bin/Release/GKME-v<版本>-linux-x64.AppImage
./Install/Build-Linux-AppImage.sh linux-arm64
```

AppImage 由官方 MIT 的 type-2 runtime（内置于 `ThirdParty/AppImage`）加 SquashFS 载荷组装而成，使用 `mksquashfs` 打包，不需要 `appimagetool`，构建过程可离线完成。`Build-Linux-AppImage.sh` 会把 `ThirdParty/libusb` 中目标架构的 `libusb-1.0.so.0` 打进 `usr/bin`；可用 `GKME_LIBUSB_SO=/path/to/libusb-1.0.so.0` 覆盖它。找不到匹配库时构建会给出警告，运行时改用系统的 libusb。

### 随包 adb（`platform-tools`）

USB 模式会回退到应用旁边附带的 adb，因此不需要 Android SDK。Google 只按操作系统、不按架构分发 platform-tools，所以这里按系统分目录：

- `platform-tools\windows\`：`adb.exe` 与 `AdbWinApi.dll`、`AdbWinUsbApi.dll`。官方产物是 32 位 x86，可在 x64 与 ARM64 上通过模拟运行，无需单独的 ARM64 目录；
- `platform-tools\linux\`：官方 x86_64 版 `adb`。Linux ARM64 上只有在支持 x86_64 模拟时才能直接使用，否则会改用 `PATH` 中本机的 adb；
- `platform-tools\NOTICE.txt`：两者的 Apache 2.0 声明。

更新时，把 <https://developer.android.com/tools/releases/platform-tools> 的 `platform-tools-latest-windows.zip` / `platform-tools-latest-linux.zip` 解压覆盖到对应目录即可；目录只保留 adb 与其两个 Windows DLL，`platform-tools/linux/adb` 需保持可执行位。

---

## 系统要求

| 项目 | 要求 |
|------|------|
| Windows | Windows 10 / 11，x64 或 ARM64；运行需管理员权限 |
| Linux | 主线内核（4.x+）且提供 `vhci_hcd`；运行需 root 权限 |
| 运行时 | 无需安装 .NET（NativeAOT 自包含单文件） |
| 手机端 | Android 8.0（API 26）及以上；USB（AOA）为默认方式且无需 USB 调试，USB（ADB）备用方式需开启 USB 调试；蓝牙模式需手机支持 BLE 外设/广播并在 GKME 中选择「蓝牙 → 连接 GKME」，被控端支持 Windows 或带 BlueZ 的 Linux |
| 网页手柄 | 支持 WebSocket 与 ES Modules 的现代移动浏览器，与电脑在同一局域网 |
| 构建 | .NET 10 SDK + C/C++ 工具链；Windows 安装包需 Inno Setup 7 |

### Linux 运行时说明

- 每次开机后需加载一次内核 USB/IP 主机控制器：`sudo modprobe vhci_hcd`。应用在缺少模块时也会尝试直接或经 `pkexec` 加载；
- USB AOA 依赖应用已有的 root 权限（AppImage 会通过 `pkexec` 提权，直接运行发布目录时请用 `sudo`），libusb 才能打开 `/dev/bus/usb`；不需要 WinUSB，也不需要额外配置 udev 规则。AppImage 自带 `libusb-1.0.so.0`；直接运行发布目录需安装 `libusb-1.0-0`（Debian/Ubuntu）、`libusb1`（Fedora）或 `libusb`（Arch）；
- 无 FUSE 或 AppImage runtime 无法挂载时，使用 `APPIMAGE_EXTRACT_AND_RUN=1`；不再默认提供 FUSE 2 的发行版需安装 `libfuse2`；
- 关闭窗口在 Linux 上依赖能承载 StatusNotifierItem 的桌面（KDE Plasma、Xfce、LXQt、带 AppIndicator 扩展的 GNOME 等）。应用会先检查 `org.kde.StatusNotifierWatcher`，没有宿主时直接退出而不是隐藏窗口；
- 英文字体从系统已安装的常见桌面 UI 字体（Noto Sans、Adwaita Sans、Cantarell、Ubuntu Sans 等）中按序选取，不依赖 fontconfig 的默认匹配。装了 `fonts-noto-cjk` 而没有拉丁 Noto Sans 时，fontconfig 会把默认字族落到 “Noto Sans CJK”，导致英文用中日韩字体的拉丁字形显示；
- 中日韩文字优先使用系统 CJK 字体；进程看不到任何 CJK 字体时（例如以 root 运行、字体装在用户目录下），会注册内置的文泉驿微米黑作为回退字体，避免显示成方块。

---

## 项目结构

```
GKME-Windows/
├── App.axaml(.cs)              # 应用入口、主题与全局异常处理
├── Program.cs                  # 进程入口：启动横幅、全局异常、Linux 字体选择与 CJK 回退
├── GKME.csproj                 # 单工程，按 RID 构建四个平台
├── app.manifest                # 申请管理员权限（构建时按版本生成）
├── linker.xml                  # NativeAOT 裁剪配置
├── Core/
│   ├── NetworkService.cs       # 设备发现、会话编排与共享 HID 中心
│   ├── GamepadSession.cs       # 单个会话：输入 -> 虚拟手柄 + 下行反馈 + 麦克风上行
│   ├── VirtualHidHub.cs        # 跨会话共享虚拟键盘/鼠标与精确触摸板
│   ├── VirtualKeyboardMouse.cs # 虚拟 USB HID 键盘与鼠标
│   ├── VirtualPrecisionTouchpad.cs # 虚拟 Windows 精确触摸板设备
│   ├── Personas/               # DS4 / DualSense / Xbox / Switch 报文与人设
│   ├── Transport/              # UDP、ADB、AOA、BLE 与 WebSocket 传输
│   ├── Downlink/               # 震动、LED、扳机、HD 震动、音频下行与麦克风上行
│   ├── Bluetooth/              # BLE 扫描、GATT 客户端与 Linux BlueZ 后端
│   └── Usb/                    # adb 管理与 USB AOA（libusb / WinUSB）连接
├── Ui/                         # 主窗口、设备卡片、关于 / 日志 / 协议 / 赞助对话框
├── Web/                        # 内嵌 HTTP + WebSocket 静态托管与浏览器桥接
├── proto/gamepad_state.proto   # 与手机端、网页端共用的协议定义
├── Localization/               # 六种语言的界面文本与系统语言识别
├── Assets/                     # 图标、GPLv3 全文、CJK 回退字体
├── Install/                    # Windows 安装包与 Linux AppImage 构建脚本
├── platform-tools/             # 随包分发的 adb 备用（windows / linux）
├── ThirdParty/                 # AppImage type-2 runtime、libusb 与 libwdi
└── docs/screenshots/           # README 截图
```

---

## 日志与排错

电脑端不再写日志文件（AppImage 载荷只读，Windows 程序目录通常位于 Program Files，写入都不可靠）：所有日志只保留在本次运行的内存中（最多 5000 条），通过菜单 **帮助 → 显示日志窗口** 查看，可一键复制或清空。同一份内容也会输出到 stderr，从终端启动时可直接看到。

日志包含启动横幅（构建、系统、架构、提权状态、路径）、USB/IP 传输状态、每次连接尝试，以及创建虚拟手柄失败时的完整堆栈与安装进度。

内核侧的 USB/IP 问题查看内核环形缓冲区：

```bash
sudo dmesg | grep -iE 'vhci|usbip'
cat /sys/devices/platform/vhci_hcd.0/status   # 端口 / 状态 / 设备表
```

若 `/sys/devices/platform/vhci_hcd*` 不存在，说明模块未加载：

```bash
sudo modprobe vhci_hcd
```

### 已知限制

- WSLg 可以运行并操作界面，但 WSL 内核通常不带 `vhci_hcd`，虚拟手柄需要到真实 Linux 环境验证（较新的 WSL2 内核执行 `sudo modprobe vhci_hcd` 后也可完整测试）；
- Linux x64 与 Linux ARM64 均已在真机上测试通过；
- Windows ARM64 产物属于跨架构构建，尚未在真机上完整验证。

---

## 开源协议

本项目基于 [GNU General Public License v3.0](LICENSE) 发布，完整协议文本见 [`LICENSE`](LICENSE)。

Copyright (C) 2026 4zyz4

```
This program is free software: you can redistribute it and/or modify
it under the terms of the GNU General Public License as published by
the Free Software Foundation, either version 3 of the License, or
(at your option) any later version.

This program is distributed in the hope that it will be useful,
but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
GNU General Public License for more details.

You should have received a copy of the GNU General Public License
along with this program.  If not, see <https://www.gnu.org/licenses/>.
```

---

## 鸣谢

### 参考与衍生项目

| 项目 | 用途 |
|------|------|
| [**HIDMaestro**](https://github.com/hifihedgehog/HIDMaestro) | 虚拟手柄驱动框架；[GKMD](GKMD) 即由其 1.5.1 衍生 |
| [**usbip-win2**](https://github.com/vadimgrn/usbip-win2) | Windows 端虚拟 HID 设备桥接驱动（USB/IP 主机控制器） |
| [**Moonlight**](https://github.com/moonlight-stream/moonlight-android) | DualSense 触摸板识别算法参考 |
| [**Axixi2233/moonlight-android**](https://github.com/Axixi2233/moonlight-android) | 实体手柄 USB 驱动来源 |
| [**qiin2333/moonlight-vplus**](https://github.com/qiin2333/moonlight-vplus) | DS 蓝牙驱动来源 |
| [**NEXPAD**](https://github.com/parmarsanket/NEXPAD) | AOA 2.0 握手、MTP 切换到配件模式以及 libwdi 绑定 WinUSB 的参考实现 |

### 使用的开源库

| 库 | 用途 |
|------|------|
| [Avalonia](https://avaloniaui.net/) | 跨平台桌面 UI 框架 |
| [Google.Protobuf](https://github.com/protocolbuffers/protobuf) | 与手机端、网页端共用的协议序列化 |
| [Tmds.DBus.Protocol](https://github.com/tmds/Tmds.DBus) | 检查 Linux 会话总线上的托盘宿主 |
| [**GKMD**](https://github.com/4zyz4/GKMD) | 虚拟 USB 手柄引擎（MIT） |
| [SDL3 / HIDAPI](https://libsdl.org/) | 手机端实体手柄输入与 HID 访问 |
| [libusb](https://github.com/libusb/libusb) | Windows 与 Linux 上的 USB 枚举、AOA 控制传输与批量流 |
| [libwdi](https://github.com/pbatard/libwdi) | 生成并安装 AOA 所需的 WinUSB 驱动包 |

### 随包分发的第三方资源

| 资源 | 协议 | 说明 |
|------|------|------|
| WenQuanYi Micro Hei | Apache-2.0 | Linux 缺少系统 CJK 字体时的回退字体，见 `Assets/Fonts/LICENSE-WQY-MicroHei.txt` |
| AppImage type-2 runtime | MIT | 置于 Linux AppImage 载荷之前，见 `ThirdParty/AppImage/LICENSE` |
| Android platform-tools（adb） | Apache-2.0 | USB 模式的随包 adb，见 `platform-tools/NOTICE.txt` |
| usbip-win2 驱动包 | BSD-2-Clause | Windows 虚拟主机控制器驱动（UDE inf/sys/cat 与 root-hub filter），安装后见 `licenses\USBIP-WIN2-LICENSE.txt` |
| libusb 1.0（Windows x64 / ARM64 为 1.0.29；Linux x64 / ARM64 为 1.0.27） | LGPL-2.1-or-later | AOA 传输的 USB 访问，见 `ThirdParty/libusb/NOTICE.txt` 与 `licenses\LIBUSB-NOTICE.txt` |
| libwdi（x64） | LGPL-3.0-or-later | 生成/安装 WinUSB 驱动包，见 `ThirdParty/libwdi/NOTICE.txt` 与 `licenses\LIBWDI-NOTICE.txt` |
