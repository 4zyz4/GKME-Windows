<p align="center">
  <img src="icon.png" alt="GKME" width="128"/>
</p>

<h1 align="center">GKME (Desktop)</h1>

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

Turn an Android phone into a virtual gamepad on your PC — or a virtual keyboard and mouse. The desktop app receives button, stick, gyroscope and touch data from the phone over a WiFi LAN, a direct USB connection (AOA is the default and recommended cable mode), Bluetooth (Connect GKME) or the web gamepad, then hands it to the system as a virtual USB device. Games and applications see a real DualShock 4, DualSense, Xbox or Switch controller.

- QQ group (Chinese): **639317971**
- Android app: [GKME](https://github.com/4zyz4/GKME)
- Web gamepad: [GKME-Web](https://github.com/4zyz4/GKME-Web)
- Virtual device engine: [GKMD](https://github.com/4zyz4/GKMD)

## Contents

- [Screenshots](#screenshots)
- [Supported platforms](#supported-platforms)
- [Features](#features)
- [Quick start](#quick-start)
- [How it works](#how-it-works)
- [Download and installation](#download-and-installation)
- [Building from source](#building-from-source)
- [System requirements](#system-requirements)
- [Project layout](#project-layout)
- [Logging and troubleshooting](#logging-and-troubleshooting)
- [License](#license)
- [Credits](#credits)

---

## Screenshots

<p align="center">
  <a href="docs/screenshots/en/main.png"><img src="docs/screenshots/en/main.png" alt="GKME main window" width="100%"/></a>
</p>

<p align="center"><strong>Main window</strong> — manual IP connection, the web controller card with its address and QR code, and a browser session already connected as a virtual controller</p>

| Controller model | Language |
|:---:|:---:|
| <a href="docs/screenshots/en/models.png"><img src="docs/screenshots/en/models.png" alt="Controller model menu"/></a> | <a href="docs/screenshots/en/language.png"><img src="docs/screenshots/en/language.png" alt="Language menu"/></a> |
| **Controller model** — DualShock 4, DualSense, Xbox 360 / One / Series X\|S, Switch Pro or dual Joy-Con, remembered per device | **Language** — follow the system or pick English, Simplified / Traditional Chinese, Russian or French |

| About | Diagnostic log |
|:---:|:---:|
| <a href="docs/screenshots/en/about.png"><img src="docs/screenshots/en/about.png" alt="About dialog"/></a> | <a href="docs/screenshots/en/log.png"><img src="docs/screenshots/en/log.png" alt="Diagnostic log window"/></a> |
| **About** — connection methods, open-source projects, GPLv3, update check and sponsor links | **Diagnostic log** — startup, transport, connection and controller status kept in memory for the current run |

---

## Supported platforms

| Platform | Virtual host controller | Notes |
|----------|------------------------|-------|
| Windows 10 / 11 (x64 / ARM64) | [usbip-win2](https://github.com/vadimgrn/usbip-win2) | Requests administrator rights through the application manifest; the installer pre-installs the embedded signed driver, and a missing or damaged driver can still be repaired on demand inside the app |
| Linux (mainline kernel 4.x+, x64 / ARM64) | Built-in `vhci_hcd` (USB/IP) | Attaching a virtual device writes root-owned sysfs attributes, so root privileges are required |

The virtual device engine [GKMD](GKMD) (a submodule of this repository) is compiled into the same NativeAOT image from source. Windows and Linux share one device implementation and only swap in their respective host controller backend.

---

## Features

GKME Desktop is the receiver side of the GKME family. It discovers controllers, receives input from them, presents each controller to the system as a real USB HID device, and sends the system's feedback back to the phone. **USB AOA is the default and recommended cable mode**; WiFi, BLE, the built-in web gamepad and ADB as a fallback cover the remaining cases.

### Connection Methods

| Feature | Notes |
|---------|-------|
| **USB (AOA, recommended)** | Default and recommended USB transport: no adb and no USB debugging required. The host sends the standard AOA handshake and streams the same protobuf frames over the accessory's bulk endpoints. On Windows the first connect offers to bind the phone to WinUSB through libwdi (auto-install on x64); on Linux no driver installation is needed and libusb is bundled with the AppImage. While AOA is in use, GKME pauses its ADB discovery and stops adb for the handshake, then resumes afterwards. |
| **WiFi LAN** | Automatic discovery or manual IP entry, UDP + Protobuf transport, automatic reconnection after a drop |
| **Bluetooth (Connect GKME)** | BLE GATT link between the phone and the controlled device running GKME (Windows and Linux/BlueZ). Supports gamepad, keyboard/mouse, precision touchpad, rumble and LED; audio and microphone use compact best-effort streams over BLE (downlink 40 ms IMA-ADPCM: 8 kHz mono speaker + 2 kHz stereo voice coils, ~6.5 KB/s; uplink 4 kHz 8-bit, ~4.5 KB/s; input is batched and capped at 60 Hz). On the phone choose Bluetooth → Connect GKME and start the service; no pairing or classic discovery is needed. |
| **Web gamepad** | Built-in HTTP + WebSocket server (default port `37285`) hosting [GKME-Web](https://github.com/4zyz4/GKME-Web). Open the shown address or scan the QR code in a phone browser and it works as a gamepad with no client to install; the card supports network interface selection, and one click enables built-in self-signed HTTPS, which browsers require before exposing gyroscope / accelerometer (motion) data. |
| **USB (ADB, fallback)** | Fallback USB transport for systems where AOA is unavailable or restricted. Connects through `adb forward` — no LAN needed and lower latency. An already running adb is preferred, then `PATH` / Android SDK, and finally the bundled `platform-tools`. Requires USB debugging on the phone. |
| **Manual connection** | Enter the phone IP directly; broadcasts and handshakes carry a device identifier (MAC / adb serial) so multiple devices stay distinguishable |
| **Merged endpoints** | One phone seen through several network interfaces is merged into a single device card; expand the card to connect per IP |

### Virtual Gamepads & Shared HID

| Feature | Notes |
|---------|-------|
| **Multiple models** | DualShock 4, DualSense, Xbox 360, Xbox One, Xbox Series X\|S, Switch Pro, dual Joy-Con |
| **Dual Joy-Con** | Presented as two independent USB HID devices (`057E:2006` / `057E:2007`) and recognized as two real Joy-Con |
| **Per-device model memory** | Each device card picks its own model; the choice is stored per device ID in `device-modes.json` and reused on reconnect or automatic restore |
| **Parallel devices** | Several phones or browser sessions can connect at once, each with its own virtual gamepad; gamepads stay independent |
| **Complete input** | ABXY, sticks, D-pad, analog triggers, bumpers, L3/R3, share button, DS4 touchpad, gyroscope and accelerometer |
| **Shared virtual keyboard and mouse** | One USB HID keyboard/mouse pair is shared by all connected sessions. Modifiers are OR-ed, held keys unioned and mouse buttons OR-ed, while each source's relative motion, wheel and pan are passed through. The devices exist while at least one session is active. |
| **Shared precision touchpad** | One Windows Precision Touchpad device is shared by all sessions. Raw multi-finger contacts from every source are merged using a private contact-ID range per source; the host OS handles cursor movement, taps, scrolling and multi-finger gestures. |
| **Xbox GIP** | Xbox One / Series are exposed as vendor-class GIP devices, which Windows recognizes natively as XInput through `xboxgip.sys` + `xinputhid.sys` |

### Feedback, Audio & Status

| Feature | Notes |
|---------|-------|
| **Rumble** | Strong/weak motors and left/right trigger rumble issued by the system are sent back to the phone and played by the phone or a physical controller |
| **LED / player indicator** | Forwards light bar colors and player numbers; the visual color tracks them in real time |
| **Adaptive triggers** | DualSense adaptive trigger effects are forwarded to the phone unchanged |
| **HD rumble** | Switch Pro / Joy-Con HD rumble frequency and amplitude parameters (`HdRumble`) are delivered and synthesized locally on the phone |
| **Audio** | DualSense speaker / voice-coil audio is sent as 48 kHz PCM (`AudioFrame`), while DS4 headset audio is downmixed to mono at 32 kHz; a test tone is available |
| **Microphone uplink** | The phone microphone stream is resampled into the virtual controller's capture format (DS4 mono 16 kHz, DualSense stereo 48 kHz) and exposed as its USB microphone. Over BLE a compact 4 kHz 8-bit best-effort stream is forwarded. |
| **Battery reporting** | Phone battery level and charging state are written into the virtual gamepad report, so software such as Steam can read them directly |

### Desktop Experience

| Feature | Notes |
|---------|-------|
| **Plug and play** | No .NET runtime to install — a single self-contained NativeAOT executable |
| **Localized UI** | Follow system / English / Simplified Chinese / Traditional Chinese (Hong Kong) / Traditional Chinese (Taiwan) / Русский / Français |
| **Tray resident** | Closing the window hides it to the tray instead of exiting; on Linux the StatusNotifier host is checked first, and without a host the app exits rather than hiding a window that could never be recovered |
| **Single instance** | When the discovery port is already in use the app reports "GKME is already running" so two instances cannot fight over devices |
| **Driver pre-install and repair** | The Windows installer installs the embedded usbip-win2 UDE driver and removes it on uninstall; if it goes missing or breaks at runtime the app prompts and repairs it from the embedded package. On Linux the kernel module is loaded with `modprobe vhci_hcd` directly or through `pkexec` |
| **AOA runtime bundled** | Windows packages ship `libusb-1.0.dll` and `libwdi.dll` (x64) next to the executable; Linux AppImages bundle `libusb-1.0.so.0`, so AOA works without extra downloads. Builds fail if the runtime is missing. |
| **Help menu** | The Help menu contains "About" and "Show log window" |
| **About page** | Connection methods, open source projects, the full GPLv3 text, update check, and author / sponsor links |
| **Update check** | Silently queries the GitHub Releases API every 3 days; when a new version exists it offers a download link and can be dismissed for that version (the About page can always check manually) |
| **Diagnostic log** | Startup banner, transport state, connection attempts, creation failure stacks and installation progress; kept only in memory for the current run and viewed through "Show log window" |

---

## Quick start

### Install and run the app

#### Windows

1. Install and run GKME (it requests administrator rights, and the installer also installs the embedded usbip-win2 USB/IP driver and the AOA runtime);
2. If installation or startup asks for a reboot, reboot before connecting; a missing or damaged driver can also be repaired in-app with "Install";
3. Continue with [Connect a phone](#connect-a-phone), then choose a gamepad model on the device card and click **Connect**.

#### Linux

```bash
sudo modprobe vhci_hcd        # attach the kernel USB/IP host controller once per boot
chmod +x GKME-*.AppImage
./GKME-*.AppImage
```

When started as a normal user the AppImage re-executes itself through `pkexec` to gain root, so a desktop authorization prompt appears; afterwards the process has the privileges it needs and the tray icon still registers on the user session bus. Set `GKME_NO_ELEVATE=1` to skip elevation and only inspect the UI (no virtual gamepad can be created in that mode).

### Connect a phone

Start GKME on the phone and choose the matching mode. Recommended order:

| Phone setup | Phone side | When to use |
|---|---|---|
| **USB (AOA)** | USB → AOA (default) → Start service | Recommended for a cable; no USB debugging or adb |
| **WiFi LAN** | WiFi → Start service | No cable; phone and PC on the same LAN |
| **Bluetooth (Connect GKME)** | Bluetooth → Connect GKME → Start service | No cable and no LAN; BLE |
| **Web gamepad** | Any browser on the LAN | No app on the browser device; best for quick use |
| **USB (ADB)** | USB → ADB → Start service | Fallback when AOA is unavailable or restricted |

#### USB connection: AOA (recommended)

1. On the phone, open GKME, choose **USB** as the connection method (the **AOA** chip is selected by default), and tap **Start service**;
2. Keep the phone's USB mode on **File transfer (MTP)** so the computer can see it, then plug in the cable. Turning **USB debugging off** is the simplest setup, but it may stay on: the phone then re-enumerates as accessory + ADB (`2D01`) and on Windows may need one extra WinUSB binding;
3. In the desktop app an **AOA** card appears — click **Connect**. If USB debugging is on, both an **AOA** and a **USB (ADB)** card can be listed for the same cable; only one transport can be live at a time, so pick the one matching the phone's chip.

How it behaves:

- The host sends the standard AOA `GET_PROTOCOL → SEND_STRING → START` handshake, the phone re-enumerates as an accessory, and GKME keeps the same card (the USB port path is the identity);
- On Windows, if the WPD/MTP/ADB driver owns the phone, GKME offers to install a WinUSB driver for that phone through libwdi. Driver auto-installation is available on Windows x64 only;
- On Linux, GKME runs as root (the AppImage elevates through `pkexec`) and libusb opens the phone through `/dev/bus/usb`; no driver installation or udev rule is needed. Kernel drivers holding an interface (serial, network sharing, etc.) are detached before claiming it and restored on release, and the AOA control handshake can proceed on EP0 even while a desktop MTP daemon holds an interface. The AppImage bundles `libusb-1.0.so.0`; a plain publish folder needs the distribution's libusb runtime installed (Debian/Ubuntu `libusb-1.0-0`, Fedora `libusb1`, Arch `libusb`);
- When USB debugging is on, the adb server normally holds the phone's USB interface, so GKME pauses its ADB discovery and stops adb for the AOA handshake; the interface is freed and ADB discovery resumes when the AOA session ends. GKME never changes the phone's USB debugging setting;
- AOA and ADB are alternative links on one cable: starting one disconnects the other, so after using AOA unplug and replug the cable to go back to MTP/file transfer.

If the desktop reports `bulk OUT failed: LIBUSB_ERROR_TIMEOUT` and then no data, the phone-side app never opened the accessory: install the latest Android APK, open GKME and start USB mode **before** clicking the AOA card, and allow GKME to auto-start in the background on MIUI/HyperOS. The desktop deliberately waits for the phone's proactive `Hello` before sending `ServerHello`, so a missing app shows up immediately instead of stalling the USB endpoint.

#### WiFi LAN

1. Connect the phone and PC to the same LAN;
2. On the phone, open GKME, choose **WiFi** and tap **Start service**;
3. The PC discovers the phone automatically and shows a device card. Pick a gamepad model and click **Connect**; you can also enter the phone IP manually in the main window;
4. Reconnection is automatic after a drop.

#### Bluetooth: Connect GKME

No cable or LAN is needed: the phone and the controlled device running GKME talk directly over BLE GATT (Windows and Linux with BlueZ), with rumble, LED, precision touchpad and best-effort compact audio (40 ms IMA-ADPCM downlink: 8 kHz mono speaker + 2 kHz stereo voice coils, ~6.5 KB/s; 4 kHz 8-bit microphone uplink, ~4.5 KB/s; BLE input is batched and capped at 60 Hz):

1. Open GKME on the phone, choose **Bluetooth** as the connection method, select **Connect GKME** under Bluetooth transport and tap **Start service**. No system discoverability prompt or pairing is needed; the phone advertises a connectable BLE GKME GATT service;
2. The controlled device discovers the phone automatically and shows a **Bluetooth** card in the device list. Click **Connect** directly;
3. If connecting fails, make sure the phone is still running GKME in Bluetooth → Connect GKME mode, is within Bluetooth range, and BlueZ is running on Linux.

#### Web gamepad

After the desktop app starts, the main window shows a "Web gamepad" card with a selectable network interface, an address such as `http://192.168.x.x:37285/` and a QR code. With the phone on the same LAN, open that address in the phone browser (or scan the code) and the browser becomes a gamepad: the page reports input over `/ws` and receives rumble, light color and other feedback, with no app to install. See [GKME-Web](https://github.com/4zyz4/GKME-Web) for the browser controller's layout editor and macros.

#### Web gamepad HTTPS (required for motion)

Browsers only expose `DeviceMotion` in a **secure context** (`https://` or `localhost`), so motion support requires the page to be served over HTTPS; an HTTPS page can only open `wss://` connections, which is why the certificate belongs on the desktop side so the page and `/ws` remain same-origin.

Open the "Web gamepad" card in the main window and tick **Enable HTTPS** next to the title:

- The app generates one self-signed certificate for **every local IPv4 address** and stores it at `%LOCALAPPDATA%\GKME\https\self-signed.pfx`; it is regenerated on the next start when the IPv4 addresses change or expiration approaches;
- The card address and QR code switch to `https://192.168.x.x:37285/`, and the network interface selector keeps working;
- The first time the phone opens it the browser warns that the connection is not private — tap **Advanced → Proceed to 192.168.x.x (unsafe)** (iOS: "Show Details → visit this website"). No certificate installation and no domain name are needed.

Turn the switch off to return to HTTP: the page still works, but **browsers do not expose motion** (the card says so).

> A self-signed certificate only proves that this machine holds the private key; it does not prove identity and is used purely to encrypt LAN traffic. Chrome usually keeps the certificate exception for the browser session only, so it may need to be accepted again after a restart.

In HTTPS mode the card shows an orange note explaining that the phone must tap "Advanced → Proceed to 192.168.x.x (unsafe)" on first visit; when the certificate file is updated no restart is needed, as the embedded server reloads it on the next connection (with up to ~10 seconds of delay).

Notes:

- The port is fixed at `37285`, so existing Windows firewall rules keep applying.
- With HTTPS enabled, the old `http://` address redirects with a 302 to `https://` (the browser then shows the certificate warning) instead of returning `ERR_EMPTY_RESPONSE`.
- The self-signed certificate only covers the local IPv4 addresses present **at startup**; after switching networks or receiving a new DHCP lease, restart GKME once so the certificate catches up.

#### USB connection: ADB (fallback)

Use ADB when AOA is unavailable or restricted. Connect the phone to the PC with a data cable, select **ADB** under USB mode on the phone, and enable USB debugging once:

1. Open "Settings → About phone" and tap "Build number" seven times to unlock developer options;
2. Go back to "Settings → System → Developer options" and enable "USB debugging";
3. Plug in the cable and allow USB debugging from this computer on the phone;
4. In GKME tap **Start service**; the desktop app shows a USB (ADB) card — click **Connect**.

The desktop app automatically falls back to the adb bundled in `platform-tools`, so no separate Android SDK is required.

---

## How it works

1. After startup the desktop app listens on UDP `37284` and broadcasts with a `GKME|` prefix plus a device identifier; a phone that answers appears in the device list. USB discovery runs two paths at once: a libusb enumeration of MTP phones for the **AOA** card (recommended), and `adb devices` + `adb forward` for the **ADB** fallback card. Bluetooth discovery scans BLE advertisements for the GKME service UUID, so a phone running Bluetooth → Connect GKME appears as a Bluetooth card without pairing, classic discoverability or a fixed 300-second window;
2. Connecting establishes a session per transport: UDP for WiFi, the AOA accessory bulk pair or the forwarded adb port for USB, a BLE GATT byte stream (TX notify / RX write) with the same `[4-byte length][1-byte type][protobuf]` framing as USB for Bluetooth, and the same-origin WebSocket `/ws` for the web gamepad;
3. The phone continuously uploads `GamepadInput` (buttons, sticks, triggers, touch, mouse, keyboard, orientation, battery) and the desktop app packs that input into the USB HID reports of the selected model. Gamepads stay per session, while one shared virtual keyboard/mouse pair and one shared precision touchpad merge input from all sessions in `VirtualHidHub`;
4. Reports go over USB/IP to the `usbip-win2` virtual host controller (Windows) or the kernel `vhci_hcd` (Linux), where devices are enumerated as a real USB device tree;
5. Output reports issued by the system (rumble, light color, trigger effects, audio) are parsed into `Vibration`, `LedState`, `TriggerEffects`, `HdRumble`, `AudioFrame`, `TestTone` and similar messages and sent back to the phone to execute.

The protocol is defined in [`proto/gamepad_state.proto`](proto/gamepad_state.proto) and shared with the phone app and the web client; only the framing differs between WiFi, USB, Bluetooth and WebSocket.

---

## Download and installation

Get the latest build from [GitHub Releases](https://github.com/4zyz4/GKME-Windows/releases):

| Platform | Artifact |
|----------|----------|
| Windows x64 | `GKME_Setup_<version>_x64.exe` |
| Windows ARM64 | `GKME_Setup_<version>_arm64.exe` |
| Linux x64 | `GKME-v<version>-linux-x64.AppImage` |
| Linux ARM64 | `GKME-v<version>-linux-arm64.AppImage` |

The Windows installer creates a Start menu entry, a desktop shortcut and an uninstaller, pre-installs the embedded usbip-win2 driver, removes the driver installed by GKME on uninstall (drivers installed by other programs are left alone), and places the bundled third-party license texts under `licenses\` in the install directory. It also ships the AOA runtime next to the executable: `libusb-1.0.dll` for the accessory bulk stream and `libwdi.dll` (x64) for the first-time WinUSB binding; the build script fails if either dependency is missing, so AOA cannot silently disappear from an installer. The wizard is available in Simplified Chinese and English, selected from the system UI language, with other languages falling back to English. The AppImage needs no installation — make it executable and run it — and packs the bundled `libusb-1.0.so.0` next to the executable for AOA (override with `GKME_LIBUSB_SO` below).

---

## Building from source

### Directory layout

Both the virtual device engine [GKMD](GKMD) and the web gamepad [GKME-Web](GKME-Web) are Git submodules at this repository's root (`GKMD/`, `GKME-Web/`). GKMD's sources are compiled straight into the same NativeAOT output, while GKME-Web is packed into `web\` during the build. Just clone this repository with its submodules; no separate sibling `GKMD` directory is needed:

```
GKME-Windows/
├── GKME-Web/   # submodule: web gamepad
└── GKMD/       # submodule: virtual device engine
```

Clone with `--recursive`; for an existing clone whose submodule directories are empty, run `git submodule update --init --recursive` in the repository root.

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- Windows: **Desktop development with C++** from Visual Studio 2022 (NativeAOT needs MSVC; building ARM64 additionally needs the **MSVC ARM64/ARM64EC build tools**)
- Linux: `clang`, `zlib1g-dev` (the AppImage bundles libusb from `ThirdParty/libusb`; ARM64 cross builds also need `aarch64-linux-gnu-objcopy`)
- Linux artifacts must be built on Linux; NativeAOT does not support cross-platform compilation

### Debugging in Visual Studio

Open **`GKME.sln`** at the repository root in Visual Studio (do not use Open Folder — folder view does not load the SDK-style C# project as a runnable debug target), make sure **GKME** is the startup project and press F5. The Debug configuration uses a regular managed build and does not trigger NativeAOT publish; the manifest requests administrator rights, so Windows will prompt for elevation on launch.

### Publishing directly

The single project file derives its target framework and all platform-specific inputs from the RID, one command per platform:

```powershell
# Windows (run on Windows)
dotnet publish -c Release -r win-x64
dotnet publish -c Release -r win-arm64
```

```bash
# Linux (run on Linux)
dotnet publish -c Release -r linux-x64
dotnet publish -c Release -r linux-arm64
```

Without `-r` the current machine's RID is used and the output lands in `bin\Release\<tfm>\<rid>\publish`.

### Build scripts (recommended)

```powershell
Install\Build-Installer.ps1                              # build all four platforms (default)
Install\Build-Installer.ps1 -Platform win-x64            # Windows x64 installer only (needs Inno Setup 7)
Install\Build-Installer.ps1 -Platform win-arm64          # Windows ARM64 installer
Install\Build-Installer.ps1 -Platform linux-x64          # build the Linux AppImage in WSL
Install\Build-Installer.ps1 -Platform linux-x64 -Target Publish  # publish directory only, no AppImage
Install\Build-Installer.ps1 -Platform win-x64,linux-x64  # build selected platforms
Install\Build-Installer.ps1 -OutputDir D:\GKME-release -InstallDeps -Clean
```

`-Platform` defaults to `all` and accepts `win-x64`, `win-arm64`, `linux-x64` and `linux-arm64`, comma-separated. The Linux platforms sync this repository (including its `GKME-Web` and `GKMD` submodules) into `~/gkme-build` inside WSL before building — building from `/mnt/c` is slow and loses the executable bit. `-Distro`, `-BuildRoot`, `-InstallDeps` and `-Clean` adjust that behavior. Artifacts are collected into `Install\Output\<rid>\`; one failing platform does not stop the others, but the script exits non-zero and lists the failures in its summary. On Linux the shell script can also be called directly:

```bash
./Install/Build-Linux-AppImage.sh linux-x64      # → bin/Release/GKME-v<version>-linux-x64.AppImage
./Install/Build-Linux-AppImage.sh linux-arm64
```

The AppImage is assembled from the official MIT type-2 runtime (vendored in `ThirdParty/AppImage`) and a SquashFS payload created with `mksquashfs`; `appimagetool` is not needed and the build works offline. `Build-Linux-AppImage.sh` bundles the target-architecture `libusb-1.0.so.0` from `ThirdParty/libusb` into `usr/bin`; set `GKME_LIBUSB_SO=/path/to/libusb-1.0.so.0` to override it. If no matching library is available the build warns and the AppImage relies on the system libusb at runtime.

### Bundled adb (`platform-tools`)

USB mode falls back to the adb shipped next to the app, so no Android SDK is needed. Google only ships platform-tools per operating system, not per architecture, hence the per-OS layout:

- `platform-tools\windows\`: `adb.exe` plus `AdbWinApi.dll` and `AdbWinUsbApi.dll`. The official build is 32-bit x86 and runs under emulation on both x64 and ARM64, so no separate ARM64 directory is needed;
- `platform-tools\linux\`: the official x86_64 `adb`. On Linux ARM64 it only works when x86_64 emulation is available, otherwise the app falls back to the adb found in `PATH`;
- `platform-tools\NOTICE.txt`: the Apache 2.0 notice for both.

To update, extract `platform-tools-latest-windows.zip` / `platform-tools-latest-linux.zip` from <https://developer.android.com/tools/releases/platform-tools> over the matching directory. Keep only adb and its two Windows DLLs, and preserve the executable bit on `platform-tools/linux/adb`.

---

## System requirements

| Item | Requirement |
|------|-------------|
| Windows | Windows 10 / 11, x64 or ARM64; administrator rights to run |
| Linux | Mainline kernel (4.x+) providing `vhci_hcd`; root rights to run |
| Runtime | No .NET installation (self-contained NativeAOT single file) |
| Phone app | Android 8.0 (API 26) or later; USB (AOA) is the default and needs no USB debugging, while USB (ADB) fallback requires USB debugging; BLE (with peripheral/advertising support) and phone-side GKME Bluetooth → Connect GKME service for Bluetooth mode (Windows or Linux with BlueZ) |
| Web gamepad | A modern mobile browser with WebSocket and ES Modules, on the same LAN as the PC |
| Build | .NET 10 SDK + C/C++ toolchain; the Windows installer needs Inno Setup 7 |

### Linux runtime notes

- The kernel USB/IP host controller must be loaded once per boot: `sudo modprobe vhci_hcd`. When the module is missing the app tries to load it directly or through `pkexec`;
- USB AOA needs the app's root privileges (the AppImage requests them through `pkexec`, or run the publish binary with `sudo`) so libusb can open `/dev/bus/usb`; no WinUSB or udev rule is required. The AppImage carries `libusb-1.0.so.0`; for a plain publish folder install `libusb-1.0-0` (Debian/Ubuntu), `libusb1` (Fedora) or `libusb` (Arch);
- Without FUSE, or when the AppImage runtime cannot mount, use `APPIMAGE_EXTRACT_AND_RUN=1`; distributions that no longer ship FUSE 2 by default need `libfuse2`;
- Closing the window on Linux requires a desktop that can host StatusNotifierItem (KDE Plasma, Xfce, LXQt, GNOME with the AppIndicator extension, …). The app checks `org.kde.StatusNotifierWatcher` first and exits instead of hiding the window when no host exists;
- Latin fonts are picked in order from common desktop UI fonts installed on the system (Noto Sans, Adwaita Sans, Cantarell, Ubuntu Sans, …) instead of relying on fontconfig's default match. With `fonts-noto-cjk` installed but no Latin Noto Sans, fontconfig resolves the default family to "Noto Sans CJK", which renders English with CJK Latin glyphs;
- CJK text prefers system CJK fonts. When the process sees no CJK font at all (for example running as root with fonts installed in a user directory), the bundled WenQuanYi Micro Hei is registered as a fallback so text does not turn into boxes.

---

## Project layout

```
GKME-Windows/
├── App.axaml(.cs)              # application entry, theme and global exception handling
├── Program.cs                  # process entry: startup banner, global exceptions, Linux font selection and CJK fallback
├── GKME.csproj                 # single project, builds four platforms per RID
├── app.manifest                # requests administrator rights (version generated at build time)
├── linker.xml                  # NativeAOT trimming configuration
├── Core/
│   ├── NetworkService.cs       # device discovery, session orchestration and the shared HID hub
│   ├── GamepadSession.cs       # one session: input -> virtual gamepad + downlink feedback + microphone uplink
│   ├── VirtualHidHub.cs        # shared virtual keyboard/mouse and precision touchpad across sessions
│   ├── VirtualKeyboardMouse.cs # virtual USB HID keyboard and mouse
│   ├── VirtualPrecisionTouchpad.cs # virtual Windows Precision Touchpad device
│   ├── Personas/               # DS4 / DualSense / Xbox / Switch reports and personas
│   ├── Transport/              # UDP, ADB, AOA, Bluetooth BLE and WebSocket transports
│   ├── Downlink/               # rumble, LED, trigger, HD rumble, audio downlink and microphone uplink
│   ├── Bluetooth/              # BLE scanning, GATT client and Linux BlueZ backend
│   └── Usb/                    # adb management and USB AOA (libusb / WinUSB) connections
├── Ui/                         # main window, device cards, about / log / license / sponsor dialogs
├── Web/                        # embedded HTTP + WebSocket static hosting and browser bridge
├── proto/gamepad_state.proto   # protocol shared with the phone app and the web client
├── Localization/               # UI strings and system language detection for six languages
├── Assets/                     # icons, full GPLv3 text, CJK fallback font
├── Install/                    # Windows installer and Linux AppImage build scripts
├── platform-tools/             # bundled adb fallback (windows / linux)
├── ThirdParty/                 # AppImage type-2 runtime, libusb and libwdi
└── docs/screenshots/           # README screenshots
```

---

## Logging and troubleshooting

The desktop app no longer writes log files (the AppImage payload is read-only and the Windows program directory is usually under Program Files, so writes are unreliable): all logs stay in memory for the current run (up to 5000 entries) and are shown via **Help → Show log window**, with copy-all and clear actions. The same output goes to stderr, so it is visible when launched from a terminal.

Logs cover the startup banner (build, OS, architecture, elevation state, paths), USB/IP transport state, every connection attempt, and the full stack trace plus installation progress when creating a virtual gamepad fails.

For kernel-side USB/IP issues, inspect the kernel ring buffer:

```bash
sudo dmesg | grep -iE 'vhci|usbip'
cat /sys/devices/platform/vhci_hcd.0/status   # port / status / device table
```

If `/sys/devices/platform/vhci_hcd*` does not exist, the module is not loaded:

```bash
sudo modprobe vhci_hcd
```

### Known limitations

- WSLg can run the app and drive its UI, but WSL kernels usually lack `vhci_hcd`, so virtual gamepads must be verified on a real Linux environment (newer WSL2 kernels work fully after `sudo modprobe vhci_hcd`);
- Linux x64 and Linux ARM64 have both been tested on real hardware;
- The Windows ARM64 artifact is a cross-architecture build and has not yet been fully verified on real hardware.

---

## License

This project is released under the [GNU General Public License v3.0](LICENSE); the full text is in [`LICENSE`](LICENSE).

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

## Credits

### Reference and derived projects

| Project | Purpose |
|---------|---------|
| [**HIDMaestro**](https://github.com/hifihedgehog/HIDMaestro) | Virtual gamepad driver framework; [GKMD](GKMD) is derived from its 1.5.1 |
| [**usbip-win2**](https://github.com/vadimgrn/usbip-win2) | Windows virtual HID device bridge driver (USB/IP host controller) |
| [**Moonlight**](https://github.com/moonlight-stream/moonlight-android) | Reference for the DualSense touchpad detection algorithm |
| [**Axixi2233/moonlight-android**](https://github.com/Axixi2233/moonlight-android) | Source of the physical controller USB driver |
| [**qiin2333/moonlight-vplus**](https://github.com/qiin2333/moonlight-vplus) | Source of the DS Bluetooth driver |
| [**NEXPAD**](https://github.com/parmarsanket/NEXPAD) | Reference for the AOA 2.0 handshake, MTP-to-accessory re-enumeration and the libwdi WinUSB binding flow |

### Open source libraries

| Library | Purpose |
|---------|---------|
| [Avalonia](https://avaloniaui.net/) | Cross-platform desktop UI framework |
| [Google.Protobuf](https://github.com/protocolbuffers/protobuf) | Protocol serialization shared with the phone app and the web client |
| [Tmds.DBus.Protocol](https://github.com/tmds/Tmds.DBus) | Checking the tray host on the Linux session bus |
| [**GKMD**](https://github.com/4zyz4/GKMD) | Virtual USB gamepad engine (MIT) |
| [SDL3 / HIDAPI](https://libsdl.org/) | Physical controller input and HID access on the phone |
| [libusb](https://github.com/libusb/libusb) | USB enumeration, AOA control transfers and bulk streaming on Windows and Linux |
| [libwdi](https://github.com/pbatard/libwdi) | Generates and installs the WinUSB driver package AOA needs |

### Bundled third-party resources

| Resource | License | Notes |
|----------|---------|-------|
| WenQuanYi Micro Hei | Apache-2.0 | Fallback font when Linux lacks system CJK fonts, see `Assets/Fonts/LICENSE-WQY-MicroHei.txt` |
| AppImage type-2 runtime | MIT | Prepended to the Linux AppImage payload, see `ThirdParty/AppImage/LICENSE` |
| Android platform-tools (adb) | Apache-2.0 | Bundled adb for USB mode, see `platform-tools/NOTICE.txt` |
| usbip-win2 driver package | BSD-2-Clause | Windows virtual host controller driver (UDE inf/sys/cat and root-hub filter), see `licenses\USBIP-WIN2-LICENSE.txt` after installation |
| libusb 1.0 (Windows x64 / ARM64: 1.0.29; Linux x64 / ARM64: 1.0.27) | LGPL-2.1-or-later | USB access for the AOA transport, see `ThirdParty/libusb/NOTICE.txt` and `licenses\LIBUSB-NOTICE.txt` |
| libwdi (x64) | LGPL-3.0-or-later | Generates and installs the WinUSB package, see `ThirdParty/libwdi/NOTICE.txt` and `licenses\LIBWDI-NOTICE.txt` |
