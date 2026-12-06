# PadScreen 局域网协议 v1

PadScreen 在 Windows 上监听 TCP `8765`，同时提供 HTTP 页面与 WebSocket 推流。
所有坐标都是相对当前被投屏显示器的归一化坐标，范围 `0.0 .. 1.0`，左上角为 `(0,0)`。

## 1. HTTP

| 方法 | 路径 | 说明 |
| --- | --- | --- |
| GET | `/` | 网页客户端 |
| GET | `/health` | 返回 `{"ok":true,"app":"PadScreen","version":"1.0.0"}` |
| GET | `/ws?pin=1234&maxw=1920&client=web` | WebSocket 升级 |

PIN 错误返回 `401`，并延迟 600ms。默认只允许局域网访问。

## 2. WebSocket

连接建立后，服务器先发一条文本 `hello`：

```json
{"t":"hello","w":1920,"h":1080,"sw":2560,"sh":1440,"fps":30,"name":"DESKTOP","monitor":"DISPLAY1"}
```

- `w/h`：实际推流尺寸
- `sw/sh`：被投屏显示器的原始像素尺寸
- 随后每个二进制消息就是**一整帧 JPEG**（不拆分、不拼接）。
- 服务器约每秒发送一条文本 `stats`：

```json
{"t":"stats","fps":29.7,"mbps":5.2,"clients":1,"quality":72,"ms":4}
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

按键（可选，v1 先保留）：

```json
{"t":"key","code":"Escape","mods":["ctrl","shift"]}
```

## 4. 约定

- 文本消息最大 64 KiB，二进制帧建议 < 1 MiB。
- 服务器每个客户端只保留最新一帧，网络慢时自动丢旧帧，不会把延迟越堆越高。
- 鉴权仅用于家庭/办公室局域网，不提供 TLS；不要把端口暴露到公网。
