# Android 客户端（预留）

当前 Android 可以直接用浏览器打开 Windows 端地址，已能显示和触控，无需安装。

原生客户端规划：

- Kotlin，`minSdk 26`
- WebSocket：OkHttp
- JPEG：`BitmapFactory` / `ImageDecoder`
- 触摸：`MotionEvent`，按 aspect-fit 换算
- 协议：[`../../docs/platforms.md`](../../docs/platforms.md)
- 目录建议：`clients/android/app/src/main/...`
- CI 建议：GitHub Actions `ubuntu-latest` + Gradle，产出 debug APK / 未签名 release APK

在原生客户端完成前，Android 用户请直接使用网页客户端。
