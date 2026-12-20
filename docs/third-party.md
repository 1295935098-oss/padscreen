# 第三方组件与源码

PadScreen 自有代码采用 [MIT 许可](../LICENSE)。下列工具、驱动和运行库由各上游项目提供，保留其各自的版权及许可。

## Windows

- .NET 8 自包含运行时来自 [dotnet/runtime](https://github.com/dotnet/runtime) 和 [Windows Desktop](https://github.com/dotnet/windowsdesktop)。图形接口使用 [SharpDX 4.2.0](https://github.com/sharpdx/SharpDX/tree/v4.2.0)。正式版 ZIP 的 `licenses` 目录附有许可与第三方声明。
- [libjpeg-turbo 3.2.1](https://github.com/libjpeg-turbo/libjpeg-turbo/releases/tag/3.2.1) 用于 JPEG 编码。见 [TurboJPEG 许可](../runtime/TurboJPEG-LICENSE.txt) 和 [相关声明](../runtime/THIRD-PARTY-NOTICES.md)。
- AMD 编码桥接库使用 [AMF 公开头文件](https://github.com/GPUOpen-LibrariesAndSDKs/AMF/tree/57ee0cfb0e1a08d9041f77435653794c1b012be0)。AMD 显卡驱动需要在电脑上另行安装。
- [ParsecVDisplay v0.45.1](https://github.com/nomi-san/parsec-vdd/releases/tag/v0.45.1) 用于按需安装虚拟显示器。原文件 `ParsecVDisplay-v0.45-setup.exe` 重命名后放入 `vdd`，SHA-256 为 `4f317796e092ffa5420f6f1341242f085e8a7bf57a67878192e5fcd89816b759`。上游工具的 [MIT 许可](https://github.com/nomi-san/parsec-vdd/blob/v0.45.1/LICENSE) 与底层驱动的使用条款分别适用。

## iPad USB 工具

PadScreen 通过命令行调用 `iproxy`。六个二进制文件均与 [iMobileDevice-net v1.3.17](https://github.com/libimobiledevice-win32/imobiledevice-net/releases/tag/v1.3.17) 的 `libimobiledevice.1.2.1-r1122-win-x64.zip` 中的同名文件一致。上游压缩包 SHA-256 为 `d7cb57a71270848c35c3f01006701535aadf6dfb52325863ea368c94a34a2cab`。

| 组件 | 上游代码和说明 |
| --- | --- |
| iproxy | [工具源码及 GPL-2.0-or-later 声明](https://github.com/libimobiledevice-win32/libusbmuxd/blob/ac86b23f57879b8b702f3712ba66729008d059a3/tools/iproxy.c) |
| usbmuxd.dll、plist.dll | [libusbmuxd](https://github.com/libimobiledevice-win32/libusbmuxd/tree/ac86b23f57879b8b702f3712ba66729008d059a3)、[libplist](https://github.com/libimobiledevice-win32/libplist/tree/ebf2fdb938c755026668c8418da290e6870c1987)，详见各项目中的 LGPL 声明 |
| getopt.dll | [getopt 0.1](https://github.com/libimobiledevice-win32/getopt/tree/0.1) |
| Windows 构建与支持文件 | [Visual Studio 工程](https://github.com/libimobiledevice-win32/libimobiledevice-vs/tree/d4016fabcf9be2c45255da7a7bda6a87a47df998)、[iMobileDevice-net](https://github.com/libimobiledevice-win32/imobiledevice-net/tree/v1.3.17) 和 Microsoft Visual C++ 运行库 |

正式版 ZIP 的 `licenses/USB-sources` 目录提供上述 USB 库、工具及构建工程的上游源码快照。Apple 设备驱动由用户通过 Apple Devices 或 iTunes 另行安装。

## Android

安卓应用使用 [AndroidX](https://github.com/androidx/androidx)、[Kotlin](https://github.com/JetBrains/kotlin)、[kotlinx.coroutines](https://github.com/Kotlin/kotlinx.coroutines)、[OkHttp](https://github.com/square/okhttp) 和 [Okio](https://github.com/square/okio)。具体版本见 [Gradle 配置](../clients/android/app/build.gradle)。参见 [Apache License 2.0](https://www.apache.org/licenses/LICENSE-2.0) 及各项目随附的声明。

USB 网络共享和 Wi-Fi 均不依赖 ADB。正式版压缩包不附带 Android SDK Platform-Tools。需要使用可选的 ADB 调试通道时，可从 [Android 开发者网站](https://developer.android.com/tools/releases/platform-tools) 自行获取。
