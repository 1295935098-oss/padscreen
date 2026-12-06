# PadScreen 客户端

PadScreen 的服务端（Windows）只负责三件事：**抓屏、编码、输入注入**。任何能建立 WebSocket、显示 JPEG、发送 JSON 的设备都可以作为客户端，因此协议里没有 iPad 专属字段。

## 平台矩阵

| 平台 | 当前状态 | 入口 | 说明 |
| --- | --- | --- | --- |
| iPadOS / iOS | ✅ 原生 + 网页 | `clients/ios/` / `/` | 原生 SwiftUI App，GitHub Actions 出未签名 IPA |
| Android | ✅ 原生 APK + 网页 | `clients/android/` / `/` | 原生 Kotlin 客户端，GitHub Actions 出 debug APK；支持 Wi‑Fi / USB‑C 以太网 |
| HarmonyOS | ✅ 网页；原生规划中 | `/` | 鸿蒙浏览器直接打开；原生 ArkTS 客户端按同一协议接入 |
| Windows / macOS / Linux 浏览器 | ✅ 网页 | `/` | 任意支持 WebSocket + Canvas 的现代浏览器 |
| 其他平板 / 手机 | ✅ 网页 | `/` | 只要能访问 Windows 的 8765 端口 |

> “网页”客户端由 Windows 端直接提供，不需要单独安装；原生客户端只是体验/性能更好。

## 目录约定

```text
clients/
├── ios/          # 当前原生 iOS/iPadOS 客户端（SwiftUI，XcodeGen）
├── android/      # 原生 Android：Kotlin + OkHttp WebSocket + Canvas
└── harmony/      # 预留：ArkTS + ArkUI + WebSocket
```

> 网页客户端不在本目录：它内嵌在 Windows 服务端 `src/PadScreen.Windows/web/index.html`，由 `http://<host>:8765/` 直接提供。

新增原生客户端时，不需要改 Windows 服务端；只要实现 `docs/platforms.md` 里的连接、帧解码、输入 JSON 三部分即可。

## 接口稳定性

- 协议版本：`proto = 1`。
- WebSocket 地址：`ws://<host>:8765/ws?pin=<4位>&client=<clientKind>&maxw=<可选>`。
- `clientKind` 建议值：`ios`、`android`、`harmony`、`web`、`desktop`、`unknown`。
- 服务端 `/api/info` 返回协议、传输、编码、能力、客户端列表和端点，新客户端应优先读取它，而不是硬编码能力。
- 帧格式：一条 WebSocket 二进制消息 = 一整张 JPEG（不拆分、不拼接）。
- 输入：JSON 文本消息；坐标是相对当前显示器的 `0..1`。
- 新增能力（键盘、音频、剪贴板等）时用 `features` 声明并预留 `caps` 上报（当前服务端忽略 `caps`），不改变既有消息含义。

详见：

- [`../docs/platforms.md`](../docs/platforms.md)
- [`../docs/protocol.md`](../docs/protocol.md)
- [`ios/README.md`](ios/README.md)
