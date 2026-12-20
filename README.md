# PadScreen · Windows 副屏

用 iPad、安卓平板或手机扩展 Windows 桌面。可以把文档、聊天窗口拖到另一块屏幕，也可以镜像主屏，用触摸操作电脑。

**[PadScreen for Windows 官网](https://padscreen-windows.6cba6949.nip.io/)**　·　[分平台下载](https://padscreen-windows.6cba6949.nip.io/#downloads)　·　[安装与连接指南](https://padscreen-windows.6cba6949.nip.io/guides/install/)　·　[问题反馈](https://padscreen-windows.6cba6949.nip.io/#feedback)

**[下载三端合集　ZIP](https://github.com/1295935098-oss/padscreen/releases/download/v1.0.15/PadScreen-1.0.15-All.zip)**　·　[正式版 1.0.15](https://github.com/1295935098-oss/padscreen/releases/tag/v1.0.15)　·　[所有版本](https://github.com/1295935098-oss/padscreen/releases)　·　[SHA-256 校验值](https://github.com/1295935098-oss/padscreen/releases/download/v1.0.15/SHA256SUMS.txt)

## 下载

电脑端必装。下载合集后完整解压，移动端只需选择自己的设备。也可以分开下载。

| 设备 | 下载 | 使用条件 |
| --- | --- | --- |
| Windows x64 | [1.0.15 · ZIP](https://github.com/1295935098-oss/padscreen/releases/download/v1.0.15/PadScreen-1.0.15-Windows-x64.zip) | 完整解压，运行 `PadScreen.exe`，保留 DLL 和子文件夹 |
| iPad / iPhone | [1.0.15 · 未签名 IPA](https://github.com/1295935098-oss/padscreen/releases/download/v1.0.15/PadScreen-1.0.15-iPad-unsigned.ipa) | iPadOS / iOS 15 及以上，**必须自行签名安装** |
| Android | [1.0.15 · 已签名 APK](https://github.com/1295935098-oss/padscreen/releases/download/v1.0.15/PadScreen-1.0.15-Android.apk) | Android 8.0 及以上，有线连接**需要 USB 网络共享，无需 USB 调试** |
| 浏览器 | 直接打开电脑端显示的地址 | 设备与电脑在同一可信局域网，无需安装客户端 |

安卓正式包沿用上版签名。若旧调试版提示签名冲突，请先记好连接设置，卸载旧版再安装。iPad 包不含签名证书。

## 切换语言 · Language

首次启动跟随系统。每台设备都可以单独切换「跟随系统」「简体中文」或「English」。选择会保存在本机，浏览器按当前网址保存。切换语言不会替你应用尚未确认的投屏设置。

| 客户端 | 切换位置 | Where to switch |
| --- | --- | --- |
| Windows | 主窗口顶部「语言 / Language」 | Use the language menu in the header. |
| iPad / iPhone | 连接页或投屏设置的地球图标 | Tap the globe on the connection screen or in stream settings. |
| Android | 连接页或投屏设置中的语言按钮 | Tap the current language on the connection screen or in stream settings. |
| 浏览器 / Web | 连接页或投屏设置。更新电脑端后重新加载网页 | Update the Windows app, reload the page and use the language menu on the connection screen or in settings. |

**English quick start** — Extract the entire Windows x64 package. Exit any older copy from the system tray and run `PadScreen.exe`. Use a trusted local network and keep your PIN private. Open the URL shown on the PC in a browser, or use one of the native apps. [The iPad IPA](https://github.com/1295935098-oss/padscreen/releases/download/v1.0.15/PadScreen-1.0.15-iPad-unsigned.ipa) requires signing before installation. For direct iPad USB, unlock the device and trust the PC. [The Android APK](https://github.com/1295935098-oss/padscreen/releases/download/v1.0.15/PadScreen-1.0.15-Android.apk) is signed. For a wired connection, enable USB tethering. USB debugging is unnecessary. The iPad low-latency USB preset now uses 60 FPS and quality 60. Choose **Use**, then **Apply settings**.

## 三步连接

1. **启动电脑端。** 先从系统托盘退出旧版，把新版本解压到独立的可写文件夹。运行 `PadScreen.exe` 并确认管理员权限。确认服务已启动，准备好窗口中的 4 位 PIN。
2. **选择一种连接方式。** 有线连接请使用能传输数据的 USB 线。
   - **iPad 直连**　[自签安装](clients/ios/README.md)后，插线、解锁、信任电脑，打开 PadScreen。若未自动连接，选择「USB 数据线直连」。电脑需要 Apple Devices 或 iTunes 提供的 Apple Mobile Device Service。此模式无需网络共享。
   - **安卓有线**　安装 APK，插线后在系统设置打开「USB 网络共享」。打开 PadScreen 的「USB 有线」，输入 PIN，点「一键有线连接」。只在自己的电脑上勾选记住 PIN。部分机型每次插线后需重新开启共享，电脑也可能使用手机流量。有线共享无需安装 ADB。
   - **Wi-Fi / 浏览器**　连接同一个可信网络。用客户端输入电脑地址、端口和 PIN，或直接在浏览器中打开电脑上显示的网址。默认端口为 `8765`。没有 USB 共享开关的安卓设备也可用此方法。
3. **选择画面。** 「镜像」显示主屏内容。「扩展」可选择已有副屏。需要独立的虚拟副屏时，在 Windows 点「安装虚拟显示器」，确认第三方驱动安装后点「添加虚拟屏」，刷新并选中新屏。再从 Windows「显示设置」调整屏幕相对位置。[扩展模式说明](docs/virtual-display.md)

## 画质与延迟

- 在 60 Hz 设备上，建议先试 **60 FPS、画质 60**。iPad 的「USB 低延迟预设」点「填入」后还需点「应用设置」。支持 AMD AMF 的电脑与单台兼容的 iPad 可使用 USB H.264 硬件编码，其他模式可使用 JPEG。
- **选了 2560，为什么还显示 1920？** 推流宽度是上限。先检查 Windows 所选源屏的实际分辨率，再核对 iPad 显示的「实际收到的画面」。如果虚拟屏驱动拒绝切换，先在 Windows「显示设置」里选择该副屏支持的分辨率。镜像模式不会把 1920 宽的主屏变成 2560。
- Windows 发送帧数与平板实际显示帧数可能不同。静止桌面会减少重复发送。120 FPS 需要源屏、接收屏和整条传输链路都能跟上。帧率和延迟取决于画面、硬件、驱动和连接状态。[iPad 低延迟设置与诊断](docs/usb-v15.md)

<details>
<summary>界面预览与常见问题</summary>

[Windows 端示意](docs/images/windows-app.png) · [浏览器连接](docs/images/web-connect.png) · [浏览器设置](docs/images/web-settings.png)

**局域网连不上**　用移动设备的浏览器访问 `http://电脑IP:8765/health`。若无法访问，检查电脑地址、端口、路由器客户端隔离和专用网络防火墙规则。

**能看不能操作**　检查 Windows 端是否已允许触摸或鼠标输入。直接触控和触控板模式可以切换。当前版本不传输音频，也不提供剪贴板同步。

**安卓插线后仍未连接**　确认系统 USB 网络共享处于开启状态。自动发现失败时，在「Wi-Fi / 手动」填入电脑 USB 网络适配器的 IPv4 地址、端口和 PIN。[安卓连接说明](clients/android/README.md)

</details>

> 请仅在可信电脑和网络中使用。局域网通过明文 HTTP / WebSocket 传输，PIN 和带 PIN 的链接请勿分享。仅向可信专用网络放行所需端口，勿将服务映射至公网。

## 从源码构建

[GitHub Actions](https://github.com/1295935098-oss/padscreen/actions) 的三条工作流均需手动选择 **Run workflow**。日常推送和打标签不会覆盖正式版。构建文件保存在对应运行的 Artifacts 中，正式发布由维护者核对并单独上传。

| 平台 | 工作流 | 源码和产物 |
| --- | --- | --- |
| Windows | [Build Windows App](.github/workflows/build-windows.yml) | [.NET 8 / C++](src)，编译 AMF 桥接库并运行显示、语言切换、协议和计时页测试，生成自包含的 x64 程序 |
| iPad | [Build unsigned iOS IPA](.github/workflows/build-ios.yml) | [Swift / XcodeGen](clients/ios)，运行模拟器测试，生成未签名 IPA 和配套符号文件 |
| Android | [Build Android APK](.github/workflows/build-android.yml) | [Kotlin / JDK 17 / Gradle 8.7](clients/android)，留空 `signed_sha256` 运行单元测试并构建待离线签名的 Release APK |

可用 `python tests/LanguageResources.py` 核对移动端语言资源。装有 Edge 和 `playwright-core` 的电脑还可用 `node tests/WebLanguageTests.cjs` 测试浏览器切换、草稿保留和连接状态。测试使用模拟的电脑端，无需运行投屏服务。

要复现本次版本，请使用 [v1.0.15 源码](https://github.com/1295935098-oss/padscreen/tree/v1.0.15)。Windows 本地构建可用 `scripts/build-windows.ps1`，需要 .NET 8 SDK。要包含 AMD 硬件编码，请按工作流先编译 `PadScreen.Amf.dll`，在仓库根目录放入该 DLL 和配套的 `AMD-AMF-LICENSE.txt`，或直接使用上述 Windows 工作流。

[通信协议](docs/protocol.md) · [第三方组件及源码](docs/third-party.md) · [项目许可 MIT](LICENSE)

PadScreen 是独立开发的 Windows 副屏项目，与其他同名产品及 Apple、Google、Microsoft、AMD、Parsec 无隶属关系。第三方组件保留各自许可。
