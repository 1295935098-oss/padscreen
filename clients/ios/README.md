# PadScreen for iPad / iPhone

PadScreen 的 iOS / iPadOS 原生客户端（iPad + iPhone）。Windows 端推送 JPEG 或兼容的 USB H.264 画面，客户端负责全屏显示，并把触摸、滚动换算成鼠标事件回传。支持**无线 Wi-Fi** 与 **USB 数据线直连**：打开 App 后自动监听 8765，Windows 通过 `iproxy` 连接，插线即用；也支持 USB-C 以太网作为备选。投屏页齿轮可调 FPS/分辨率/画质/镜像扩展/显示器，与 Windows 端一致。本目录只包含 iOS 客户端；Windows 端位于 `../../src/PadScreen.Windows`。

连接页和投屏设置的地球图标可切换跟随系统、简体中文和 English。「USB 低延迟预设」使用 60 FPS 和画质 60。点「填入」后再点「应用设置」生效。

Tap the globe on the connection screen or in stream settings to choose your language. Sign the IPA before installing it. The low-latency USB preset uses 60 FPS and quality 60. Tap **Use**, then **Apply settings**.

- 最低系统：iOS / iPadOS 15.0
- 设备：iPad 与 iPhone（`TARGETED_DEVICE_FAMILY = 1,2`）
- 依赖：无第三方库（USB TCP 监听用系统 Network.framework）
- 工程描述：[`project.yml`](project.yml)
- CI 出包：[`../../.github/workflows/build-ios.yml`](../../.github/workflows/build-ios.yml)

## 1. 源码结构

```text
clients/ios/
├── project.yml                     # XcodeGen 工程描述
├── PadScreen/
│   ├── PadScreenApp.swift          # App 入口、根导航
│   ├── ConnectView.swift           # 连接页：地址/PIN、校验、错误提示
│   ├── StreamView.swift            # 投屏页：帧显示、工具栏、重连遮罩
│   ├── StreamClient.swift          # WebSocket、JPEG 解码、心跳、重连
│   ├── TouchSurface.swift          # UIKit 触摸层 + 直接触控/触控板
│   ├── Theme.swift                 # 配色、背景、Logo、工具栏淡出
│   ├── Info.plist                  # 本地网络权限、ATS、横竖屏、启动屏
│   └── Assets.xcassets/
│       ├── AppIcon.appiconset/     # 单尺寸 1024×1024 图标
│       ├── AccentColor.colorset/   # 青蓝强调色
│       └── LaunchBackground.colorset/
└── tools/
    ├── make_icon.py                # 可选的图标再生成脚本（Pillow）
    └── validate_project.py         # 无 Mac 环境下的工程/资源静态校验（PyYAML）
```

`.xcodeproj` 不入库，统一由 `xcodegen generate` 生成。

## 2. 功能

### 连接页

- 深色渐变 UI：标题 PadScreen、副标题「把平板变成 Windows 的第二块屏」。
- 地址支持粘贴 `192.168.1.8`、`192.168.1.8:8765`、`http://192.168.1.8:8765`、`ws://192.168.1.8:8765/ws?pin=1234`；自动提取 host，未写端口时默认 `8765`。
- 4 位数字 PIN；连接中显示 loading；失败显示中文原因（地址无效、PIN 错误、超时、无法连接等）。
- 最近使用的地址与 PIN 保存在 `UserDefaults`（`PadScreen.lastHost` / `PadScreen.lastPin`），下次启动自动填充，但**不会自动连接**。
- 提示用户「在 Windows 上打开 PadScreen，地址和 PIN 会显示在窗口里」；连接页同时显示 USB 状态，打开 App 后会自动监听 USB，插线即可由 Windows 自动连接。

### 投屏页

- `UIImageView` 显示 JPEG，`contentMode = .scaleAspectFit`、黑底、全屏。
- 进入后禁止自动锁屏（`isIdleTimerDisabled = true`），隐藏状态栏；iOS 16+ 额外隐藏 Home Indicator（`.persistentSystemOverlays(.hidden)`）。
- 支持横竖屏旋转；工具栏 3 秒无操作淡出，点击屏幕四边可再次唤出。
- 顶部悬浮工具栏：返回/断开、Windows 名称、显示器名与推流分辨率、实时 FPS/Mbps、连接状态点。
- 底部工具栏：在「直接触控」和「触控板」之间切换，并显示当前模式的操作提示。
- 断线自动重连：`1s → 2s → 4s → 8s → 15s` 封顶；全屏半透明遮罩显示「正在重连…」、第几次尝试、原因和「返回连接页」。
- 用户主动断开不重连；切后台主动断开，回前台自动重连。

### 输入映射

**直接触控**

- 按下先发 `move` 再发 `down`，保证 Windows 光标先到手指位置再按下，可直接拖拽窗口。
- 移动发 `move`，抬起发 `up`。
- 长按 0.6 秒且未移动：先发 `up` 释放左键，再发右键 `click`；本次抬起时不再重复发送 `up`，避免 Windows 左键卡住。
- 视频按 aspect-fit 计算实际显示矩形，letterbox 区域直接拒绝触摸，不发坐标。

**触控板**

- 单指滑动：`rmove`（dx/dy 为相对 iPad 视图宽高的归一化比例）。
- 单指轻点：在当前 Windows 光标处发送左键 `click`（不传坐标，避免光标跳动）。
- 双指滑动：`scroll`（`dy > 0` 表示向上滚动）。
- 双指轻点：在当前 Windows 光标处发送右键 `click`（不传坐标）。
- 不再绘制本地虚拟光标：画面里显示的就是 Windows 的真实光标，避免双光标造成误判。
- 轻点判定带位移阈值与时间窗口，滚动后不会误触发点击。

所有触摸事件都走 `UIView` 原生 `touchesBegan/Moved/Ended/Cancelled`，`isMultipleTouchEnabled = true`，不添加系统滚动/手势识别器。

## 3. 用 GitHub Actions 出未签名 IPA

工作流文件：`.github/workflows/build-ios.yml`，仓库根目录必须是 `padscreen/`（即 `.github` 与 `clients/ios/` 同级）。

触发方式：

1. GitHub 页面 → Actions → **Build unsigned iOS IPA** → Run workflow。
2. 选择分支并确认运行。推送标签不会自动发布安装包。

流程：

1. `macos-15` + 预装 Xcode。
2. Preflight：检查必需文件、`plutil -lint` 校验 Info.plist、`python3` 解析所有 `Contents.json`、`sips` 校验图标必须为 1024×1024、打印 Xcode/SDK 版本、拒绝仓库里出现 `.xcodeproj`。
3. `brew install xcodegen`，`xcodegen generate --spec project.yml`。
4. `xcodebuild` 以 `CODE_SIGNING_ALLOWED=NO CODE_SIGNING_REQUIRED=NO CODE_SIGN_IDENTITY=""` 构建 Release arm64。
5. 把 `PadScreen.app` 放进 `Payload/`，`zip` 成 `PadScreen-unsigned.ipa`，打印 SHA-256。
6. 用 `actions/upload-artifact@v4` 上传 artifact：**PadScreen-v15-iPad**（含未签名 IPA 和调试符号，保留 7 天）。

[从正式版下载 IPA](https://github.com/1295935098-oss/padscreen/releases/download/v1.0.16/PadScreen-1.0.16-iPad-unsigned.ipa)，或下载本次构建的 artifact 后解压，得到 `PadScreen-v16-unsigned.ipa`。这是**未签名**包，必须用下面的方式自签后才能装到真机。

## 4. 自签安装

> 注意：Sideloadly/AltStore 的首装数据线只用于签名安装；安装完成后 PadScreen 自身也支持 USB 数据线直连，打开 App 插线即可，不需要 Wi-Fi。

### 方式 A：Sideloadly（Windows，最常用）

1. 从 <https://sideloadly.io> 下载安装 Sideloadly；Windows 需要 iTunes 或 Apple Devices 提供驱动。
2. iPad 用数据线连接电脑，iPad 上点「信任此电脑」。
3. 打开 Sideloadly，把已下载的 IPA 拖进去。
4. 填写 Apple ID；如果开了双重认证，按提示输入验证码（部分版本需要 App 专用密码）。
5. 点 Start。Sideloadly 会自动创建开发证书、注册设备、签名并安装。
6. iPad 上：设置 → 通用 → VPN 与设备管理 → 开发者 App → 信任你的 Apple ID。
7. 回到桌面打开 PadScreen。

### 方式 B：AltStore（可自动续签）

1. Windows 安装 AltServer（<https://altstore.io>），同时安装 iTunes / iCloud。
2. iPad 连接同一 Wi-Fi 或用数据线，AltServer 菜单选择 Install AltStore → 选择你的 iPad。
3. iPad 上信任 AltStore 的开发者证书。
4. 把已下载的 IPA 传到 iPad（AirDrop / 文件 App / iCloud Drive），在 AltStore 的 My Apps 里点 + 选择该 IPA。
5. 保持 AltServer 在 Windows 上运行、iPad 与电脑同一 Wi-Fi，AltStore 会在后台续签。

### 免费 Apple ID 的限制

- 用免费 Apple ID 签名的 App **7 天后过期**，过期后图标还在但打不开，需要重新用 Sideloadly 装一次，或在 AltStore 里 Refresh。
- 免费账号同时最多 3 个自签 App；每 7 天最多注册 10 个 App ID。
- 付费开发者账号（$99/年）签名的 App 有效期 1 年。
- 证书/描述文件过期不会影响 Windows 端和局域网协议，只是 iOS 拒绝启动。
- 自签 App 无法使用推送、iCloud 等需要 entitlement 的能力；PadScreen 不需要这些。

## 5. 无线 / USB 数据线 / 有线以太网

PadScreen 的 iPad 端支持三种接入：Wi-Fi、USB 数据线直连、USB-C 以太网（备选）。

### 5.1 USB 数据线直连（推荐，插线即用）

1. Windows 安装 iTunes 或 Apple Devices（提供 Apple Mobile Device Service）。
2. iPad 打开 PadScreen，停在连接页；App 会自动启动 USB 监听（页面会显示「USB 已就绪」）。
3. 用支持数据传输的 USB-C 线连接 iPad 与 Windows。
4. Windows 端 PadScreen 会自动通过 `iproxy` 连接 iPad，iPad 自动进入投屏页，底部显示 `USB：已连接`。
5. 不需要输入 IP/PIN，也不需要 Wi-Fi。首次可能需要在 iPad 上允许「本地网络」。

### 5.2 无线（Wi-Fi）

1. iPad 与 Windows 连接同一个 Wi-Fi，并确认在同一网段（例如都是 `192.168.1.x`）。
2. Windows 端 PadScreen 窗口选择「无线 · 同一 Wi-Fi」，记下窗口显示的地址和 4 位 PIN。
3. 不要使用开启了「AP 隔离/客户端隔离」的公共 Wi-Fi 或访客网络；iPad 上的 VPN/代理也可能影响局域网访问。
4. iPad 输入该地址和 PIN，点「连接 Windows」。

### 5.3 USB-C 以太网（备选）

1. 准备 USB-C 转以太网适配器（或带以太网的 USB-C 扩展坞），把网线接到与 Windows 相同的路由器/交换机。
2. iPad 设置 → 以太网 会出现新接口，确认已获得 IP（例如 `192.168.1.x`），并与 Windows 有线网卡在同一网段。
3. Windows 端 PadScreen 窗口把连接方式切到「有线 · USB-C 以太网/共享」，记下窗口显示的**有线地址**和 PIN。
4. iPad 输入 Windows 的**有线地址**（不是 iPad 自己的 IP），点「连接 Windows」。

### 5.3 首次连接与权限

1. Windows 防火墙首次询问时允许 PadScreen 访问**专用网络**；把当前网络配置为「专用」。
2. iPad 第一次连接时，系统会弹出「PadScreen 想要查找并连接本地网络上的设备」→ 选择**允许**。
3. 如果误点了拒绝：设置 → 隐私与安全性 → 本地网络 → 打开 PadScreen（iPadOS 15 在 设置 → 隐私 → 本地网络）。
4. 输入地址和 PIN，点「连接 Windows」。成功后自动进入横屏/竖屏全屏投屏页。

> PIN 只用于家庭/办公室局域网，WebSocket 是明文 `ws://`，不要把 8765 端口暴露到公网。有线链路同样属于局域网，仍需信任同一网络中的其他设备。

## 6. 本地 Xcode 构建（有 Mac 时）

```bash
brew install xcodegen
cd clients/ios
xcodegen generate
open PadScreen.xcodeproj
```

在 Xcode 的 Signing & Capabilities 里选择自己的 Team，连接 iPad 运行。无需 CocoaPods/SPM。

也可以命令行构建未签名包：

```bash
xcodebuild \
  -project PadScreen.xcodeproj \
  -scheme PadScreen \
  -configuration Release \
  -sdk iphoneos \
  -derivedDataPath build \
  CODE_SIGNING_ALLOWED=NO CODE_SIGNING_REQUIRED=NO CODE_SIGN_IDENTITY="" \
  build
```

没有 Mac 时，可以在仓库根目录先跑静态校验（需要 PyYAML）：

```bash
python clients/ios/tools/validate_project.py
```

它会检查 YAML/JSON/Plist、图标尺寸、Swift 括号，以及是否误提交了 `.xcodeproj`。

## 7. 常见问题

**Q：提示「PIN 不正确」？**
核对 Windows 窗口当前显示的 4 位数字；PIN 可能每次启动都会变化。仍失败时确认连接的是 PadScreen 而不是同端口的其他服务。

**Q：连接超时 / 无法连接？**
USB 直连：确认 Windows 有 Apple Mobile Device Service（iTunes/Apple Devices）、iPad 已打开 App 并允许本地网络、数据线支持数据传输；Windows 底部应显示 `USB：已连接`。Wi-Fi：检查地址、同网段、防火墙、AP 隔离、VPN/代理，可用 iPad Safari 打开 `http://<电脑IP>:8765/health` 验证。

**Q：USB 数据线连不上？**
先看 Windows 底部 USB 状态。若显示等待设备，确认 iPad App 停在连接页、线不是纯充电线；若显示代理未运行，安装 iTunes/Apple Devices 后重启 PadScreen。仍不行可改用 Wi-Fi 或 USB-C 以太网。

**Q：地址被判定为无效？**
只填 host 或 `host:port` 即可；客户端接受 `http://` / `ws://` 前缀，但会拒绝带多余路径的地址。默认端口 8765。

**Q：画面有黑边，点击黑边没反应？**
这是有意的：视频按 aspect-fit 居中显示，letterbox 区域不发送坐标，避免点到屏幕外。黑边区域可用来唤出工具栏。

**Q：长按右键后 Windows 左键会卡住吗？**
不会。直接触控长按触发时先发左键 `up` 释放按键，再发右键 `click`；手指抬起时不会再重复发 `up`。这是为了避免 Windows 停留在左键按下状态。

**Q：触控板点击时 Windows 光标会跳吗？**
不会。触控板模式不再绘制本地虚拟光标，单指轻点/双指轻点发送的是不带坐标的 `click`，Windows 在当前真实光标位置点击。单指滑动仍然用 `rmove` 移动真实光标。

**Q：App 7 天后打不开？**
免费 Apple ID 签名过期，重新用 Sideloadly 安装或 AltStore Refresh。

**Q：iOS 提示「未受信任的开发者」？**
设置 → 通用 → VPN 与设备管理 → 开发者 App → 信任对应 Apple ID。

**Q：构建 CI 失败？**
先看 Actions 里 Preflight 哪一步失败；如果是 `xcodegen`/Xcode 版本问题，确认 runner 是 `macos-15` 且 `brew install xcodegen` 成功。构建日志会作为 `PadScreen-build-log` artifact 上传。

**Q：可以上架 App Store 吗？**
当前是自签/侧载用途，且使用明文局域网 WebSocket；上架需要额外的审核与 ATS 说明，不在本项目范围内。

## 8. 协议实现对照

| 协议项 | 客户端实现 |
| --- | --- |
| `GET /ws?pin=…&maxw=2048&client=ios` | `StreamClient.makeURL()` |
| `hello`（w/h/name/monitor） | 更新 `videoSize`、工具栏名称 |
| 二进制 JPEG | 后台 `UIImage(data:)` 解码；只保留最新帧 |
| `stats`（fps/mbps/quality/ms） | 工具栏 FPS/Mbps |
| `move` / `down` / `up` / `click` | `TouchSurface` 直接触控 |
| `click`（无坐标，点击当前光标） | 触控板轻点/双指轻点 `sendClickCurrent` |
| `rmove` / `scroll` | `TouchSurface` 触控板 |
| 心跳/超时 | 10s `sendPing`；30s 无帧重连 |
| 重连 | 1/2/4/8/15s 退避 |

## 9. 安全说明

- 连接为局域网明文 `ws://`，PIN 只防误连，不防同网段抓包；无线和有线都是如此。
- 地址与 PIN 存在 `UserDefaults` 明文里；这是连接便利性与安全性的取舍。
- 不要在公共 Wi-Fi、访客网络或开启端口转发的路由器上使用。
- 客户端不采集、不上传任何画面或输入数据。
