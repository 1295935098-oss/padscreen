# PadScreen

**把 iPad 变成 Windows 的第二块屏。** 无线 / USB‑C 有线双模式，支持镜像、扩展屏、触摸回传，全中文界面。

![Windows 端](docs/images/windows-app.png)

| Safari / PWA 连接页 | iPad 投屏中 |
| --- | --- |
| ![连接页](docs/images/web-connect.png) | ![投屏](docs/images/web-stream.png) |

---

## 1. 它能做什么

- **无线模式**：iPad 与 Windows 连同一个 Wi‑Fi，输入地址 + 4 位 PIN 即可。
- **有线模式**：iPad 通过 USB‑C 以太网转接器 / USB 网络共享接入，Windows 端自动优先选择有线网卡，延迟更稳。
- **两种画面**：
  - **镜像**：把当前主屏完整投到 iPad，不需要装驱动。
  - **扩展**：安装虚拟显示器后，iPad 成为真正的第二块屏，窗口可以拖过去。
- **触摸回传**：直接触控 / 触控板两种模式，单击、拖拽、双指滚动、长按右键。
- **两个客户端**：
  - `web/`：iPad Safari 直接打开，无需安装，可“添加到主屏幕”。
  - `ipad/`：原生 SwiftUI App，GitHub Actions 在 macOS runner 上构建未签名 IPA，不需要自己有 Mac。
- **局域网直连**：画面和输入不经过任何云端；默认端口 `8765`。

## 2. 快速开始（Windows）

### 2.1 运行

1. 下载/解压 `PadScreen-win-x64-v1.0.0.zip`。
2. 双击 `PadScreen.exe`。Windows 防火墙第一次询问时，勾选**专用网络**并允许。
3. 窗口会显示：
   - 连接地址，例如 `http://192.168.1.8:8765/`
   - 4 位 PIN，例如 `3327`
4. iPad 与电脑连同一个 Wi‑Fi，Safari 打开地址，输入 PIN，点“连接”。
5. 想当 App 用：Safari → 分享 → **添加到主屏幕**。

> 也可以直接点 Windows 端的“复制地址”，它复制的是带 PIN 的一键连接地址，iPad 打开后会自动连接。

### 2.2 无线模式

- Windows 端“连接方式”选 **无线 · 同一 Wi‑Fi**。
- 确保路由器没有开启“AP 隔离/客户端隔离”；公司网络常会拦截 8765 端口。
- 如果连不上，先在 iPad Safari 打开 `http://电脑IP:8765/health`，能返回 JSON 就说明网络通了。

### 2.3 有线模式（USB‑C）

iPad 没有原生 USB 网卡，需要下面任意一种方式：

- **USB‑C 转以太网转接器**（推荐，最稳）：iPad 插上转接器 → 设置 → 以太网 → 确认拿到 IP；Windows 用网线接同一个路由器/交换机。
- **USB 网络共享**：部分 iPad 蜂窝版 / 共享设备会把 USB 网络共享识别成以太网。Windows 的“网络连接”里会出现新的以太网适配器。
- 也可以把 iPad 和 Windows 都接到同一个 USB‑C 扩展坞的以太网口。

然后在 Windows 端：

1. “连接方式”选 **有线 · USB‑C 以太网/共享**。
2. 看窗口里显示的“有线地址”，确认不是 Wi‑Fi 地址。
3. iPad 用这个地址 + PIN 连接。

> v1.0 的“有线”指 **USB‑C 以太网 / USB 网络共享**，不是一根 USB 数据线直连。纯数据线直连需要 `usbmuxd` 隧道，暂未集成，见 §8。

### 2.4 扩展模式（真正的第二块屏）

镜像模式不需要驱动；扩展模式需要一块虚拟显示器：

1. 点 Windows 端“扩展模式”卡片里的 **安装虚拟显示器**。
2. 脚本会自动请求管理员权限，下载并安装开源的 [Parsec Virtual Display Driver](https://github.com/nomi-san/parsec-vdd)（MIT License）。
3. 回到 PadScreen，点 **刷新列表** → **添加虚拟屏**。
4. Windows 设置 → 系统 → 显示，确认选择的是“**扩展这些显示器**”，并把虚拟屏拖到主屏旁边。
5. 在 PadScreen 的“显示器”下拉框里选择带“**虚拟**”标记的那块屏。
6. “模式”选 **扩展 · 虚拟显示器**。

之后把窗口拖到 iPad 方向，就是第二块屏。虚拟屏不需要时可以点“移除虚拟屏”。

## 3. iPad 原生 App（无需 Mac）

`ipad/` 是完整的 SwiftUI 工程，用 XcodeGen 生成，不提交 `.xcodeproj`。

### 3.1 GitHub Actions 出包

1. 把仓库推到 GitHub（或直接用本项目的仓库）。
2. Actions → **Build unsigned iOS IPA** → Run workflow。
3. 等待 5–10 分钟，绿色对勾后在该次运行页面底部下载 artifact `PadScreen-unsigned-ipa`。
4. 解压得到 `PadScreen-unsigned.ipa`。

### 3.2 自签安装

- **Sideloadly**（Windows，最常用）：iPad 用数据线连电脑 → 拖入 IPA → 填 Apple ID → Start。
- **AltStore**：Windows 装 AltServer，iPad 装 AltStore，在 My Apps 里导入 IPA；保持 AltServer 运行可自动续签。
- 免费 Apple ID 签名 **7 天过期**，到期重签；AltStore 可自动刷新。
- 首次打开如果提示“未受信任的开发者”：设置 → 通用 → VPN 与设备管理 → 信任你的 Apple ID。

详细步骤见 [`ipad/README.md`](ipad/README.md) 和 [`docs/ipad-build.md`](docs/ipad-build.md)。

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
- 关闭 Windows 端“允许 iPad 触摸/鼠标”后，iPad 只能看不能控。

## 5. 性能与画质

- 默认 `1920px` 宽、30 FPS、JPEG 画质 72；可在设置里调 `1280 / 1600 / 1920 / 2560`、`24 / 30 / 45 / 60 FPS`、画质 35–90。
- 服务器只保留**最新一帧**：网络慢时丢旧帧，不会越堆越延迟。
- 自适应画质会在编码变慢时自动降质量，优先保证流畅。
- 在 2240×1400 的测试机上，GDI 抓屏约 40 ms，实际约 19–20 FPS；1080p 屏幕通常可接近 30 FPS。4K/高刷屏建议选 1600 或 1920 宽。
- 延迟主要由 Wi‑Fi 质量、抓屏和 JPEG 编码决定；5 GHz Wi‑Fi 明显优于 2.4 GHz。

## 6. 常见问题

**PIN 不对？** 以 Windows 窗口当前显示的 4 位数字为准；点 PIN 右边的 `↻` 可重新生成（已连接设备不受影响）。

**iPad 连不上？**

1. 确认在同一网段（例如都是 `192.168.1.x`）。
2. Windows 防火墙允许 `PadScreen.exe` 的专用网络入站；或管理员运行 `allow-firewall.ps1`。
3. 路由器关闭 AP 隔离。
4. iPad 第一次连接时允许“本地网络”。
5. 用 Safari 打开 `http://电脑IP:8765/health` 验证。

**扩展模式没有虚拟屏？** 先安装驱动；安装后 Windows 可能需要几秒才识别。仍不显示时，打开 ParsecVDisplay 控制面板点 `Add display`，再回 PadScreen 点“刷新列表”。

**画面是黑的？** 检查是否选了正确的显示器；扩展模式下虚拟屏可能被 Windows 放在主屏的左边/右边。也可以在 Windows 显示设置里点“标识”确认。

**能看不能点？** 确认 Windows 端“允许 iPad 触摸/鼠标”已勾选。如果要控制“以管理员身份运行”的程序（任务管理器、部分游戏/工具），Windows 会阻止普通权限程序注入输入，请右键 PadScreen.exe → **以管理员身份运行**。

**首次运行被 SmartScreen 拦截？** 这是未购买代码签名证书的自制软件常见提示：更多信息 → 仍要运行。也可以对 exe 做一次本地签名/哈希校验。

**能上架 App Store 吗？** 当前是自签/侧载用途，使用局域网明文 `ws://`；上架需要额外审核与 ATS 说明，不在 v1.0 范围。

## 7. 从源码构建

### Windows（需要 .NET 8 SDK）

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build-windows.ps1
```

产物：`dist/PadScreen-win-x64-v1.0.0.zip`（自包含单文件，目标机不需要装 .NET）。

开发构建：

```powershell
dotnet build .\src\PadScreen.Windows\PadScreen.Windows.csproj -c Release
```

### iPad（需要 macOS + Xcode，或直接用 GitHub Actions）

```bash
brew install xcodegen
cd ipad
xcodegen generate
open PadScreen.xcodeproj
```

无 Mac 时：GitHub Actions 会执行 `xcodegen` + `xcodebuild`，产出未签名 IPA；工作流见 `.github/workflows/build-ios.yml`。

### 项目结构

```text
padscreen/
├── src/PadScreen.Windows/     # Windows WinForms 端（C# / .NET 8）
│   ├── CaptureEngine.cs       # GDI 抓屏 + JPEG 编码 + 鼠标指针
│   ├── WebServer.cs           # TCP HTTP + WebSocket + 帧广播
│   ├── InputController.cs     # SendInput 绝对/相对鼠标
│   ├── VirtualDisplay.cs      # 检测/添加 Parsec 虚拟显示器
│   ├── MainForm.cs            # 深色中文 UI
│   └── web/index.html         # Safari/PWA 客户端
├── ipad/                      # SwiftUI 原生客户端（XcodeGen）
├── scripts/                   # 构建、防火墙、虚拟显示器安装
├── docs/protocol.md           # 局域网协议
└── .github/workflows/         # Windows / iOS 自动构建
```

## 8. 已知限制

- **纯 USB 数据线直连暂未支持**：v1.0 的“有线”是 USB‑C 以太网/USB 网络共享。数据线直连需要集成 `usbmuxd`/`iproxy` 并把 iPad 端改成 TCP 服务端，计划在后续版本实现。
- 抓屏使用 GDI BitBlt，兼容性最好，但高分辨率高 DPI 下 CPU 占用较高；后续可换 Windows.Graphics.Capture + 硬件编码。
- 无音频传输；无剪贴板同步；无多指手势（缩放/旋转）。
- 明文局域网协议，仅限可信网络；不要把 8765 暴露到公网。
- 虚拟显示器驱动由第三方提供，安装需要管理员权限；卸载请在 Windows 设备管理器/Parsec 控制面板中操作。详见 [`docs/virtual-display.md`](docs/virtual-display.md)。

## 9. 安全说明

- 默认只接受带 4 位 PIN 的 WebSocket 连接；PIN 错误会延迟 600 ms。
- 服务监听所有网卡的 8765 端口；建议只在专用网络使用，并在 Windows 防火墙中限制为专用/域网络。
- 不要把端口映射到公网，不要在公共 Wi‑Fi 上使用。
- PIN 会显示在 Windows 窗口和复制出的链接里；截屏分享时注意遮挡。

## 10. 第三方与许可

- 本项目代码：MIT License，见 [`LICENSE`](LICENSE)。
- 扩展模式的虚拟显示器：[nomi-san/parsec-vdd](https://github.com/nomi-san/parsec-vdd)，MIT License；安装脚本只从官方 GitHub Release 下载，不修改驱动。
- PadScreen 与 Parsec 无隶属关系。

---

**PadScreen 1.0** · 把 iPad 变成 Windows 的第二块屏 · 局域网直连，不经过云端
