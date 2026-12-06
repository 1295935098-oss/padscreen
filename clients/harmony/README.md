# HarmonyOS 客户端（预留）

当前 HarmonyOS 平板可以直接用浏览器打开 Windows 端地址，已能显示和触控。

原生客户端规划：

- ArkTS + ArkUI
- WebSocket：`@ohos.net.webSocket`
- JPEG：`image.createImageSource` + `PixelMap`
- 触摸：`onTouch`，按 `ImageFit.Contain` 的实际矩形换算
- 协议：[`../../docs/platforms.md`](../../docs/platforms.md)
- 目录建议：`clients/harmony/entry/src/main/ets/...`
- CI 建议：GitHub Actions + DevEco Studio 命令行构建 `.hap`（需要华为签名配置）

在原生客户端完成前，HarmonyOS 用户请直接使用网页客户端。
