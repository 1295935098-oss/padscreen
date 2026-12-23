# PadScreen for Android 1.0.16

PadScreen 的 Android 原生客户端（Kotlin + 经典 Android Views/XML，不使用 Jetpack Compose）。
Windows 端通过 WebSocket 推送 JPEG 帧，本客户端全屏显示画面，并把触摸/滚动换算成鼠标事件回传，
协议与网页客户端、iOS 客户端完全一致（见 [`../../docs/protocol.md`](../../docs/protocol.md)、
[`../../docs/platforms.md`](../../docs/platforms.md)）。

- 包名：`com.padscreen.android`
- 最低系统：Android 8.0（`minSdk 26`），`targetSdk 35`
- 依赖：OkHttp 4.12.0 + AndroidX appcompat / core / activity，Lifecycle、Kotlin 协程
- CI 出包：[`../../.github/workflows/build-android.yml`](../../.github/workflows/build-android.yml)（GitHub Actions 生成发布包，再由电脑离线签名）

## 语言与画质 · Language and quality

在连接页或投屏设置中点击当前语言，可选跟随系统、简体中文或 English。切换语言保留当前连接和未应用的设置。初次画质为 60，连接后以电脑实际下发的设置为准。

Tap the language button to follow your system or choose Simplified Chinese or English. To use a cable, turn on USB tethering and enter the PIN from the Windows app. USB debugging is optional for the separate ADB mode.

## 1. 功能

### 连接页（`MainActivity`）

- 推荐使用数据线连接 Windows v10，打开 PadScreen 的「USB 有线」。系统已开启「USB 网络共享」时，应用会自动匹配电脑。否则点「一键有线连接」，在系统设置里手动启用共享，再返回。首次输入 Windows 显示的 4 位 PIN 后连接。共享可能会让电脑使用移动数据。
- 部分机型的「默认 USB 配置」允许指定 USB 网络共享，手机解锁后重插线可省去手动开关。此项并非所有设备都有。应用不能更改系统默认 USB 模式，也不会在关机、锁屏或未打开应用时强制拉起界面。
- 发现仅在前台进行，范围限于已识别的 USB 共享网卡（rndis、usb、ncm 等，私有 IPv4，/24 到 /30）与本机回环。使用 Windows 的 /api/info，发现阶段不带 PIN。默认端口为 8765，自定义端口请同步填写。ADB 是可选的备用通道，设备提前调试授权且电脑已建立转发时才可用。USB 网络共享无需 USB 调试。
- 仅在可信设备间使用。服务认证是原有的明文 4 位 PIN，未提供加密或独立电脑身份凭证。勾选“记住有线 PIN”后会在本机私有偏好中保存 PIN，重插或重开时向相同有线模式发现的 PadScreen 自动发送。切换电脑前取消勾选可清除有线 PIN。ADB 和 USB 共享各自记忆，与手动连接分开。
- 如果系统没有共享开关、网卡名不在识别列表或自动查找失败，切到「Wi-Fi / 手动」，填写电脑对应网卡的 IPv4 地址、端口和 PIN。手动连接支持 IPv4、主机名及 IP:端口。Windows 的「有线」地址可能优先选中别的以太网卡，请以 ipconfig 中 USB 网卡为准。
- 已连接的有线会话断开时会在投屏页前台重新查找电脑。换 PIN 会停止重试。手动退出后不立即回连，重新插线或按按钮可以再连。

### 投屏页（`StreamActivity`）

- 全屏沉浸（隐藏状态栏/导航栏，支持挖孔屏）、纯黑背景、`FLAG_KEEP_SCREEN_ON` 保持常亮。
- 自定义 `StreamView`：`Canvas.drawBitmap` 按 aspect-fit 居中绘制，保留 letterbox 黑边；黑边区域不发坐标，只用于唤出工具栏。
- 顶部工具栏：断开返回、Windows 主机名 + 实际推流分辨率、实时 FPS / Mbps、设置入口；
  底部工具栏：直接触控 / 触控板切换与操作提示。工具栏 3 秒无操作自动淡出，触摸画面重新唤出。
- 断线自动重连：`1s → 2s → 4s → 8s → 15s` 退避，遮罩显示第几次重试、倒计时、原因，并提供「立即重连 / 返回连接页」。
- 退出时发送 `{"t":"release"}` 释放鼠标键、关闭连接；`onDestroy` 清理定时器、解码线程与弹窗。

### 触控语义（`StreamView`）

**直接触控**

- 按下：先发 `move` 再发 `down`（保证 Windows 光标先到手指位置再按下，可以直接拖拽窗口）。
- 拖动：节流发送 `move`；抬起：`up`。
- 长按 0.65 秒且未移动：先 `up` 释放左键，再在按下位置发右键 `click`，抬指时不再重复发 `up`。
- 双指：先释放左键，随后双指上下滑动发 `scroll`。

**触控板**

- 单指滑动：`rmove`（相对位移，按显示区域归一化，带 1.55 灵敏度）。
- 单指轻点：在当前 Windows 光标处 `click`（不带 `x/y`，避免光标跳到画面中心）。
- 双指上下滑动：`scroll`，手指向下拖 `dy < 0`（与网页/iOS 一致）。
- 双指轻点：右键 `click`（不带坐标）。

所有发送都走 OkHttp 的 `WebSocket.send`（非阻塞，主线程不等待网络）。

### 推流设置（`SettingsSheet`）

- 帧率 24 / 30 / 45 / 60 / 90 / 120，最大宽度 1280 / 1600 / 1920 / 2560，JPEG 画质 35–90 滑杆，模式镜像/扩展，显示器下拉（来自 `hello.monitors`）。
- 应用时按协议组合字段：
  - 扩展：`mode=extend`，优先带虚拟显示器；
  - 选中非主屏物理显示器：只带 `display`，不传 `mode`（服务端才会按 display 选屏）；
  - 其它：`mode=mirror` + `display`。
- 等待 `settings_ack`（6 秒超时提示）；成功以服务端返回值为准写回界面并保存到 `SharedPreferences`，失败/超时在弹窗内显示原因。
- 显示器列表为空时不会崩溃：显示「未获取到显示器列表，将保持 Windows 端当前输出」，其它参数仍可调整。

## 2. 源码结构

```text
clients/android/
├── settings.gradle / build.gradle / gradle.properties   # AGP 8.5.2 + Gradle 8.7，无 wrapper
├── app/build.gradle                                     # compileSdk 35 / minSdk 26 / JDK 17
├── app/src/main/
│   ├── AndroidManifest.xml                              # INTERNET / ACCESS_NETWORK_STATE / WAKE_LOCK
│   ├── java/com/padscreen/android/
│   │   ├── PadScreenApp.kt        # Application，持有应用级 StreamClient
│   │   ├── MainActivity.kt        # 连接页：校验、保存、自动连接、错误展示
│   │   ├── WiredLink.kt           # USB 网卡、地址范围、传输方式约束
│   │   ├── WiredDiscovery.kt      # 校验电脑端、回环转发与指定源地址套接字
│   │   ├── StreamActivity.kt      # 投屏页：全屏、工具栏、重连遮罩、设置入口
│   │   ├── StreamClient.kt        # WebSocket、hello/stats/settings、JPEG 解码、重连、输入 JSON
│   │   ├── StreamView.kt          # 自定义 View：aspect-fit 绘制 + 直接触控/触控板手势
│   │   ├── SettingsSheet.kt       # 推流设置底部弹窗
│   │   ├── Protocol.kt            # 协议模型与 JSON 解析（org.json）
│   │   ├── AddressParser.kt       # 地址/端口解析与校验
│   │   └── Prefs.kt               # SharedPreferences 持久化
│   └── res/
│       ├── layout/                # activity_connect / activity_stream / dialog_settings
│       ├── drawable/              # 背景、按钮、图标（vector）
│       ├── values/                # strings（中文）/ colors / themes / dimens
│       ├── color/                 # 分段按钮文字颜色状态
│       └── mipmap-*/              # 启动图标 PNG + mipmap-anydpi-v26 自适应图标
└── tools/make_icon.py             # 可选：用 Pillow 重新生成启动图标
```

`.gradle/`、`build/`、`*.apk`、`local.properties` 已由 `clients/android/.gitignore` 排除。

## 3. 本地构建（无需 Android Studio）

需要：

- JDK 17（`java -version` 显示 17）
- Gradle 8.7（本仓库**不提交** Gradle Wrapper jar；请安装系统 Gradle 8.7，或使用 SDKMAN）
- Android SDK：`platforms;android-35`、`build-tools;34.0.0`、`platform-tools`

环境变量（示例）：

```bash
export ANDROID_HOME="$HOME/Android/Sdk"
export PATH="$PATH:$ANDROID_HOME/platform-tools"
```

构建：

```bash
cd clients/android
gradle assembleDebug
```

产物：

```text
clients/android/app/build/outputs/apk/debug/app-debug.apk
```

安装到设备：

```bash
adb install -r clients/android/app/build/outputs/apk/debug/app-debug.apk
```

> 注意：Gradle 8.7 + AGP 8.5.2 官方测试到 `compileSdk 34`；本仓库按需求使用
> `compileSdk 35`，`gradle.properties` 里的 `android.suppressUnsupportedCompileSdk=35`
> 只关闭对应警告，不影响构建产物。若环境里 `build-tools 35.0.0` 缺失，AGP 会使用
> 34.0.0，二者都能编译 `compileSdk 35`。

## 4. GitHub Actions 出包

工作流：[`../../.github/workflows/build-android.yml`](../../.github/workflows/build-android.yml)

使用 workflow_dispatch 手动触发。环境为 Ubuntu 24.04、JDK 17、Android SDK 35、Gradle 8.7。

1. 留空 `signed_sha256` 运行连接测试和 `assembleRelease`。工作流校验包名、版本、对齐和调试标记后，将未签名 APK 存入本次运行的 `PadScreen-1.0.16-Android-unsigned` 构建产物，保留 7 天。勾选 `language_test` 可用临时测试密钥在模拟器中检查语言切换和连接。测试密钥只用于本次运行，发布包仍需离线签名。
2. 正式分发使用离线签名。请保管好自己的签名密钥，勿将密钥或口令提交到仓库。直接安装请用 [已签名的 1.0.15 APK](https://github.com/1295935098-oss/padscreen/releases/download/v1.0.16/PadScreen-1.0.15-Android.apk)。
3. 本次 1.0.16 的安卓发行附件仍是 1.0.15，不能用于 1.0.16 的签名构建核验。后续发布同版本签名 APK 后，在 `signed_sha256` 填入 [SHA256SUMS.txt](https://github.com/1295935098-oss/padscreen/releases/download/v1.0.16/SHA256SUMS.txt) 中 APK 对应的 64 位小写十六进制值。工作流对比当前分支与 `v1.0.16` 标签的安卓源码、文件哈希、包名和签名证书，再运行模拟器测试。勾选 `simulated_tether` 可改测模拟 USB 共享。这两种测试均不能替代真机数据线测试。

## 5. 协议实现对照

| 协议项 | 客户端实现 |
| --- | --- |
| `ws://HOST:8765/ws?pin=PIN&client=android&maxw=2048` | `StreamClient.buildUrl()` |
| `hello`（w/h/sw/sh/name/monitor/settings/monitors） | `ProtocolParser.parseHello()` |
| 二进制 JPEG 帧 | OkHttp `onMessage(ByteString)` → 后台解码，只保留最新帧 |
| `stats` | 顶部工具栏 FPS / Mbps |
| `settings` / `settings_ack` | `SettingsSheet` + `StreamClient.applySettings()` |
| `move` / `down` / `up` / `click` / `rmove` / `scroll` / `release` | `StreamClient.send*()` |
| 心跳 / 超时 | OkHttp `pingInterval(5s)`；12s 未收到 hello 视为连接失败；30s 无帧触发重连 |
| 重连退避 | 1/2/4/8/15 秒封顶，与 iOS 客户端一致 |

## 6. 常见问题

**PIN 不正确 / 连接被拒绝**
核对 Windows 窗口里显示的 4 位数字 PIN（每次启动可能变化）；确认连接的是 PadScreen 而不是同端口的其它服务。

**无法连接 / 超时**
确认 `http://<电脑IP>:8765/health` 能在本机浏览器打开；确认 Windows 防火墙放行 8765、设备与电脑在同一网段；
公共 Wi-Fi 的「AP 隔离/客户端隔离」、VPN/代理也会阻断局域网访问。

**画面有黑边，点黑边没反应**
这是 aspect-fit 的有意行为：黑边不发坐标，避免点到屏幕外；黑边可用于唤出工具栏。

**长按右键后 Windows 左键会卡住吗**
不会。长按触发时先发 `up` 释放左键再发右键，抬指时不再重复发 `up`。

**只插线为什么没有连接？**

只充电或文件传输不会建立共享网卡。请查看「USB 有线」页，确认已启用 USB 网络共享，电脑识别到新的网卡，且防火墙允许 PadScreen 从这条可信链路连接。Windows 的 USB 提示同时显示 iPad 代理和安卓有线连接说明。使用 USB 网络共享时，以安卓页面的“USB 共享”和实际画面为准。

**构建时提示 `gradle` 不存在**
本仓库不携带 wrapper jar，请安装 Gradle 8.7（例如 `sdk install gradle 8.7`），
或直接使用 GitHub Actions 工作流出包。

## 7. 安全说明

- 连接为局域网明文 `ws://`，PIN 只防误连，不防同网段抓包；不要暴露到公网。
- 主机地址与 PIN 以明文保存在 `SharedPreferences`，用于下次自动填充/自动连接。
- 客户端不采集、不上传任何画面或输入数据，除 Windows 主机外不连接任何服务器。
- 权限只申请 `INTERNET`、`ACCESS_NETWORK_STATE`、`WAKE_LOCK`；不申请相机、存储、定位等权限。
