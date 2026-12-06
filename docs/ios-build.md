# iOS / iPadOS 客户端构建与安装说明

本文档面向需要修改或重新出包 PadScreen iOS 客户端的开发者，补充 [`../clients/ios/README.md`](../clients/ios/README.md) 之外的实现细节、CI 流程和验收清单。

## 1. 范围与约束

- iOS 客户端无第三方依赖，最低 iOS 15.0，支持 iPad + iPhone。
- 不提交 `PadScreen.xcodeproj`；XcodeGen 在本地或 CI 现场生成。
- 所有局域网连接使用明文 `ws://`，因此 Info.plist 必须放开 ATS。

## 2. 目录与生成关系

```text
padscreen/
├── .github/workflows/build-ios.yml   # macos-15 出未签名 IPA
├── docs/
│   ├── protocol.md                   # 已有协议
│   └── ios-build.md                 # 本文档
└── clients/ios/
    ├── project.yml                   # XcodeGen 输入
    ├── PadScreen/                    # 源码 + Info.plist + Assets
    └── tools/
        ├── make_icon.py              # 图标再生成脚本（Pillow）
        └── validate_project.py       # 无 Mac 环境下的工程静态校验
```

`xcodegen generate --spec clients/ios/project.yml` 会生成 `clients/ios/PadScreen.xcodeproj`。工程中：

- `sources: PadScreen` 自动收录 `.swift` 与 `Assets.xcassets`；
- `Info.plist` 被 `excludes` 排除，只通过 `INFOPLIST_FILE` 使用；
- target 名 `PadScreen`；bundle id `com.padscreen.app`；
- `TARGETED_DEVICE_FAMILY = "1,2"`；
- scheme 也叫 `PadScreen`，CI 才能直接 `-scheme PadScreen`。

## 3. 关键实现

### 3.1 连接页与状态机

`StreamClient` 是唯一的网络状态持有者：

```text
idle ──connect()──> connecting ──didOpen/hello──> connected
                         │                          │
                         │ 失败                     │ receive 失败 / close / 心跳失败 / 30s 无帧
                         ▼                          ▼
                      failed <──未成功连接──── reconnecting(attempt, delay) ──1/2/4/8/15s──> connecting
                                                                                │
用户 disconnect() ─────────────────────────────────────────────────────────────> idle
```

- 第一次连接失败直接进入 `failed`，连接页显示错误，不自动重连。
- 成功过一次后才启用自动重连，避免用户输错地址时无限重试。
- 重连遮罩在读 `state == .reconnecting` 时显示；用户点「返回连接页」会 `disconnect()`，不重连。
- 连接超时使用 12 秒 watchdog；除了 URLSession 自身的 `timeoutIntervalForRequest`，还检查 `task.response` 的 401/403，保证 PIN 错误能显示成中文。
- 错误映射集中在 `readableMessage(for:)`：超时、找不到主机、拒绝连接、断网、ATS、证书、未知错误都有对应文案。

### 3.2 WebSocket 收到的数据

- 文本：`hello` 更新 `serverName`、`monitorName`、`videoSize`；`stats` 更新 FPS/Mbps/质量/延迟。
- 二进制：认为是一整帧 JPEG；收到后只在主线程更新 `lastFrameAt`，然后把 `Data` 交给解码队列。
- `receive` 采用 completion 递归，但每次成功后把下一次 `receive` 异步投递到串行 `receiveQueue`，不会因递归增长调用栈。
- 解码队列用 `NSLock` 保护 `pendingFrame`：
  - 解码期间新帧只覆盖 `pendingFrame`；
  - 当前帧解码完立即取最新帧，旧帧被丢弃；
  - `UIImage(data:)` + `preparingForDisplay()` 全部在后台队列，主线程只赋值 `UIImageView.image`。
- 帧通过 `FrameStore.images`（Combine `PassthroughSubject`）直接推给 `UIImageView`，SwiftUI 视图树不按帧刷新。

### 3.3 心跳、超时、后台

- 连接成功后启动两个主线程 Timer：
  - 10 秒 `sendPing`，失败立即重连；
  - 1 秒检查 `now - lastFrameAt > 30`，超时重连。
- 切后台：`suspendForBackground()` 取消定时器、取消重连、关闭 socket，设置 `resumeAfterForeground`；回前台 `resumeAfterBackground()` 重新连接。
- 用户主动断开时 `manualDisconnect = true`，所有 delegate/receive 回调按当前 task 身份过滤，旧 socket 的迟到回调不会污染新连接。

### 3.4 触摸与坐标

`TouchSurfaceView.videoRect` 用 `hello` 的 `w/h` 做 aspect-fit：

```text
scale = min(viewWidth / videoWidth, viewHeight / videoHeight)
rect  = 居中、尺寸为 videoSize * scale
```

- `point(inside:with:)` 只在 `videoRect` 内返回 true，letterbox 区域完全收不到触摸；
- 归一化坐标 = `(point - rect.origin) / rect.size`，再 clamp 到 `0...1`。

**直接触控状态机**

```text
按下（矩形内）
  ├─ send move(x,y)
  ├─ send down(x,y,left)
  ├─ 启动 0.6s 长按计时
  ├─ 移动 > 8pt：标记 moved，取消长按
  └─ 长按触发且未移动：
        ├─ send up(x,y,left)      // 先释放左键，避免 Windows 卡在按下状态
        ├─ send click(x,y,right)
        └─ 标记 longPressFired
抬起
  ├─ longPressFired == false：send up(x,y,left)
  └─ longPressFired == true ：不再发 up（长按时已经发过）
```

**触控板状态机**

```text
第 1 根手指
  ├─ 单指移动：rmove(dx = Δx/viewW, dy = Δy/viewH)，移动真实 Windows 光标
  ├─ 抬起且位移 <= 5pt、时长 < 0.4s：click(button:left)，不传坐标
  └─ 第 2 根手指加入
        ├─ 双指移动 > 8pt：scroll(dy = -Δy * 0.04，累积取整；与网页端 26pt≈1 格一致)
        ├─ 双指抬起且位移 <= 12pt、时长 < 0.5s：click(button:right)，不传坐标
        └─ 先抬起一根：剩余手指不再移动光标，只等待手势结束
```

- 触控板不绘制本地虚拟光标，画面里的 Windows 光标就是唯一光标，避免“双光标”误判。
- 所有触摸都不经过 UIScrollView / 手势识别器；`isMultipleTouchEnabled = true`。
- 发送 JSON 在独立 `sendQueue` 上序列化后调用 `URLSessionWebSocketTask.send(.string)`，不阻塞主线程，且顺序稳定。

### 3.5 UI 细节

- 工具栏 `ChromeVisibility` 在 3 秒后 `withAnimation` 淡出；隐藏时在上下左右四边放置透明热区，点击任意边缘重新显示。
- 顶部工具栏：断开、Windows 名称、显示器/分辨率/地址、FPS/Mbps、状态点。
- 底部工具栏：直接触控 / 触控板切换 + 当前模式提示。
- 重连时自动隐藏工具栏，显示半透明遮罩、ProgressView、尝试次数、原因和返回按钮。
- 投屏页 `onAppear` 设置 `isIdleTimerDisabled = true`，`onDisappear` 恢复；`.statusBar(hidden: true)`；iOS 16+ 通过可用性判断调用 `.persistentSystemOverlays(.hidden)`。

## 4. 无线 / 有线双模式

iPad 端支持 Wi-Fi、USB 数据线直连、USB-C 以太网三种接入。

### 4.1 USB 数据线直连（推荐）

1. Windows 安装 iTunes 或 Apple Devices（提供 Apple Mobile Device Service）。
2. iPad 打开 PadScreen，连接页会自动启动 USB 监听，显示「USB 已就绪」。
3. 用支持数据传输的 USB-C 线连接 iPad 与 Windows。
4. Windows 端自动通过 `iproxy` 连接，iPad 自动进入投屏页；不需要 IP/PIN/Wi-Fi。
5. 首次可能需要在 iPad 上允许「本地网络」。

### 4.2 无线（Wi-Fi）

1. iPad 与 Windows 连接同一个 Wi-Fi，确认在同一网段（例如 `192.168.1.x`）。
2. Windows 端 PadScreen 窗口的连接方式选择「无线 · 同一 Wi-Fi」，窗口会显示对应地址和 PIN。
3. iPad 输入该地址和 PIN 连接。
4. 注意：公共 Wi-Fi/访客网络常开启 AP 隔离；iPad 上的 VPN/代理也可能让局域网访问走错路由。

### 4.3 USB-C 以太网（备选）

1. 把 USB-C 转以太网适配器（或带以太网的扩展坞）接到 iPad，网线接到与 Windows 相同的路由器/交换机。
2. iPad 设置 → 以太网 出现新接口，确认已获得 IP，且与 Windows 有线网卡在同一网段。
3. Windows 端 PadScreen 窗口把连接方式切到「有线 · USB-C 以太网/共享」，窗口显示有线地址和 PIN。
4. iPad 输入 Windows 的**有线地址**（不是 iPad 自己的 IP）。

USB 数据线通常延迟最低；Wi-Fi 和以太网协议、PIN、本地网络权限完全一致。

## 5. GitHub Actions 出包（无 Mac）

### 5.1 前置条件

- 仓库根目录是 `padscreen/`，即 `.github/workflows/build-ios.yml` 与 `clients/ios/` 同级。
- 只需要 GitHub 账号；不需要 Apple 开发者账号，也不需要 Mac。
- 工作流只做**未签名** IPA，签名留给 Sideloadly/AltStore。

### 5.2 操作步骤（文字版截图对应）

1. 把代码推到 GitHub（确认 `clients/ios/project.yml`、`clients/ios/PadScreen/**`、`.github/workflows/build-ios.yml` 都在仓库里）。
2. 打开仓库 → **Actions** 标签。
3. 左侧选择 **Build unsigned iOS IPA**。
4. 右侧点 **Run workflow** → 选择分支 → **Run workflow**。
5. 等待 job 变绿。首次需要 `brew install xcodegen`，通常 1–3 分钟。
6. 进入这次 run，页面底部 **Artifacts** → 下载 **PadScreen-unsigned-ipa**。
7. 解压下载的 zip，得到 `PadScreen-unsigned.ipa`。

打 tag 也可以触发：

```bash
git tag v1.0.0
git push origin v1.0.0
```

### 5.3 CI 具体做了什么

Preflight（构建前检查）：

```text
- 必需文件是否存在（project.yml / 6 个 Swift / Info.plist / 图标）
- plutil -lint Info.plist
- python3 解析 Assets.xcassets 下所有 Contents.json
- sips 检查 AppIcon-1024.png 必须为 1024×1024
- xcodebuild -version / xcrun --sdk iphoneos --show-sdk-version
- 如果仓库里出现 .xcodeproj 直接失败（它应由 XcodeGen 生成）
```

构建：

```bash
brew install xcodegen
cd clients/ios
xcodegen generate --spec project.yml
xcodebuild \
  -project PadScreen.xcodeproj \
  -scheme PadScreen \
  -configuration Release \
  -sdk iphoneos \
  -destination 'generic/platform=iOS' \
  -derivedDataPath build \
  CODE_SIGNING_ALLOWED=NO CODE_SIGNING_REQUIRED=NO CODE_SIGN_IDENTITY="" \
  CODE_SIGN_ENTITLEMENTS="" DEVELOPMENT_TEAM="" \
  PROVISIONING_PROFILE_SPECIFIER="" \
  ARCHS=arm64 ONLY_ACTIVE_ARCH=NO \
  build
```

打包：

```bash
mkdir -p Payload
cp -R build/Build/Products/Release-iphoneos/PadScreen.app Payload/PadScreen.app
zip -qry PadScreen-unsigned.ipa Payload
```

产物校验：`unzip -l`、`shasum -a 256`，然后上传 artifact。

### 5.4 构建失败怎么查

1. 先看 Preflight 哪一行 `::error::`；常见是图标不是 1024、JSON 写坏、Info.plist 语法错误。
2. 再看 **Build unsigned app** 的日志尾部；CI 会把 `clients/ios/build.log` 作为 `PadScreen-build-log` artifact 上传。
3. 如果是 `xcodegen: command not found`，说明 `brew install xcodegen` 失败，重跑即可。
4. 如果是签名相关，确认命令行的 `CODE_SIGNING_ALLOWED=NO` 没被 project.yml 覆盖。
5. 如果是 “Building for iOS, but the linked framework …”，通常是误加了第三方库；本项目无依赖。

## 6. 自签安装（无 Mac）

> 这里的数据线只用于 Sideloadly/AltStore 签名安装；PadScreen 的「有线模式」是 USB-C 以太网/USB 网络共享，不是数据线直连。

### 6.1 Sideloadly

1. Windows 安装 Sideloadly + iTunes（或 Apple Devices）。
2. 数据线连接 iPad，解锁并「信任此电脑」。
3. 把 `PadScreen-unsigned.ipa` 拖进 Sideloadly。
4. 输入 Apple ID；双重认证时输入验证码。
5. Start → 等待签名和安装完成。
6. iPad：设置 → 通用 → VPN 与设备管理 → 开发者 App → 信任。
7. 打开 PadScreen。

### 6.2 AltStore

1. Windows 安装 AltServer 和 iTunes/iCloud。
2. iPad 连接同一 Wi-Fi，AltServer 菜单 → Install AltStore → 选择设备。
3. iPad 信任 AltStore 证书。
4. 把 IPA 传到 iPad，AltStore → My Apps → + → 选择 IPA。
5. 保持 AltServer 运行；AltStore 会在后台续签。

### 6.3 7 天过期

免费 Apple ID 的开发证书有效期 7 天，到期后 App 无法启动：

- Sideloadly：重新连接电脑装一次；
- AltStore：My Apps → Refresh All（需要 AltServer 在同一局域网运行）。

免费账号还有「最多 3 个自签 App、每 7 天 10 个 App ID」的限制。付费开发者账号签名的有效期是 1 年。

## 7. 局域网权限与 ATS

Info.plist 关键项：

```xml
<key>NSLocalNetworkUsageDescription</key>
<string>PadScreen 需要访问本地网络……</string>
<key>NSAppTransportSecurity</key>
<dict>
  <key>NSAllowsArbitraryLoads</key><true/>
  <key>NSAllowsLocalNetworking</key><true/>
</dict>
```

- iOS 14+ 首次访问局域网会弹权限框，必须允许；拒绝后去 设置 → 隐私与安全性 → 本地网络 打开。
- 无线和有线模式都会触发同一个本地网络权限；有线模式下确认 iPad 设置 → 以太网 已获得与 Windows 有线网卡同网段的 IP。
- ATS 放开是因为使用 `ws://` 明文 WebSocket；不要把这个配置当成“可以上公网”的理由。
- 如果 iPad 开了 VPN/代理，局域网流量可能被劫持到代理，导致连接超时；测试时先关闭。

## 8. 本地验收清单

在没有 Mac 的 Windows 环境可以做：

- [ ] `python` 解析 `project.yml`（YAML 语法）。
- [ ] `python` 解析所有 `Contents.json`。
- [ ] Pillow 检查 `AppIcon-1024.png` 为 1024×1024、RGB。
- [ ] `plutil`（macOS）或 Python plistlib 校验 Info.plist。
- [ ] 运行 `python clients/ios/tools/validate_project.py`：YAML/JSON/Plist/PNG 尺寸/Swift 括号一次校验。
- [ ] 工作流 YAML 缩进/关键字检查。

有 Mac 时：

- [ ] `xcodegen generate` 成功，`xcodebuild -list` 能看到 `PadScreen` scheme。
- [ ] 真机跑起来，首次弹出本地网络权限。
- [ ] 无线（Wi-Fi）：连接 Windows，hello 后画面出现；stats 刷新 FPS/Mbps。
- [ ] 有线（USB-C 以太网/USB 网络共享）：iPad 设置出现以太网接口，输入 Windows 有线地址连接成功。
- [ ] 直接触控：点按、拖拽窗口、长按右键；确认长按后 Windows 左键没有卡住。
- [ ] 触控板：单指移动、轻点（光标不跳）、双指滚动、双指轻点。
- [ ] 锁定 Windows 端或断网（Wi-Fi / 以太网），确认 1/2/4/8/15 秒重连与遮罩。
- [ ] 返回连接页后不自动重连；再连一次成功。
- [ ] 横竖屏旋转后坐标仍然准确（尤其 letterbox）。
- [ ] 切后台再回来，自动重连。

## 9. 已知限制与风险

1. **长按右键的输入语义**：直接触控长按会先发 `down(left)`，触发后先发 `up(left)` 释放左键，再发 `click(right)`。这解决了 Windows 左键卡住，但在部分应用里 `down+up` 本身可能先产生一次左键点击，然后才弹右键菜单。这是 Windows 鼠标事件语义的限制；对右键精度要求高时可改用触控板模式的双指轻点。
2. **触控板点击的是真实光标**：触控板不再绘制本地虚拟光标，单指 `rmove` 移动 Windows 真实光标，轻点/双指轻点发送不带坐标的 `click`。如果 Windows 端对 `rmove` 有加速或边界策略，光标速度可能与手指不完全一致，可按需调整客户端发送比例。
3. **有线模式依赖 iPadOS 以太网接口**：USB-C 适配器兼容性、iPad 同时开 Wi-Fi 时的路由优先级、Windows 多网卡地址选择都可能导致连不上；按第 4.2 节检查，必要时临时关闭 Wi-Fi。
4. **系统边缘手势**：iPad 底部 Home Indicator 上滑、顶部通知中心等系统手势无法完全屏蔽；工具栏已尽量避开底部边缘。
5. **明文与 PIN**：`ws://` 不加密，PIN 只防误连；不要用于不可信网络。
6. **iOS 15 兼容**：`.persistentSystemOverlays` 只在 iOS 16+ 调用；其余 API 均为 iOS 15 可用。若后续改用 iOS 16+ 专属 API，必须加 `if #available`。
7. **内存**：只保留最新帧，解码慢时主动丢帧；但 2048 宽的 JPEG 解码峰值仍可能占用数十 MB，低内存设备建议降低服务端 `maxw`。

## 10. 与 Windows 端的联调建议

- 先 `curl http://<ip>:8765/health` 确认服务活着，再连 WebSocket；无线和有线的 `<ip>` 分别取 Windows 窗口当前显示的地址。
- 用 `curl -i http://<ip>:8765/ws?...` 观察 401/101，确认 PIN；当前 Windows 端在 PIN 错误时返回 HTTP `401`（响应体 `PIN incorrect`，并延迟约 600 ms），WebSocket 客户端表现为握手失败；客户端已对“首次握手被拒绝”给出 PIN/防火墙提示。
- 如果画面比例不对，检查 `hello` 的 `w/h` 是否与实际推流一致；客户端只按 `w/h` 计算 aspect-fit。
- 如果触摸无反应，确认 `client=ios` 参数、`hello` 是否收到、`videoSize` 是否非零。
- 如果输入方向相反，检查 Windows 端是否对坐标做了镜像/缩放；客户端发送的是左上角为 `(0,0)` 的归一化坐标。
- 有线联调时：Windows 用 `ipconfig` 查有线网卡地址，iPad 看 设置 → 以太网 的 IP；两者同网段后再连。Windows 窗口的「无线/有线」选择要和实际使用的链路一致。
