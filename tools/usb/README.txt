iproxy.exe / usbmuxd.dll 来自 libimobiledevice / libusbmuxd for Windows：
https://github.com/libimobiledevice-win32/libimobiledevice-vs
https://github.com/libimobiledevice/libusbmuxd

用途：PadScreen 的 USB 数据线直连模式。Windows 端运行：
  iproxy 18765 8765
把本机 18765 通过 Apple Mobile Device Service（iTunes/Apple Devices 自带）转发到 iPad 应用的 8765 TCP 端口。

这些二进制按 LGPL-2.1 分发；源码与许可见上述项目。PadScreen 只调用命令行，不修改二进制。
需要 Windows 上已安装 Apple Mobile Device Service（安装 iTunes 或 Apple Devices 后存在）。
