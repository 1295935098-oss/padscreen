# PadScreen for Android

PadScreen 的 Android 原生客户端（Kotlin + 经典 Android Views/XML，不使用 Jetpack Compose）。
Windows 端通过 WebSocket 推送 JPEG 帧，本客户端全屏显示画面，并把触摸/滚动换算成鼠标事件回传，
协议与网页客户端、iOS 客户端完全一致（见 [`../../docs/protocol.md`](../../docs/protocol.md)、
[`../../docs/platforms.md`](../../docs/platforms.md)）。

- 包名：`com.padscreen.android`
- 最低系统：Android 8.0（`minSdk 26`），`targetSdk 35`
- 依赖：OkHttp 4.12.0 + AndroidX appcompat / core / activity，无其它第三方库
- CI 出包：[`../../.github/workflows/build-android.yml`](../../.github/workflows/build-android.yml)（GitHub Actions 生成 debug APK）

## 1. 功能

### 连接页（`MainActivity`）

- 填写 Windows 主机地址（支持 `192.168.1.8`、`192.168.1.8:8765`、`http://…`、`ws://…/ws?pin=…` 等写法）、端口（默认 `8765`）和 4 位数字 PIN。
- 地址/PIN 保存在 `SharedPreferences`；**下次启动有保存值时自动尝试连接一次**，失败则停留在本页显示中文原因。
- 校验地址与 PIN 格式；连接中禁用按钮并显示进度；PIN 错误、端口未放行、防火墙、超时等都有明确提示。
- 网络接入方式写明为 Wi-Fi / USB-C 以太网 / 手机 USB 网络共享；**不支持 iOS 那种 USB 数据线直连**（那是 iOS 端 + `iproxy` 的独立 TCP 通道，Android 没有这条链路）。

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

- 触发：`workflow_dispatch` 手动运行；push 且改动包含 `clients/android/**` 或本工作流文件。
- Runner：`ubuntu-latest`（已带 Android SDK），用 `actions/setup-java@v4` 安装 Temurin JDK 17，
  `android-actions/setup-android@v3` + `sdkmanager` 安装 `platforms;android-35` 等，
  `gradle/actions/setup-gradle@v4` 安装 Gradle 8.7，然后执行 `gradle assembleDebug`。
- 产物：artifact **`PadScreen-android-debug-apk`**，解压后文件名 **`PadScreen-android-debug.apk`**
  （工作流会把 `app-debug.apk` 复制成这个名字并打印 SHA-256）。
- 失败时会额外上传 `PadScreen-android-build-log`（含 `build.log`）。

下载 artifact 解压后得到 `PadScreen-android-debug.apk`，用 `adb install` 或文件管理器安装即可
（debug 包可直接安装，无需签名配置）。

## 5. 协议实现对照

| 协议项 | 客户端实现 |
| --- | --- |
| `ws://HOST:8765/ws?pin=PIN&client=android&maxw=2048` | `StreamClient.buildUrl()` |
| `hello`（w/h/sw/sh/name/monitor/settings/monitors） | `ProtocolParser.parseHello()` |
| 二进制 JPEG 帧 | OkHttp `onMessage(ByteString)` → 后台解码，只保留最新帧 |
| `stats` | 顶部工具栏 FPS / Mbps |
| `settings` / `settings_ack` | `SettingsSheet` + `StreamClient.applySettings()` |
| `move` / `down` / `up` / `click` / `rmove` / `scroll` / `release` | `StreamClient.send*()` |
| 心跳 / 超时 | OkHttp `pingInterval(10s)`；12s 未收到 hello 视为连接失败；30s 无帧触发重连 |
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

**Android 能用 USB 数据线直连吗**
不能。Android 客户端使用网络（Wi-Fi、USB-C 以太网、手机 USB 网络共享）访问 Windows 的 8765 端口；
USB 数据线直连是 iOS 客户端 + `iproxy` 的独立通道，不在 Android 支持范围内。

**构建时提示 `gradle` 不存在**
本仓库不携带 wrapper jar，请安装 Gradle 8.7（例如 `sdk install gradle 8.7`），
或直接使用 GitHub Actions 工作流出包。

## 7. 安全说明

- 连接为局域网明文 `ws://`，PIN 只防误连，不防同网段抓包；不要暴露到公网。
- 主机地址与 PIN 以明文保存在 `SharedPreferences`，用于下次自动填充/自动连接。
- 客户端不采集、不上传任何画面或输入数据，除 Windows 主机外不连接任何服务器。
- 权限只申请 `INTERNET`、`ACCESS_NETWORK_STATE`、`WAKE_LOCK`；不申请相机、存储、定位等权限。
