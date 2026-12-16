# PadScreen

把平板或手机变成 Windows 的第二块屏幕。你可以把聊天窗口拖到平板上，留出主屏写代码，也可以镜像桌面，用手指操作电脑。

## 下载

| [**Windows x64 ↓ ZIP**](https://github.com/1295935098-oss/padscreen/releases/download/padscreen-latest/PadScreen-win-x64.zip) | [**Android ↓ APK**](https://github.com/1295935098-oss/padscreen/releases/download/padscreen-latest/PadScreen-android-debug.apk) | [**iPhone / iPad ↓ IPA**](https://github.com/1295935098-oss/padscreen/releases/download/padscreen-latest/PadScreen-unsigned.ipa) |
| :--- | :--- | :--- |
| 电脑端必装，完整解压后运行 | 调试版，可选安装 | 未签名，需自行签名安装 |

[所有下载](https://github.com/1295935098-oss/padscreen/releases/tag/padscreen-latest) · [Windows V10 原版 EXE](https://github.com/1295935098-oss/padscreen/releases/download/padscreen-latest/PadScreen-v10-win-x64.exe) · [通信协议](docs/protocol.md) · [MIT 许可](LICENSE)

第一次使用建议下载 Windows 完整包，手机或平板用浏览器连接即可。单独的 V10 EXE 不含 USB 工具、TurboJPEG 和虚拟显示器安装程序。

## 连接设备

1. **启动 Windows 端。** 将 ZIP 完整解压到一个文件夹，保留子目录，双击 `PadScreen.exe`。
2. **先用浏览器试连。** 让两台设备接入同一个可信 Wi-Fi，在平板或手机浏览器输入 Windows 窗口显示的网址，再输入 4 位 PIN。镜像主屏无需安装虚拟显示器驱动。
3. **需要独立桌面时切换到扩展模式。** 在 Windows 端安装并添加虚拟显示器，在系统显示设置中选择“扩展这些显示器”，再回到 PadScreen 选择虚拟屏。

> **隐私提示**　局域网画面和操作指令以明文传输。请仅在可信网络中使用，勿将端口映射到公网。分享截图时遮挡 PIN，复制的连接链接也可能包含 PIN。

| 设备 | 推荐连接方式 | 有线选项 |
| --- | --- | --- |
| iPad / iPhone | Safari 或 SwiftUI 客户端 | iPad 原生应用支持 USB 数据线直连，Windows 需安装 Apple Mobile Device Service |
| Android 平板或手机 | 浏览器或 Kotlin 客户端 | USB 网络共享、以太网，或在已授权的开发设备上使用 ADB |
| HarmonyOS 及其他设备 | 支持 WebSocket 和 Canvas 的浏览器 | 通过以太网接入同一局域网 |

## 界面预览

![Windows 端](docs/images/windows-app.png)

| 浏览器连接页（平板 / 手机通用） | 投屏中 |
| --- | --- |
| ![连接页](docs/images/web-connect.png) | ![投屏](docs/images/web-stream.png) |

![网页端设置面板](docs/images/web-settings.png)

---

## 1. 主要功能

- **无线模式**：平板/手机与 Windows 连同一个 Wi‑Fi，输入地址 + 4 位 PIN。
- **USB 数据线直连**：iPad 打开 App 后插上数据线，Windows 自动通过 USB 通道连接；不需要 Wi‑Fi、不需要找“USB 网络共享”。短暂断开会自动重连，1.5 秒内恢复不会闪回连接页。（Windows 需有 Apple Mobile Device Service，安装 iTunes/Apple Devices 后即有。）
- **USB‑C 以太网（备选）**：USB‑C 转以太网 / USB 网络共享，Windows 自动优先选择有线网卡。
- **两种画面**：
  - **镜像**：把当前主屏完整投到平板，不需要装驱动。
  - **扩展**：安装包内置虚拟显示器驱动，应用内一键安装 + 添加虚拟屏，不需要单独下载。
- **触摸回传**：直接触控 / 触控板两种模式，单击、拖拽、双指滚动、长按右键。
- **同样的推流选项**：网页端和 iPad 原生端都能调 24/30/45/60/90/120 FPS、1280/1600/1920/2560 宽、画质 35–90、镜像/扩展、显示器。模式由当前显示器自动映射：主屏=镜像，任何非主屏=扩展，不再依赖驱动名称判断。
- **多客户端接口**：`/api/info` + WebSocket `hello` 暴露协议、编码、能力、端点与客户端列表；`client=ios|android|harmony|web|desktop` 只用于标识（未知值归为 `unknown`），不改变协议。
- **局域网直连**：画面和输入不经过任何云端；默认端口 `8765`。

## 2. 连接方式详解

### 2.1 运行

1. 下载并完整解压 `PadScreen-win-x64.zip`。
2. 双击 `PadScreen.exe`。Windows 防火墙第一次询问时，勾选**专用网络**并允许。
3. 窗口会显示：
   - 连接地址，例如 `http://192.168.1.8:8765/`
   - 4 位 PIN，例如 `3327`
4. 平板/手机与电脑连同一个 Wi‑Fi，浏览器打开地址，输入 PIN，点“连接”。
5. 想当 App 用：浏览器菜单 → **添加到主屏幕**（iPad Safari、Android Chrome 等平板/手机浏览器均支持）。

> 也可以点 Windows 端的“复制地址”，它复制的是带 PIN 的一键连接地址，设备打开后会自动连接。

### 2.2 无线模式

- Windows 端“连接方式”选 **无线 · 同一 Wi‑Fi**。
- 确保路由器没有开启“AP 隔离/客户端隔离”；公司网络常会拦截 8765 端口。
- 如果连不上，先在设备浏览器打开 `http://电脑IP:8765/health`，能返回 JSON 就说明网络通了。

### 2.3 USB 数据线直连（插线即用）

这是当前版本的主要连接方式，不需要 Wi‑Fi，也不需要找“USB 网络共享”：

1. iPad 安装好 PadScreen App，打开后停在连接页（会自动启动 USB 监听）。
2. 用 USB‑C 数据线连接 iPad 与 Windows。
3. Windows 端 PadScreen 打开时已自动启动 `iproxy`；检测到 iPad 后会通过 USB 自动连接，iPad 自动切到投屏页。
4. Windows 窗口底部会显示 `USB：已连接`；不需要输入 IP/PIN。

> 需要 Windows 上有 **Apple Mobile Device Service**（安装 iTunes 或 Apple Devices 后自动存在）。这是 Apple 的 USB 驱动服务，不是 PadScreen 额外安装的组件；没有它，Windows 无法通过数据线识别 iPad。

如果 USB 连接不上，仍可使用 Wi‑Fi，或使用下面的 USB‑C 以太网备选方案。

### 2.4 USB‑C 以太网（备选有线）

- **USB‑C 转以太网转接器**：平板插上转接器 → 设置 → 以太网 → 确认拿到 IP；Windows 用网线接同一个路由器/交换机。
- **USB 网络共享**：部分蜂窝版平板会识别成以太网。
- Windows 端“连接方式”选 **有线 · USB‑C 以太网/共享**，用窗口显示的地址 + PIN 连接。

### 2.5 扩展模式（真正的第二块屏）

镜像模式不需要驱动；扩展模式需要一块虚拟显示器。安装包已经内置驱动：

1. 点 Windows 端“扩展模式”卡片里的 **安装虚拟显示器**。
2. 程序会直接安装包内自带的 [Parsec Virtual Display Driver](https://github.com/nomi-san/parsec-vdd)（MIT License），只需在 UAC 弹窗中允许一次，不再另外下载。
3. 安装完成后会自动刷新并尝试添加虚拟屏；如果没有自动添加，点 **添加虚拟屏**。
4. Windows 设置 → 系统 → 显示，确认选择的是“**扩展这些显示器**”，并把虚拟屏拖到主屏旁边。
5. 在 PadScreen 的“显示器”下拉框里选择带“**虚拟**”标记的那块屏。
6. “模式”选 **扩展 · 虚拟显示器**。

之后把窗口拖到平板方向，就是第二块屏。虚拟屏不需要时可以点“移除虚拟屏”。详见 [`docs/virtual-display.md`](docs/virtual-display.md) 与 [`docs/wireless-ux.md`](docs/wireless-ux.md)。

## 3. 客户端

### 3.1 网页 / PWA（全平台）

Windows 端直接提供，平板/手机浏览器打开地址即可：

- iPad Safari、Android Chrome/Edge、HarmonyOS 浏览器均可。
- 可“添加到主屏幕”，全屏使用。
- 支持直接触控、触控板、双指滚动、长按右键。
- 投屏页齿轮「画面设置」可调 FPS、分辨率、画质、镜像/扩展、显示器，和 Windows 端选项一致。

源码在 `src/PadScreen.Windows/web/index.html`，构建时内嵌进 exe。

### 3.2 iOS / iPadOS 原生 App（无需 Mac）

`clients/ios/` 是完整的 SwiftUI 工程，用 XcodeGen 生成，不提交 `.xcodeproj`。

- 打开 App 后会自动监听 USB；插上数据线，Windows 端会自动连接，不需要输入 IP/PIN。
- 投屏页齿轮「推流设置」可调 FPS、分辨率、画质、镜像/扩展、显示器。
- 画面按 aspect-fit 完整显示；服务端改分辨率后会自动按真实帧尺寸重算比例。

从上方移动端下载页获取未签名 IPA，或在自己的仓库中运行 Build unsigned iOS IPA 工作流。

自签安装：

- **Sideloadly**（Windows，最常用）：iPad 用数据线连电脑 → 拖入 IPA → 填 Apple ID → Start。
- **AltStore**：Windows 装 AltServer，iPad 装 AltStore，在 My Apps 里导入 IPA；保持 AltServer 运行可自动续签。
- 免费 Apple ID 签名 **7 天过期**，到期重签；AltStore 可自动刷新。
- 首次打开如果提示“未受信任的开发者”：设置 → 通用 → VPN 与设备管理 → 信任你的 Apple ID。

详细步骤见 [`clients/ios/README.md`](clients/ios/README.md) 和 [`docs/ios-build.md`](docs/ios-build.md)。

### 3.3 Android 原生 APK

`clients/android/` 是原生 Kotlin 客户端（OkHttp WebSocket + Canvas + 原生设置面板），通过 GitHub Actions 构建：

1. 从上方移动端下载页获取调试版 APK，或在自己的仓库中运行 **Build Android APK**。
2. 如果自行构建，下载 artifact `PadScreen-android-debug-apk`，得到 `PadScreen-android-debug.apk`。
3. 传到 Android 手机/平板，允许“安装未知来源应用”后安装。
4. Android 使用 Wi‑Fi、USB‑C 以太网或 USB 网络共享接入；不支持 iOS 那种 `iproxy` 数据线通道。

连接页填 Windows 地址 + PIN，会自动保存并下次自动连接；投屏页支持直接触控/触控板、双指滚动、长按右键和完整推流设置。

HarmonyOS 目前请直接用网页客户端，原生接入规范见 [`docs/platforms.md`](docs/platforms.md) 和 [`clients/harmony/README.md`](clients/harmony/README.md)。

## 4. 操作说明

| 操作 | 直接触控 | 触控板 |
| --- | --- | --- |
| 移动鼠标 | 手指点哪去哪 | 单指滑动 |
| 单击 | 轻点 | 轻点（点当前光标） |
| 拖拽 | 按住拖动 | — |
| 右键 | 长按 0.6 秒 | 双指轻点 |
| 滚动 | 双指上下拖 | 双指上下拖 |
| 切换模式 | 底部工具栏 | 底部工具栏 |

- 画面按 aspect‑fit 居中，黑边区域不发送坐标。
- 顶部/底部工具栏 3–4 秒无操作自动淡出；点屏幕边缘可再唤出。
- 关闭 Windows 端“允许平板/手机触摸/鼠标”后，设备只能看不能控。

## 5. 性能与画质

- 服务器只保留**最新一帧**：网络慢时丢旧帧，不会越堆越延迟。
- 自适应画质会在编码变慢时自动降质量，优先保证流畅。
- 新版本默认使用 **DXGI Desktop Duplication + GPU 缩放**；显卡/远程桌面不支持时自动回退 GDI。
- 画面卡顿时，先降低分辨率和目标帧率，再调整 JPEG 画质。实际帧率受显卡、网络和接收设备影响。
- 延迟主要由 Wi‑Fi/USB 质量、抓屏和 JPEG 编码决定；5 GHz Wi‑Fi 或 USB 数据线明显优于 2.4 GHz。

## 6. 常见问题

**PIN 不对？** 以 Windows 窗口当前显示的 4 位数字为准；点 PIN 右边的 `↻` 可重新生成（已连接设备不受影响）。连续输错 5 次，同一 IP 会被锁定 60 秒。

**设备连不上？**

1. 确认在同一网段（例如都是 `192.168.1.x`）。
2. Windows 防火墙允许 `PadScreen.exe` 的专用网络入站；或管理员运行 `allow-firewall.ps1`。
3. 路由器关闭 AP 隔离。
4. 设备第一次连接时允许“本地网络”（iOS 会弹窗；Android/HarmonyOS 视系统而定）。
5. 用设备浏览器打开 `http://电脑IP:8765/health` 验证。

**USB 数据线连不上？** 确认 Windows 有 `Apple Mobile Device Service`（安装 iTunes/Apple Devices 后存在），iPad 已打开 PadScreen 并允许“本地网络”，数据线支持数据传输（不是只充电线）。Windows 端底部会显示 USB 状态；仍不行时点“刷新地址”会同时重启 USB 代理，或先用 Wi‑Fi。

**扩展模式没有虚拟屏？** 安装包已内置驱动，点“安装虚拟显示器”并按 UAC 允许即可；安装后 Windows 可能需要几秒才识别。仍不显示时，点“添加虚拟屏”，再回 PadScreen 点“刷新列表”。

**画面是黑的？** 检查是否选了正确的显示器；扩展模式下虚拟屏可能被 Windows 放在主屏的左边/右边。也可以在 Windows 显示设置里点“标识”确认。

**能看不能点？** 确认 Windows 端“允许平板/手机触摸/鼠标”已勾选。如果要控制“以管理员身份运行”的程序（任务管理器、部分游戏/工具），Windows 会阻止普通权限程序注入输入，请右键 PadScreen.exe → **以管理员身份运行**。

**系统提示发布者未知？** 请先核对文件来源。无法确认时停止运行，改用自己审核过的源码构建。

**能上架 App Store 吗？** 当前是自签/侧载用途，使用局域网明文 `ws://`；上架需要额外审核与 ATS 说明，不在当前版本范围。

## 7. 从源码构建

[GitHub Actions](https://github.com/1295935098-oss/padscreen/actions) 在 `main` 分支对应平台源码更新时构建该平台。推送 `v*` 标签会构建三个平台。构建成功后，工作流更新上方对应的固定下载链接。V10 原版 EXE 单独保留。

### Windows（需要 .NET 8 SDK）

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build-windows.ps1
```

产物：`dist/PadScreen-win-x64-v1.0.10.zip`（自包含单文件，目标机不需要装 .NET）。

开发构建：

```powershell
dotnet build .\src\PadScreen.Windows\PadScreen.Windows.csproj -c Release
```

### iOS（需要 macOS + Xcode，或直接用 GitHub Actions）

```bash
brew install xcodegen
cd clients/ios
xcodegen generate
open PadScreen.xcodeproj
```

无 Mac 时：GitHub Actions 会执行 `xcodegen` + `xcodebuild`，产出未签名 IPA；工作流见 `.github/workflows/build-ios.yml`。

### 项目结构

```text
padscreen/
├── src/PadScreen.Windows/     # Windows WinForms 端（C# / .NET 8）
│   ├── CaptureEngine.cs       # DXGI / GDI 抓屏 + JPEG 编码 + 鼠标指针
│   ├── WebServer.cs           # HTTP API + WebSocket + 帧广播
│   ├── InputController.cs     # SendInput 绝对/相对鼠标
│   ├── UsbTransport.cs        # USB 数据线直连（iproxy + 帧协议）
│   ├── VirtualDisplay.cs      # 检测/安装/添加 Parsec 虚拟显示器
│   ├── MainForm.cs            # 深色中文 UI
│   └── web/index.html         # 全平台 Web/PWA 客户端
├── clients/
│   ├── ios/                   # SwiftUI 原生客户端（XcodeGen，含 USB TCP 服务端）
│   ├── android/               # Kotlin 原生客户端
│   └── harmony/               # 预留：ArkTS 客户端
├── scripts/                   # 构建、防火墙、虚拟显示器安装
├── docs/
│   ├── protocol.md            # 局域网协议
│   ├── platforms.md           # 平台接入规范（Android/HarmonyOS）
│   ├── ios-build.md           # iOS 构建/签名
│   └── virtual-display.md     # 扩展模式
└── .github/workflows/         # Windows / iOS / Android 自动构建
```

## 8. 已知限制

- **USB 数据线直连依赖 Apple Mobile Device Service**：这是 Windows 识别 iPad 的系统服务，装 iTunes/Apple Devices 后即有；PadScreen 已内置 `iproxy`，但不会也不应替代 Apple 的 USB 驱动服务。
- 回退到 GDI 抓屏时，高分辨率可能增加 CPU 占用。
- 无音频传输；无剪贴板同步；无多指手势（缩放/旋转）。
- HarmonyOS 原生客户端尚未实现；当前网页客户端已可用，接口见 `docs/platforms.md`。
- 明文局域网协议，仅限可信网络；不要把 8765 暴露到公网。
- 虚拟显示器驱动由第三方提供，安装需要管理员权限；卸载请在 Windows 设备管理器/Parsec 控制面板中操作。

## 9. 安全说明

- 默认只接受带 4 位 PIN 的 WebSocket 连接；PIN 错误会延迟 600 ms。
- 服务监听所有网卡的 8765 端口；建议只在专用网络使用，并在 Windows 防火墙中限制为专用/域网络。
- 不要把端口映射到公网，不要在公共 Wi‑Fi 上使用。
- PIN 会显示在 Windows 窗口和复制出的链接里；截屏分享时注意遮挡。

## 10. 第三方与许可

- 本项目代码：MIT License，见 [`LICENSE`](LICENSE)。
- 扩展模式的虚拟显示器：[nomi-san/parsec-vdd](https://github.com/nomi-san/parsec-vdd)，MIT License；安装包内置官方 setup，不修改驱动。
- USB 直连使用 [libimobiledevice / libusbmuxd](https://github.com/libimobiledevice-win32/libimobiledevice-vs) 的 `iproxy`，LGPL-2.1；只调用命令行。
- PadScreen 与 Parsec / Apple 无隶属关系。
