# PadScreen v12 数据线低延迟模式

这版面向一台 Windows x64 电脑和一台 iPad 的 USB 直连。支持 AMD AMF 的显卡可在 GPU 上编码 H.264，iPad 优先通过 VideoToolbox 硬解，并使用 Metal 显示。有可靠区域信息时，程序会单独传输小范围变化。滚动窗口、切换程序或变化过大时自动发送完整视频帧。

## 开始使用

1. 右键 Windows 托盘里的旧版 PadScreen，点“退出”。直接关窗口会保留后台进程。把新版解压到单独的可写文件夹，保留全部 DLL 和 usb 子目录。运行 PadScreen.exe，确认窗口显示“v12 · 低延迟”。已能使用的虚拟屏驱动可以继续用。
2. 给 PadScreen-v12-unsigned.ipa 自签后安装到 iPad。版本 1.0.12，构建号 12，最低 iOS / iPadOS 15。符号包只用于排查崩溃。
3. 用支持数据传输的 USB 线连接，解锁 iPad，按需信任这台电脑并打开 PadScreen。确认电脑显示“USB 已连接”。如一直未连接，先确认 Windows 能通过 Apple 设备驱动识别这台 iPad。暂停其他浏览器或平板上的投屏连接。
4. 在投屏页面点齿轮。要使用独立副屏，选择“扩展”，选中标有“虚拟”的副屏。若没有副屏，在 Windows 添加虚拟屏后点“刷新”。要和电脑显示相同内容，选择“镜像”。
5. 在“USB 低延迟预设”点“填入”，再点“应用设置”。目标 60 FPS，画质 66。若所选虚拟副屏支持同刷新率的 2560×1600，预设会填写这个尺寸。其他情况下只把推流宽度上限调为 2560，保留原屏尺寸。选不同屏幕后请重新填入。
6. 核对“实际收到的画面”和 Windows 的“源屏”“推流”。源屏比 2560 窄时，调高上限不会增加原始像素。切换虚拟屏尺寸后，若 15 秒内没有画面确认，Windows 会尝试恢复原尺寸。主屏分辨率不会被这个预设更改。

## 核对工作模式

- iPad 顶部出现 H.264 和“显示 … FPS”时，可查看画面实际呈现的速率。请连续滚动文档观察。静止桌面只偶尔刷新，帧数会主动降低。
- “发送 … FPS”统计 Windows 发出的画面数。兼容路径使用 JPEG，适用旧客户端、同时连接多个客户端、网络投屏以及不满足硬编或硬解条件的设备。不同编码下的画质数值不能直接比较。Android 沿用现有协议。
- 如果出现画面异常，退出 Windows 托盘程序后，在解压目录的 PowerShell 运行 `.\PadScreen.exe --avc-only` 可关闭局部更新。运行 `.\PadScreen.exe --jpeg` 可强制兼容模式。正常双击启动即可恢复自动选择。这两个开关只在该次启动有效。
- 重新连接时会协商视频能力。硬件路径遇到故障会请求关键帧或回退。控制指针独立传输时，部分自定义鼠标图案会以标准箭头代替。

## 怎样实测两块屏的显示差

1. 选“镜像”。仅在电脑上打开一次附带的 latency.html。选择“局部变化”，再单独测“大范围滚动”。保留相同的屏幕、刷新率、画质及线材。
2. 用另一台设备以 240 FPS 或更高帧率拍摄两块屏。尽量把左右两处变色方块放在取景画面的同一高度。逐帧看同一次黑变白，数出两处第一次亮起相隔多少个相机帧。每种场景至少录 10 次。
3. 在页面填入原始拍摄帧率和各次帧差，查看中位数与 P95。240 FPS 下 1 个相机帧约 4.17 毫秒。60 Hz 下显示帧相隔约 16.67 毫秒，单张照片上的网页数字很难分辨个位数差值。两块屏的扫描时序、相机快门和取样位置都会影响结果。
4. 扩展屏的原生 2560×1600 性能要另测。把页面移入该屏，连续滚动 20 秒以上，再用页面展开“读取 v12 的 USB 日志”，选择 Windows 程序旁的 usbdiag.log。文件只在本机解析。页面按最新编码和尺寸汇总发送帧率，排除静止记录。使用 60 FPS 预设时，页面同时统计超过 25 毫秒的发送间隔。比较时请保持相似的画面内容和时长。

## 怎样看日志

- size 是推流尺寸，codec=AMF-H264 表示硬件编码，sentPatches 统计已发送的局部更新。freshFps 表示每秒新画面数，sentFps 是每秒发出画面数。displayFps 是 iPad 报告的显示帧率，约每 2 至 3 秒采样一次。sendP95 与 sendMax 反映两次写出间隔，单位毫秒。videoFallback 可帮助定位编码回退。
- H.264 下 iPad 每隔 6 个传输序号抽样回传一次收帧至 Metal 呈现的时长。Windows 匹配同一幅画面的桌面更新时间、发送时间和确认时间，估算采集至呈现的范围。rxMetalP50 是 iPad 收帧后至呈现的用时中位数。sourceMetalLo50 和 sourceMetalHi50 给出该段样本下界和上界各自的中位数。
- USB 收包确认在解码前发送。ackP95 只反映收包往返。日志无法测量两块面板真正发光的时刻。判断个位数延迟要看同拍结果。

## 从源代码复现

在对应分支手动运行 Build Windows App 和 iOS 的构建工作流。Windows 工作流使用 .NET 8、Visual Studio x64 C++ 编译器及固定版本的 AMD AMF 公共头文件，生成 PadScreen.Amf.dll。显卡驱动提供 AMF 运行库。仅执行 dotnet publish 会缺少该桥接库。GitHub 的 Windows 构建包含直连组件，虚拟显示驱动需另行准备。iOS 工作流检查工程、运行模拟器测试并导出未签名应用和调试符号。

本机有兼容 AMD 显卡时，可在仓库根目录运行以下命令复测。将同一版 Windows 构建中的 PadScreen.Amf.dll 放到测试输出目录，与 PadScreen.Tests.exe 同级。测试把桌面源替换为合成纹理，只在本机回环传输，未经过真实数据线或 iPad。

```powershell
python tests/prepare.py
dotnet build tests/PadScreen.Tests.csproj -c Release -p:Scenario=VideoTraffic -o tests/bin/bench
# 将同版 PadScreen.Amf.dll 放入 tests/bin/bench
.\tests\bin\bench\PadScreen.Tests.exe 60 jpeg scroll
.\tests\bin\bench\PadScreen.Tests.exe 60 scroll
.\tests\bin\bench\PadScreen.Tests.exe 60 patch
```

三组分别测 JPEG 滚动、H.264 滚动及局部变化。测试预热 2 秒，记录帧率、长间隔、编码耗时、合成帧时间戳到本机收齐数据的耗时及视频负载。单独运行 node tests/LatencyPageTests.cjs 可验证离线页换算与日志解析。
