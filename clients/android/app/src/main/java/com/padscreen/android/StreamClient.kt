package com.padscreen.android

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.ByteString
import org.json.JSONObject
import java.net.ConnectException
import java.net.SocketTimeoutException
import java.net.UnknownHostException
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors
import java.util.concurrent.ThreadFactory
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicReference
import javax.net.ssl.SSLException

/** 连接状态机，Activity 只根据它渲染界面。 */
sealed class ConnectionState {
    object Idle : ConnectionState()
    object Connecting : ConnectionState()
    object Connected : ConnectionState()
    data class Reconnecting(val attempt: Int, val delayMs: Long, val reason: String) : ConnectionState()
    data class Failed(val reason: String) : ConnectionState()
}

/**
 * PadScreen WebSocket 客户端（应用级单例，连接页和投屏页共享同一条连接）。
 *
 * 职责：
 * - 建连 / 心跳 / 断线指数退避重连；
 * - 解析 hello / stats / settings / settings_ack；
 * - 后台线程把 JPEG 解码成 [Bitmap]，只保留最新一帧（慢设备自动丢旧帧）；
 * - 把触摸事件序列化为协议 JSON 并发送（OkHttp 的 send 不阻塞调用线程）。
 *
 * 所有对外状态字段与 [Listener] 回调都在主线程更新。
 */
class StreamClient(private val appContext: Context) {
    // The process-wide client survives Activity recreation on a locale change.
    private val strings: Context
        get() = androidx.core.content.ContextCompat.getContextForLanguage(appContext)


    interface Listener {
        fun onStateChanged(state: ConnectionState) {}
        fun onHello(hello: HelloInfo) {}
        fun onStatsChanged(stats: StreamStats) {}
        fun onSettingsChanged(settings: StreamSettings, monitors: List<MonitorInfo>, display: String) {}
        fun onSettingsAck(ok: Boolean, error: String?) {}
        fun onVideoSizeChanged(width: Int, height: Int) {}
    }

    private val mainHandler = Handler(Looper.getMainLooper())
    private val reconnectScope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var wiredRetry: Job? = null
    private var viewerVisible = false
    private val preferences = Prefs(appContext)
    var wire: WiredTarget? = null
        private set
    var rejectedPin = false
        private set
    private var rememberWire = false

    private val httpClient: OkHttpClient = OkHttpClient.Builder()
        .connectTimeout(12, TimeUnit.SECONDS)
        .pingInterval(5, TimeUnit.SECONDS)
        .followRedirects(false)
        .followSslRedirects(false)
        .retryOnConnectionFailure(false)
        .build()

    @Volatile
    private var webSocket: WebSocket? = null
    @Volatile
    private var manualClose = false
    @Volatile
    private var hasConnected = false
    @Volatile
    private var lastFrameAt = 0L

    private var host = ""
    private var port = AddressParser.DEFAULT_PORT
    private var pin = ""
    private var reconnectAttempt = 0
    private var reconnectAt = 0L
    private var ackPending = false

    /** 当前界面监听者；由前台 Activity 设置，切后台时清空。 */
    var listener: Listener? = null

    /** 解码后的最新帧消费者；为空时帧被直接回收。 */
    var frameListener: ((Bitmap) -> Unit)? = null

    var state: ConnectionState = ConnectionState.Idle
        private set

    var lastError: String = ""
        private set

    var serverName: String = ""
        private set

    var monitorName: String = ""
        private set

    var videoWidth: Int = 0
        private set

    var videoHeight: Int = 0
        private set

    var stats: StreamStats = StreamStats()
        private set

    var settings: StreamSettings = StreamSettings()
        private set

    var monitors: List<MonitorInfo> = emptyList()
        private set

    var display: String = ""
        private set

    var connectedOnce: Boolean = false
        private set

    /** 记录最近一次掉线原因，重连遮罩显示用。 */
    var reconnectReason: String = ""
        private set

    val isConnected: Boolean
        get() = state is ConnectionState.Connected

    val reconnectRemainingMs: Long
        get() = if (state is ConnectionState.Reconnecting) {
            (reconnectAt - SystemClock.uptimeMillis()).coerceAtLeast(0L)
        } else {
            0L
        }

    // ---------------------------------------------------------------- 连接 / 断开

    fun connect(host: String, port: Int, pin: String, initialSettings: StreamSettings? = null,
                wired: WiredTarget? = null, remember: Boolean = false) {
        require(wired == null || (wired.host == host && wired.port == port))
        manualClose = false
        wire = wired
        rejectedPin = false
        rememberWire = remember
        this.host = host
        this.port = port
        this.pin = pin
        hasConnected = false
        connectedOnce = false
        reconnectAttempt = 0
        reconnectAt = 0L
        reconnectReason = ""
        lastError = ""
        serverName = ""
        monitorName = ""
        display = ""
        monitors = emptyList()
        updateVideoSize(0, 0)
        stats = StreamStats()
        settings = initialSettings?.copy() ?: StreamSettings()
        ackPending = false

        cancelScheduledWork()
        abandonSocket()
        ensureDecodeExecutor()
        setState(ConnectionState.Connecting)
        startSocket()
    }

    /** 连接页“立即重试”/投屏页重连遮罩按钮使用。 */
    fun retryNow() {
        if (manualClose || rejectedPin) return
        reconnectAttempt = 0
        reconnectReason = ""
        mainHandler.removeCallbacks(reconnectRunnable)
        cancelTimers()
        abandonSocket()
        ensureDecodeExecutor()
        setState(ConnectionState.Connecting)
        resumeSocket()
    }

    /** Suspend USB rediscovery while hidden. Never try a stale DHCP address on Wi-Fi. */
    fun setViewerVisible(visible: Boolean) {
        viewerVisible = visible
        if (wire == null || manualClose) return
        if (!visible) {
            wiredRetry?.cancel()
            wiredRetry = null
            mainHandler.removeCallbacks(reconnectRunnable)
        } else if (webSocket == null && connectedOnce && !rejectedPin &&
            (state is ConnectionState.Reconnecting || state is ConnectionState.Connecting)) {
            retryNow()
        }
    }

    private fun resumeSocket() {
        val before = wire
        if (before == null) {
            startSocket()
            return
        }
        if (!viewerVisible) return
        wiredRetry?.cancel()
        wiredRetry = reconnectScope.launch {
            val current = WiredDiscovery.rediscover(before)
            if (manualClose || !viewerVisible || wire !== before) return@launch
            if (current == null) {
                scheduleReconnect(strings.getString(R.string.wire_reconnect))
                return@launch
            }
            wire = current
            host = current.host
            startSocket()
        }
    }

    fun disconnect() {
        manualClose = true
        ackPending = false
        cancelScheduledWork()
        sendJsonQuietly(JSONObject().put("t", "release"))
        val socket = webSocket
        webSocket = null
        try {
            socket?.close(1000, "bye")
        } catch (e: Exception) {
            try {
                socket?.cancel()
            } catch (ignored: Exception) {
            }
        }
        setState(ConnectionState.Idle)
        wire = null
        pin = ""
        rejectedPin = false
        shutdownDecodeExecutor()
        frameListener = null
    }

    /** 切后台/切页时尽力释放按下的鼠标键，避免 Windows 端卡在左键按下状态。 */
    fun releaseButtons() {
        sendJsonQuietly(JSONObject().put("t", "release"))
    }

    private fun startSocket(): Boolean {
        val url = buildUrl()
        val request = try {
            Request.Builder().url(url).build()
        } catch (e: Exception) {
            handleSocketLost(strings.getString(R.string.error_socket_url))
            return false
        }
        lastFrameAt = SystemClock.uptimeMillis()
        hasConnected = false
        val transport = wire?.let { httpClient.onWire(it.link) } ?: httpClient
        val socket = transport.newWebSocket(request, PadSocketListener())
        webSocket = socket
        mainHandler.removeCallbacks(helloTimeoutRunnable)
        mainHandler.postDelayed(helloTimeoutRunnable, CONNECT_TIMEOUT_MS)
        mainHandler.removeCallbacks(livenessRunnable)
        mainHandler.postDelayed(livenessRunnable, LIVENESS_INTERVAL_MS)
        return true
    }

    private fun buildUrl(): String {
        val hostPart = if (host.contains(':') && !host.startsWith("[")) "[$host]" else host
        return "ws://$hostPart:$port/ws?pin=$pin&client=android&maxw=2048"
    }

    private fun abandonSocket() {
        wiredRetry?.cancel()
        wiredRetry = null
        val socket = webSocket
        webSocket = null
        try {
            socket?.cancel()
        } catch (ignored: Exception) {
        }
    }

    private fun cancelScheduledWork() {
        wiredRetry?.cancel()
        wiredRetry = null
        mainHandler.removeCallbacks(helloTimeoutRunnable)
        mainHandler.removeCallbacks(livenessRunnable)
        mainHandler.removeCallbacks(reconnectRunnable)
        mainHandler.removeCallbacks(ackTimeoutRunnable)
    }

    private fun cancelTimers() {
        mainHandler.removeCallbacks(helloTimeoutRunnable)
        mainHandler.removeCallbacks(livenessRunnable)
        mainHandler.removeCallbacks(ackTimeoutRunnable)
    }

    private fun scheduleReconnect(reason: String) {
        if (manualClose) return
        reconnectReason = reason
        reconnectAttempt += 1
        val delay = if (wire != null) minOf(3_000L, backoffMillis(reconnectAttempt))
            else backoffMillis(reconnectAttempt)
        reconnectAt = SystemClock.uptimeMillis() + delay
        setState(ConnectionState.Reconnecting(reconnectAttempt, delay, reason))
        mainHandler.removeCallbacks(reconnectRunnable)
        if (wire == null || viewerVisible) mainHandler.postDelayed(reconnectRunnable, delay)
    }

    /** 1s → 2s → 4s → 8s → 15s 封顶，与 iOS 客户端一致。 */
    private fun backoffMillis(attempt: Int): Long {
        val table = longArrayOf(1_000L, 2_000L, 4_000L, 8_000L, 15_000L)
        val index = attempt.coerceIn(1, table.size) - 1
        return table[index]
    }

    private fun handleSocketLost(reason: String, denied: Boolean = false) {
        if (manualClose) return
        abandonSocket()
        mainHandler.removeCallbacks(helloTimeoutRunnable)
        mainHandler.removeCallbacks(livenessRunnable)

        if (ackPending) {
            ackPending = false
            mainHandler.removeCallbacks(ackTimeoutRunnable)
            listener?.onSettingsAck(false, strings.getString(R.string.error_settings_disconnected))
        }

        // 第一次连接就失败（例如 PIN 错误）不自动重连，直接把原因交给连接页；
        // 曾经连接成功过则进入自动重连，避免网络抖动时要求用户手动重连。
        if (denied) {
            rejectedPin = true
            wire?.let { preferences.forgetWire(it.mode) } ?: run { preferences.pin = "" }
            pin = ""
        }
        if (denied || (!hasConnected && !connectedOnce)) {
            lastError = reason
            setState(ConnectionState.Failed(reason))
            return
        }
        scheduleReconnect(reason)
    }

    // ---------------------------------------------------------------- WebSocket 回调

    private inner class PadSocketListener : WebSocketListener() {

        override fun onOpen(webSocket: WebSocket, response: Response) {
            // 等 hello 到达后才切换为已连接；连接超时由 helloTimeoutRunnable 负责。
        }

        override fun onMessage(webSocket: WebSocket, text: String) {
            if (this@StreamClient.webSocket !== webSocket) return
            val root = ProtocolParser.parseJson(text) ?: return
            mainHandler.post {
                if (this@StreamClient.webSocket !== webSocket) return@post
                handleText(root)
            }
        }

        override fun onMessage(webSocket: WebSocket, bytes: ByteString) {
            if (this@StreamClient.webSocket !== webSocket) return
            lastFrameAt = SystemClock.uptimeMillis()
            if (!hasConnected && wire == null) {
                mainHandler.post {
                    if (this@StreamClient.webSocket === webSocket) {
                        markConnected()
                    }
                }
            }
            enqueueFrame(bytes.toByteArray())
        }

        override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
            try {
                webSocket.close(1000, null)
            } catch (ignored: Exception) {
            }
        }

        override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
            if (this@StreamClient.webSocket !== webSocket) return
            mainHandler.post {
                if (this@StreamClient.webSocket !== webSocket) return@post
                handleSocketLost(describeClose(code, reason), code == 1008)
            }
        }

        override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
            if (this@StreamClient.webSocket !== webSocket) return
            mainHandler.post {
                if (this@StreamClient.webSocket !== webSocket) return@post
                handleSocketLost(readableFailure(t, response), response?.code == 401 || response?.code == 403)
            }
        }
    }

    // ---------------------------------------------------------------- 文本消息

    private fun handleText(root: JSONObject) {
        when (root.optString("t", "")) {
            "hello" -> handleHello(root)
            "stats" -> {
                stats = ProtocolParser.parseStats(root)
                listener?.onStatsChanged(stats)
            }
            "settings" -> handleSettingsBroadcast(root)
            "settings_ack" -> handleSettingsAck(root)
            else -> Unit
        }
    }

    private fun handleHello(root: JSONObject) {
        if (wire != null && (root.optInt("proto") != 1 ||
                root.optString("platform") != "windows" || root.optString("codec") != "jpeg")) {
            handleSocketLost(strings.getString(R.string.wire_wrong_peer))
            return
        }
        val hello = ProtocolParser.parseHello(root)
        serverName = hello.name
        monitorName = hello.monitorShortName
        monitors = hello.monitors
        settings = hello.settings
        display = hello.settings.display
        if (hello.width > 0 && hello.height > 0) {
            updateVideoSize(hello.width, hello.height)
        }
        markConnected()
        listener?.onHello(hello)
        listener?.onSettingsChanged(settings, monitors, display)
    }

    private fun markConnected() {
        if (!hasConnected) {
            wire?.let { preferences.rememberWire(it, pin, rememberWire) } ?: run {
                preferences.host = host
                preferences.port = port
                preferences.pin = pin
                preferences.lastWired = false
            }
            hasConnected = true
            connectedOnce = true
            reconnectAttempt = 0
            reconnectAt = 0L
            reconnectReason = ""
            lastError = ""
            mainHandler.removeCallbacks(helloTimeoutRunnable)
            setState(ConnectionState.Connected)
        }
    }

    private fun handleSettingsBroadcast(root: JSONObject) {
        ProtocolParser.parseSettingsPatch(root)?.applyTo(settings)
        val shown = root.optString("display", "")
        if (shown.isNotEmpty()) settings.display = shown
        display = settings.display
        if (display.isNotEmpty()) monitorName = display.replace("\\\\.\\", "")
        listener?.onSettingsChanged(settings, monitors, display)
    }

    private fun handleSettingsAck(root: JSONObject) {
        val ack = ProtocolParser.parseSettingsAck(root)
        ackPending = false
        mainHandler.removeCallbacks(ackTimeoutRunnable)
        if (ack.ok) {
            ack.patch?.applyTo(settings)
            val shown = root.optString("display", "")
            if (shown.isNotEmpty()) settings.display = shown
            display = settings.display
            if (display.isNotEmpty()) monitorName = display.replace("\\\\.\\", "")
            listener?.onSettingsChanged(settings, monitors, display)
        }
        listener?.onSettingsAck(
            ack.ok,
            ack.error ?: if (ack.ok) null else strings.getString(R.string.error_settings_rejected)
        )
    }

    // ---------------------------------------------------------------- 推流设置

    /**
     * 发送 `settings` 给 Windows 端。mode/display 的组合规则与 Web 客户端一致：
     * - 扩展：mode=extend，优先带虚拟显示器；
     * - 选中非主屏物理显示器：只带 display，不传 mode（服务端按 display 选屏）；
     * - 其它：mode=mirror + display。
     */
    fun applySettings(draft: StreamSettings) {
        if (!isConnected) {
            listener?.onSettingsAck(false, strings.getString(R.string.error_settings_not_connected))
            return
        }
        val normalized = StreamSettings(
            fps = StreamSettings.nearestFps(draft.fps),
            maxw = StreamSettings.nearestMaxw(draft.maxw),
            quality = StreamSettings.clampQuality(draft.quality),
            mode = draft.mode,
            display = draft.display
        )

        val payload = JSONObject()
        payload.put("t", "settings")
        payload.put("fps", normalized.fps)
        payload.put("maxw", normalized.maxw)
        payload.put("quality", normalized.quality)

        val selected = monitors.firstOrNull { it.name == normalized.display }
        when {
            normalized.mode == CaptureMode.EXTEND -> {
                payload.put("mode", CaptureMode.EXTEND.wire)
                val chosen = monitors.firstOrNull { it.name == normalized.display && !it.isPrimary }
                    ?: monitors.firstOrNull { it.isVirtual }
                    ?: monitors.firstOrNull { !it.isPrimary }
                // 没有第二块屏时不要带 display，让服务端明确返回错误而不是静默镜像主屏。
                if (chosen != null) payload.put("display", chosen.name)
            }
            selected != null && !selected.isPrimary && !selected.isVirtual -> {
                payload.put("display", selected.name)
            }
            else -> {
                payload.put("mode", CaptureMode.MIRROR.wire)
                if (normalized.display.isNotEmpty()) payload.put("display", normalized.display)
            }
        }

        ackPending = true
        mainHandler.removeCallbacks(ackTimeoutRunnable)
        mainHandler.postDelayed(ackTimeoutRunnable, ACK_TIMEOUT_MS)
        sendJsonQuietly(payload)
    }

    // ---------------------------------------------------------------- 输入事件

    fun sendMove(x: Double, y: Double) {
        sendJsonQuietly(JSONObject().put("t", "move").put("x", x).put("y", y))
    }

    fun sendDown(x: Double, y: Double) {
        sendJsonQuietly(JSONObject().put("t", "down").put("x", x).put("y", y).put("button", "left"))
    }

    fun sendUp(x: Double, y: Double) {
        sendJsonQuietly(JSONObject().put("t", "up").put("x", x).put("y", y).put("button", "left"))
    }

    fun sendClick(x: Double, y: Double, button: String) {
        sendJsonQuietly(JSONObject().put("t", "click").put("x", x).put("y", y).put("button", button))
    }

    /** 在当前 Windows 光标处点击（触控板模式轻点，不传坐标避免光标跳回）。 */
    fun sendClickCurrent(button: String) {
        sendJsonQuietly(JSONObject().put("t", "click").put("button", button))
    }

    fun sendRemoteMove(dx: Double, dy: Double) {
        sendJsonQuietly(JSONObject().put("t", "rmove").put("dx", dx).put("dy", dy))
    }

    fun sendScroll(dy: Double) {
        sendJsonQuietly(JSONObject().put("t", "scroll").put("dx", 0).put("dy", dy))
    }

    private fun sendJsonQuietly(payload: JSONObject) {
        val socket = webSocket ?: return
        try {
            socket.send(payload.toString())
        } catch (ignored: Exception) {
        }
    }

    // ---------------------------------------------------------------- 定时器

    private val helloTimeoutRunnable = object : Runnable {
        override fun run() {
            if (manualClose || hasConnected) return
            handleSocketLost(strings.getString(R.string.error_connect_timeout))
        }
    }

    private val reconnectRunnable = object : Runnable {
        override fun run() {
            if (manualClose || state !is ConnectionState.Reconnecting) return
            abandonSocket()
            ensureDecodeExecutor()
            resumeSocket()
        }
    }

    private val livenessRunnable = object : Runnable {
        override fun run() {
            if (manualClose) return
            if (state is ConnectionState.Connected &&
                SystemClock.uptimeMillis() - lastFrameAt > FRAME_STALL_MS
            ) {
                handleSocketLost(strings.getString(R.string.error_no_frames))
                return
            }
            mainHandler.postDelayed(this, LIVENESS_INTERVAL_MS)
        }
    }

    private val ackTimeoutRunnable = object : Runnable {
        override fun run() {
            if (!ackPending) return
            ackPending = false
            listener?.onSettingsAck(false, strings.getString(R.string.error_settings_timeout))
        }
    }

    // ---------------------------------------------------------------- JPEG 解码（只保留最新帧）

    @Volatile
    private var decodeExecutor: ExecutorService? = null
    private val pendingFrame = AtomicReference<ByteArray?>(null)
    private val decoding = AtomicBoolean(false)
    private val newestImage = AtomicReference<Bitmap?>(null)

    private fun ensureDecodeExecutor() {
        newestImage.getAndSet(null)?.recycle()
        if (decodeExecutor != null) return
        synchronized(this) {
            if (decodeExecutor == null) {
                decodeExecutor = Executors.newSingleThreadExecutor(ThreadFactory { runnable ->
                    Thread(runnable, "padscreen-jpeg-decode").apply { isDaemon = true }
                })
            }
        }
    }

    private fun shutdownDecodeExecutor() {
        val executor = decodeExecutor
        decodeExecutor = null
        pendingFrame.set(null)
        decoding.set(false)
        newestImage.getAndSet(null)?.recycle()
        try {
            executor?.shutdownNow()
        } catch (ignored: Exception) {
        }
    }

    private fun enqueueFrame(data: ByteArray) {
        if (data.isEmpty() || manualClose) return
        ensureDecodeExecutor()
        pendingFrame.set(data)
        if (decoding.compareAndSet(false, true)) {
            val executor = decodeExecutor
            if (executor == null) {
                decoding.set(false)
                return
            }
            try {
                executor.execute { decodeLoop() }
            } catch (ignored: Exception) {
                decoding.set(false)
            }
        }
    }

    private fun decodeLoop() {
        while (true) {
            val data = pendingFrame.getAndSet(null)
            if (data == null) {
                decoding.set(false)
                // 处理“清空 pending 之后、重置 decoding 之前”又到达的新帧。
                if (pendingFrame.get() != null && decoding.compareAndSet(false, true)) continue
                return
            }
            val bitmap = decodeJpeg(data)
            if (bitmap != null) {
                deliverFrame(bitmap)
            }
        }
    }

    private fun decodeJpeg(data: ByteArray): Bitmap? {
        return try {
            val options = BitmapFactory.Options()
            // 低端平板上 2560px 宽的 ARGB_8888 帧内存压力较大；RGB_565 减半且观感可接受。
            options.inPreferredConfig = Bitmap.Config.RGB_565
            BitmapFactory.decodeByteArray(data, 0, data.size, options)
        } catch (error: Throwable) {
            null
        }
    }

    private fun deliverFrame(decoded: Bitmap) {
        // A non-null slot means the main thread already has a delivery scheduled.
        val previous = newestImage.getAndSet(decoded)
        if (previous != null) {
            previous.recycle()
            return
        }
        mainHandler.post {
            val bitmap = newestImage.getAndSet(null) ?: return@post
            if (bitmap.width > 0 && bitmap.height > 0) {
                updateVideoSize(bitmap.width, bitmap.height)
            }
            val sink = frameListener
            if (sink != null && !manualClose) {
                sink.invoke(bitmap)
            } else {
                bitmap.recycle()
            }
        }
    }

    private fun updateVideoSize(width: Int, height: Int) {
        if (width == videoWidth && height == videoHeight) return
        videoWidth = width
        videoHeight = height
        listener?.onVideoSizeChanged(width, height)
    }

    // ---------------------------------------------------------------- 状态广播

    private fun setState(newState: ConnectionState) {
        if (Looper.myLooper() == Looper.getMainLooper()) {
            state = newState
            listener?.onStateChanged(newState)
        } else {
            mainHandler.post {
                state = newState
                listener?.onStateChanged(newState)
            }
        }
    }

    // ---------------------------------------------------------------- 错误文案

    private fun describeClose(code: Int, reason: String): String {
        val suffix = reason.trim().takeIf { it.isNotEmpty() }?.let { "（$it）" } ?: ""
        return when (code) {
            1000 -> strings.getString(R.string.error_closed_normal)
            1001 -> strings.getString(R.string.error_closed_going_away)
            1008 -> strings.getString(R.string.error_closed_policy)
            1011 -> strings.getString(R.string.error_closed_internal)
            else -> strings.getString(R.string.error_closed_code, code) + suffix
        }
    }

    private fun readableFailure(error: Throwable, response: Response?): String {
        val code = response?.code ?: 0
        if (code == 401) return strings.getString(R.string.error_pin_wrong)
        if (code == 403) return strings.getString(R.string.error_forbidden)
        if (code == 404) return strings.getString(R.string.error_not_found)
        if (code in 500..599) return strings.getString(R.string.error_server_error, code)
        return when (error) {
            is ConnectException -> strings.getString(R.string.error_connect_refused)
            is SocketTimeoutException -> strings.getString(R.string.error_timeout)
            is UnknownHostException -> strings.getString(R.string.error_unknown_host)
            is SSLException -> strings.getString(R.string.error_ssl)
            else -> strings.getString(
                R.string.error_connect_failed,
                error.message ?: error.javaClass.simpleName
            )
        }
    }

    private companion object {
        const val CONNECT_TIMEOUT_MS = 12_000L
        const val FRAME_STALL_MS = 30_000L
        const val LIVENESS_INTERVAL_MS = 5_000L
        const val ACK_TIMEOUT_MS = 6_000L
    }
}
