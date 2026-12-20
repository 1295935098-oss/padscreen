# PadScreen 局域网协议 v1

PadScreen 的 Windows 服务端不绑定客户端类型；iPadOS、Android、HarmonyOS、桌面浏览器都使用同一套 HTTP + WebSocket + JSON 协议。所有坐标都是相对当前被投屏显示器的归一化坐标，范围 `0.0 .. 1.0`，左上角为 `(0,0)`。

## 1. 服务端信息

| 方法 | 路径 | 说明 |
| --- | --- | --- |
| GET | `/` | 内嵌的全平台 Web/PWA 客户端 |
| GET | `/health` | `{"ok":true,"app":"PadScreen","version":"1.0.0","protocol":1}` |
| GET | `/api/info` | 协议、编码、能力、端点、客户端列表 |
| GET | `/ws?pin=1234&client=web&maxw=1920` | WebSocket 升级 |

`client` 仅用于标识客户端类型，建议值：

```text
ios | android | harmony | web | desktop | unknown
```

`maxw` 只是期望帧宽的提示：v1 服务端忽略该参数，客户端以 `hello` 的 `w/h` 为准。

PIN 错误返回 HTTP `401`，并延迟 600ms；同一 IP 连续失败 5 次会锁定 60 秒。默认只允许局域网访问。

### `/api/info` 示例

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

## 2. WebSocket 握手

连接建立后，服务器先发一条文本 `hello`：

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
  "clientKind": "web",
  "features": { "touch": true, "scroll": true, "keyboard": false, "audio": false },
  "settings": { "fps": 30, "maxw": 1920, "quality": 72, "mode": "mirror" },
  "monitors": [
    { "name": "\\\\.\\DISPLAY1", "label": "主屏", "w": 2240, "h": 1400, "primary": true, "virtual": false }
  ],
  "monitor": "\\\\.\\DISPLAY1"
}
```

- `w/h`：实际推流尺寸
- `sw/sh`：被投屏显示器的原始像素尺寸
- `proto`：协议版本（当前 `1`）
- `codec`：当前 `jpeg`
- `features`：能力标记；`hello` 当前含 `touch/scroll/keyboard/audio`，`clipboard` 只在 `/api/info` 的 `features` 中声明（预留）
- `transport`：Windows 端当前接入提示（`wireless` / `wired`），不影响协议
- `settings`/`monitors`：用于客户端生成与 Windows 端一致的推流设置面板
- 随后每个二进制消息就是**一整帧 JPEG**（不拆分、不拼接）。

客户端发送设置：

```json
{"t":"settings","fps":30,"maxw":1920,"quality":72,"mode":"mirror","display":"\\\\.\\DISPLAY1"}
```

成功：`{"t":"settings_ack","ok":true,"fps":30,"maxw":1920,"quality":72}`；失败带 `error`。设置变化后服务端向所有客户端广播 `{"t":"settings",...}`。`display` 优先于 `mode`。

### v10 的虚拟副屏与画面确认

当 `hello.features.displayModes` 为真时，USB 与 WebSocket 客户端都可发送 `{"t":"get_displays"}`。返回的 `displays` 包含当前 `monitor`、`settings`、`monitors`。每个显示器的 `modes` 列出可选择的尺寸。主屏、实体屏或驱动未能识别的设备不提供尺寸切换。

调整虚拟屏时，发送递增的正整数 `rid`、明确的副屏名及原尺寸。下例从 1920×1080 切换到 2560×1600。

```json
{"t":"settings","rid":15,"mode":"extend","display":"\\\\.\\DISPLAY6","fps":60,"quality":70,"maxw":2560,"virtualMode":{"fromW":1920,"fromH":1080,"w":2560,"h":1600}}
```

1. Windows 核对当前连接的非主屏 Parsec 设备、原尺寸与驱动提供的同刷新率模式，先试验，再临时切换。只传 `maxw` 只会限制推流宽度，不改变屏幕尺寸。
2. `settings_ack` 带相同的 `rid`。成功回复中 `sw/sh` 是源屏尺寸，`w/h` 是预期的推流尺寸。iPad 只接受本次请求的回复，并等尺寸匹配的新画面到达。
3. 若返回非空 `confirm`，在新尺寸画面解码并交给视图后回传 `{"t":"confirm_display","rid":15,"confirm":"原样返回的值","w":2560,"h":1600}`。Windows 再核对设备与尺寸并返回 `display_confirmed`。同一时间只允许一次试切换。
4. 若 15 秒内未收到有效确认，或程序在试切换时正常退出，Windows 会尝试恢复原尺寸。若已换屏、变为主屏或用户又调整了显示模式，不覆盖后续选择。客户端收到 `display_reverted` 后应刷新列表。旧客户端无需发送上述新字段。

USB 数据线直连使用独立 TCP 帧格式（1 字节 type + 4 字节长度 + payload，type 1=JSON、2=JPEG），消息内容与 WebSocket 相同；详见 [`platforms.md`](platforms.md)。
- 服务器约每秒发送一条文本 `stats`：

```json
{"t":"stats","fps":29.7,"mbps":5.2,"clients":1,"quality":72,"ms":4.1,"w":1920,"h":1080}
```

客户端可选发送能力协商（`caps` 当前被服务端忽略，仅作兼容保留；客户端 `hello` 只更新服务端记录的客户端类型）：

```json
{"t":"caps","client":"android","proto":1,"caps":["touch","scroll"],"input":"touch"}
{"t":"hello","client":"harmony","proto":1}
```

## 3. 客户端 -> 服务器

绝对坐标：

```json
{"t":"move","x":0.42,"y":0.61}
{"t":"down","x":0.42,"y":0.61,"button":"left"}
{"t":"up","x":0.42,"y":0.61,"button":"left"}
{"t":"click","x":0.42,"y":0.61,"button":"right"}
```

触控板模式点击“当前 Windows 光标位置”时可以省略 `x/y`：

```json
{"t":"click","button":"left"}
{"t":"click","button":"right"}
```

触控板相对移动（单位为屏幕宽/高的比例，服务器维护虚拟光标）：

```json
{"t":"rmove","dx":0.004,"dy":-0.002}
```

滚轮（`dy > 0` 表示向上滚动）：

```json
{"t":"scroll","dx":0,"dy":3}
```

释放所有鼠标键：

```json
{"t":"release"}
```

键盘（预留，v1 服务端暂不处理）：

```json
{"t":"key","code":"Escape","mods":["ctrl","shift"]}
```

## 4. 约定

- 文本消息最大 64 KiB，二进制帧建议 < 1 MiB。
- 服务器每个客户端只保留最新一帧，网络慢时自动丢旧帧，不会把延迟越堆越高。
- 客户端必须忽略未知的 `t` 类型和未知字段；服务端必须忽略未知的客户端消息。
- 新增字段只能追加，不能改变旧字段语义；破坏性变更提升 `proto`。
- 鉴权仅用于家庭/办公室局域网，不提供 TLS；不要把端口暴露到公网。

平台接入规范（Android / HarmonyOS）见 [`platforms.md`](platforms.md)。
