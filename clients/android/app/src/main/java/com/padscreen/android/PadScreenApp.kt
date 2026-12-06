package com.padscreen.android

import android.app.Application

/**
 * 应用入口：持有应用级 [StreamClient] 单例。
 *
 * 连接页负责建立连接，投屏页复用同一条 WebSocket，因此从连接页进入投屏页
 * 不需要重新握手；旋转屏幕、打开设置弹窗也不会断开推流。
 */
class PadScreenApp : Application() {

    val streamClient: StreamClient by lazy { StreamClient(this) }
}
