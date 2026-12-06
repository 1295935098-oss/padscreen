# 大品牌无线副屏的交互逻辑与 PadScreen 对照

参考产品：Apple Sidecar、Duet Display、spacedesk、Parsec。

## 它们共同的做法

1. **设备发现**
   - Sidecar：同一 Apple ID + 同一 Wi-Fi/蓝牙，iPad 直接出现在 Mac 的“显示器/AirPlay”菜单，不需要手动填 IP。
   - Duet：本地网络发现 + 最近设备列表。
   - spacedesk：UDP 广播探测 + 手动 IP 兜底（[说明](https://blog.csdn.net/weixin_42504649/article/details/154275255)）。
2. **一次配对，之后自动重连**
   - Sidecar 支持“连接时自动连接”，睡眠/断线后恢复上次会话。
   - Duet 记录最近设备，重连比首次连接快。
3. **USB / Wi-Fi 自动选路**
   - Sidecar：插线自动走有线并同时充电，拔线回无线。
   - Duet：USB 优先保证稳定/低延迟，Air 模式走无线。
4. **默认参数保守**
   - Duet 首次无线默认 60 FPS，再根据网络自适应。
   - spacedesk 建议 5 GHz、独立 SSID；默认不追求极限分辨率。
5. **状态可见**
   - 显示当前延迟/帧率/连接方式（USB/Wi-Fi），断线给出明确原因和“重试”。
6. **画质/性能模式**
   - 流畅/均衡/高清几档，而不是让用户面对十几个互相影响的参数。

## PadScreen 已对齐的部分

- **设备记忆**：Windows 保存 PIN/显示器；iPad/Android 保存上次地址 + PIN，连接页打开后自动重连（USB 优先，USB 未就绪再走 Wi-Fi）。
- **USB 优先**：USB 一旦建立，iPad 主动关闭 Wi-Fi WebSocket，避免双通道抢流。
- **断线恢复**：USB 3 秒宽限期、10 秒停滞重启；Windows USB 自动重启 iproxy；Wi-Fi 指数退避重连。
- **默认保守**：默认 1600px / 30 FPS / 画质 72；提供 24/30/45/60/90/120 档。
- **状态可见**：Windows 顶部显示当前通道（USB/网络）、帧率、分辨率、画质；iPad 顶部显示 USB 数据线 / Wi‑Fi。
- **参数同步**：网页/iPad/Android/Windows 使用同一套 settings 广播与 ack，模式/显示器不会再各说各话。

## 不经过路由器的直连（当前实现与限制）

- Windows 端新增「热点直连」按钮：尝试 `netsh wlan hostednetwork` 开一个
  `PadScreen-Hotspot / 12345678`，iPad 直连电脑热点后用窗口地址 + PIN 连接，
  完全不经过路由器，局内延迟通常比过路由器低 5–20ms。
- Windows 11 不少网卡已移除 hostednetwork 支持；失败时按钮会提示改用
  「设置 → 网络和 Internet → 移动热点」，效果相同（手机热点也可以，效果不如电脑热点）。
- 真 Wi-Fi Direct（P2P GO/客户端自动配对、免密码）需要驱动级/系统 API 支持，
  不同网卡行为差异大，暂不作为主方案；hostednetwork/移动热点是通用兜底。

## 有线连接的实际码率

- Windows→iPad 的 USB 直连现在会按 1 秒窗口统计真实发送字节，`stats.mbps` 是实际码率，
  Windows 窗口与 iPad 顶部都会显示；不再是固定 0。

## 压缩与延迟（JPEG → H.264/HEVC 路线）

- 当前是 JPEG 4:2:0（质量默认 60）：单帧编码约 3–4ms，但码率约为 H.264 的 3–5 倍；
  120 FPS 下 1600×1000 约 90–100Mbps，对 USB 尚可、对 Wi-Fi 偏重。
- 低延迟路线：Windows 用 Media Foundation 硬件 H.264（NVENC/AMF/QSV，关 B 帧、低延迟档），
  iPad/Android 用 VideoToolbox/MediaCodec 硬解；相同画质码率降到 20–40Mbps，
  且解码是硬件路径，整体延迟更低。这是下一步“更高效压缩”的落点。
- 在 H.264 落地前，先用「默认画质 60 + 按帧耗时降质 + 真实码率显示」控住带宽和延迟。

## 仍值得补的（按收益排序）

1. **局域网自动发现**：Windows UDP 广播响应 + 客户端设备列表，免手填 IP；需要防火墙放行 UDP。
2. **一次性配对 token**：首次 PIN 后签发设备 token，后续免 PIN；比“永远用同一个 4 位 PIN”更接近品牌体验。
3. **自适应码率**：按 RTT/丢帧/带宽在 30–120 FPS、画质 35–90 之间自动调，而不是只降画质。
4. **硬件 H.264/HEVC**：Windows NVENC/AMF/QSV + iPad VideoToolbox，带宽可降 3–5 倍，延迟比 JPEG 更低；这是 120 FPS 真正实用的关键。
5. **脏矩形/瓦片差分**：只传变化区域，静态桌面几乎零带宽。
6. **客户端光标**：PC 只传坐标，iPad/网页本地画指针，省掉服务端 3–7ms/帧的光标绘制。

## 关于“电脑显示 iPad + 反向控制”

- **iPad 控电脑**：已完整实现（触摸/触控板/滚动/右键，USB 或 Wi-Fi）。
- **电脑显示 iPad 屏幕**：iOS 可以用 ReplayKit 的 Broadcast Upload Extension 采集整屏，但需要用户从控制中心手动开始广播，且要单独的扩展 target；可以做成“只读反向投屏”。
- **电脑控制 iPad 任意 App**：iOS 沙盒不允许第三方 App 注入系统级触摸事件，普通签名/App Store 都无法实现；越狱或企业私有 API 才可能，不能作为产品方案。
- **可行的替代**：
  - iPad → PC 只读投屏（ReplayKit 广播扩展）；
  - PC 通过蓝牙 HID 作为 iPad 的键盘/鼠标（系统级可用，但不是 App 内自动配对）；
  - Android 反向控制用 ADB/scrcpy，PC 可显示并控制安卓，但 iPad 不适用。
