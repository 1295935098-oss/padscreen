# 平台接入规范（Android / HarmonyOS / 其他）

PadScreen 的 Windows 服务端是**平台无关**的。本文件定义新客户端必须实现的接口，保证以后加 Android、HarmonyOS、桌面浏览器时不用改服务端协议。

## 1. 服务发现与鉴权

1. 用户在 Windows 窗口看到地址和 4 位 PIN。
2. 客户端连接：

```text
ws://<host>:8765/ws?pin=1234&client=android&maxw=2048
```

- `client`：`ios` / `android` / `harmony` / `web` / `desktop` / `unknown`，仅用于服务端日志和能力适配。
- `maxw`：期望的最大帧宽（v1 服务端忽略该参数，以 `hello.w` 为准）。
- PIN 错误：HTTP `401`；WebSocket 表现为握手失败。
- 明文 `ws://`，仅限可信局域网。

## 2. 服务端能力查询

```http
GET /api/info
```

返回示例：

```json
{
  "app": "PadScreen",
  "version": "1.0.0",
  "protocol": 1,
  "server": { "platform": "windows", "port": 8765 },
  "transport": "wireless",
  "transports": ["websocket", "usb"],
  "codec": "jpeg",
  "auth": "pin",
  "usb": { "ipadPort": 8765, "hostPort": 18765, "requires": "Apple Mobile Device Service" },
  "clients": ["web", "ios", "android", "harmony", "desktop"],
  "features": { "touch": true, "scroll": true, "keyboard": false, "audio": false, "clipboard": false },
  "endpoints": { "web": "/", "health": "/health", "info": "/api/info", "websocket": "/ws" }
}
```

`transport` 是当前 Windows 端的接入提示（`wireless` / `wired`），不影响客户端协议。

## 3. 握手

连接成功后，服务端先发一条文本 `hello`：

```json
{
  "t": "hello",
  "proto": 1,
  "codec": "jpeg",
  "w": 1920,
  "h": 1200,
  "sw": 2240,
  "sh": 1400,
  "fps": 30,
  "name": "DESKTOP",
  "platform": "windows",
  "transport": "wireless",
  "clientKind": "android",
  "features": { "touch": true, "scroll": true, "keyboard": false, "audio": false },
  "settings": { "fps": 30, "maxw": 1920, "quality": 72, "mode": "mirror" },
  "monitors": [
    { "name": "\\\\.\\DISPLAY1", "label": "主屏", "w": 2240, "h": 1400, "primary": true, "virtual": false }
  ],
  "monitor": "\\\\.\\DISPLAY1"
}
```

- `w/h`：实际推流尺寸；客户端应按此做 aspect-fit。
- `sw/sh`：被投屏显示器的原始尺寸。
- `proto`：协议版本，目前为 `1`。
- `codec`：`jpeg`；未来可增加 `h264` 等，届时用 `codec` 区分。
- `features`：能力标记；`hello` 目前包含 `touch/scroll/keyboard/audio`，`clipboard` 只在 `/api/info` 的 `features` 中声明（预留）。

客户端可以回一条可选的能力消息（`caps` 当前被服务端忽略，仅作兼容保留；未知字段不会报错）：

```json
{ "t": "caps", "client": "android", "proto": 1, "caps": ["touch", "scroll"], "input": "touch" }
```

也可以发一条客户端 `hello` 更新服务端记录的客户端类型（只记录并写日志，不改变推流）：

```json
{ "t": "hello", "client": "harmony", "proto": 1 }
```

旧版本服务端会忽略这些消息，不影响推流。

## 4. 视频帧

- 一条 WebSocket **二进制**消息 = 一整张 JPEG。
- 客户端只保留最新帧；解码慢时丢旧帧，避免延迟累积。
- 服务器每秒发一条 `stats` 文本：

```json
{ "t": "stats", "fps": 29.7, "mbps": 5.2, "clients": 1, "quality": 72, "ms": 4.1, "w": 1920, "h": 1080 }
```

## 4.1 推流设置

客户端可发送：

```json
{"t":"settings","fps":30,"maxw":1920,"quality":72,"mode":"mirror","display":"\\\\.\\DISPLAY1"}
```

- `fps`：24/30/45/60/90/120
- `maxw`：1280/1600/1920/2560（v1 只作为上限，服务端会 clamp）
- `quality`：35–90
- `mode`：`mirror` / `extend`
- `display`：`monitors[].name`；优先于 `mode`，为空时才用 `mode` 兜底

服务端返回：

```json
{"t":"settings_ack","ok":true,"fps":30,"maxw":1920,"quality":72}
```

失败：`{"t":"settings_ack","ok":false,"error":"未检测到虚拟显示器..."}`。设置变化时服务端还会向所有客户端广播 `{"t":"settings",...}`。

## 5. 输入事件

坐标均为相对当前显示器的 `0..1`，左上角 `(0,0)`。所有消息都是 JSON 文本。

```json
{"t":"move","x":0.42,"y":0.61}
{"t":"down","x":0.42,"y":0.61,"button":"left"}
{"t":"up","x":0.42,"y":0.61,"button":"left"}
{"t":"click","x":0.42,"y":0.61,"button":"right"}
{"t":"click","button":"left"}
{"t":"rmove","dx":0.004,"dy":-0.002}
{"t":"scroll","dx":0,"dy":3}
{"t":"release"}
```

- `click` 不带 `x/y`：在当前 Windows 光标处点击（触控板模式）。
- `rmove`：相对移动，服务端维护虚拟光标位置。
- `scroll`：`dy > 0` 向上滚动。
- `release`：释放所有按下的鼠标键，断线/切后台时建议发送。

## 6. 输入能力（预留）

| 能力 | 消息 | 状态 |
| --- | --- | --- |
| 触摸/鼠标 | `move/down/up/click/rmove/scroll` | ✅ v1 |
| 滚轮 | `scroll` | ✅ v1 |
| 键盘 | `{"t":"key","code":"Escape","mods":["ctrl"]}` | 预留，服务端暂不处理 |
| 音频 | 独立 WebSocket/媒体通道 | 预留 |
| 剪贴板 | `{"t":"clipboard","text":"..."}` | 预留 |

新增能力时必须：

1. 在 `/api/info` 的 `features` 里声明；
2. 保留旧消息字段的含义；
3. 不依赖客户端类型做破坏性分支。

## 6.1 USB 数据线直连通道

网络模式是 Windows 作为 WebSocket 服务端；USB 模式反过来：iPad 监听 TCP 8765，Windows 运行 `iproxy 18765 8765` 并连接本机 18765。

USB 帧格式（大端）：

```text
1 byte type (1 = JSON, 2 = JPEG) + 4 byte length + payload
```

- Windows 连接后先等 iPad 发 `{"t":"usb_ready","proto":1}`，再发与 WebSocket 相同的 `hello`。
- 之后 JPEG 帧用 type=2；输入/设置 JSON 用 type=1。
- iPad 不需要 PIN（物理线缆即认证）；Windows 需要 Apple Mobile Device Service 与 `iproxy`。
- 这条通道与网络协议共用 `hello`/`settings`/输入 JSON，客户端可复用解析逻辑。

## 7. 平台实现建议

### Android

- Kotlin + `OkHttp WebSocket` 或 `java.net.http.WebSocket`。
- JPEG：`BitmapFactory.decodeByteArray` + `ImageView`/`SurfaceView`；低延迟可用 `ImageDecoder`。
- 触摸：`MotionEvent`，按 aspect-fit 矩形换算到 `0..1`。
- 建议 `minSdk 26`；可复用 `clients/ios` 的状态机和手势语义。

### HarmonyOS

- ArkTS + `@ohos.net.webSocket`。
- 图片：`Image(PixelMap)` / `image.createImageSource` 解码 JPEG。
- 触摸：`onTouch`，按 `ImageFit.Contain` 的实际矩形换算。
- 保持与 `clients/ios` 相同的重连退避和丢帧策略。

### 网页

- 已内嵌在 Windows 服务端 `src/PadScreen.Windows/web/index.html`。
- 任何支持 `WebSocket` + `Canvas` + `createImageBitmap` 的浏览器都能用；Android/HarmonyOS 浏览器无需安装。

## 8. 兼容性约定

- 服务端不假设客户端是 iPad；`clientKind` 只用于日志/可选适配。
- 客户端必须忽略未知的 `t` 类型和未知字段。
- 服务端必须忽略未知的客户端消息。
- 新增字段只能追加，不能改变旧字段语义；破坏性变更提升 `proto`。
