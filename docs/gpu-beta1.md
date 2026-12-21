# PadScreen 1.0.16 Beta 1 显卡兼容性测试

**这是测试版，可能出现黑屏、卡顿、花屏或断连。** 需要稳定使用时，请选择 [1.0.15](https://github.com/1295935098-oss/padscreen/releases/tag/v1.0.15)。退出托盘里的旧实例后再运行另一版，建议用独立目录解压免安装包进行对比。

## 适用范围

此项改动用于一台支持 H.264 的 iPad 通过 USB 直连 Windows。安卓、浏览器、无线连接及多设备连接继续使用原有图像传输方式。使用驱动提供的硬件编码能力，实际可用性取决于显卡型号、驱动、系统媒体组件和显示器连接方式。

| 所选屏幕的采集显卡 | 编码路径 | 诊断日志中的编码器 |
| --- | --- | --- |
| AMD 核显及独立显卡 | 优先 AMF，初始化失败时尝试同一显卡的 Media Foundation 硬件编码器 | AMF-H264 或 AMD-MF-H264 |
| Intel 核显及独立显卡 | 尝试同一显卡的 Media Foundation 硬件编码器 | Intel-MF-H264 |
| NVIDIA 独立显卡 | 尝试同一显卡的 Media Foundation 硬件编码器 | NVIDIA-MF-H264 |

双显卡电脑按所选屏幕所属的 DXGI 适配器工作。新路径使用该适配器的标识查找编码器，不会为启用独显而传输另一块屏幕。缩放后的画面可直接交给编码器，省去一次完整的 GPU 纹理复制。新路径在 GPU 上将 BGRA 转为 NV12，并请求低延迟、无 B 帧编码。驱动拒绝初始化、未及时返回画面或关键帧格式不兼容时，会回到 JPEG。识别到显卡厂商并不能保证驱动支持当前配置。

## 试用与排查

1. 同时更新 Windows 端和 iPad 端。解锁 iPad，插入数据线，在系统弹窗点「信任」后让 PadScreen 保持在前台。若未自动连接，点「USB 数据线直连」，确认 Apple Devices 可以识别这台 iPad。
2. 先试 60 FPS、画质 60。若出现异常，请在托盘中退出，再从程序目录运行 `PadScreen.exe --jpeg`。如需对比局部刷新，可单独试 `PadScreen.exe --avc-only`。
3. 在程序可写的目录里查看 `usbdiag.log` 的 `codec`、`videoFallback`、`size`、`encodeAvg`、`sentFps` 和 `displayFps`。在[论坛](https://padscreen.chxstudio.com/feedback/)反馈时可填写显卡型号、驱动版本、屏幕模式和复现步骤。请勿上传 PIN、个人文件或包含隐私的截图。

## 已做的检查

本轮用 AMD Radeon 核显和合成画面分别检查了 AMF 与 Media Foundation 的 H.264 输出、颜色以及重连用的独立关键帧。尚未在 AMD 独显、Intel 核显或独显、NVIDIA 独显上实测。iPad 信任流程用模拟器模拟监听中断和恢复，仍需真机数据线复测。未测得端到端延迟。

## 编译

使用仓库的 Build Windows App 工作流。Media Foundation 模块只使用 Windows SDK。编译命令与链接库见 [build-windows.yml](../.github/workflows/build-windows.yml)。单独分发此模块时将 `PadScreen.Mf.dll` 放在主程序同一目录。参考微软的 [MFTEnum2](https://learn.microsoft.com/en-us/windows/win32/api/mfapi/nf-mfapi-mftenum2) 和[异步编码器事件处理](https://learn.microsoft.com/en-us/windows/win32/medfound/asynchronous-mfts)文档。
