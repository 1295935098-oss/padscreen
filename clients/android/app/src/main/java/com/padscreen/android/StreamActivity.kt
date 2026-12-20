package com.padscreen.android

import android.content.Intent
import android.os.Build
import androidx.activity.viewModels
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.view.View
import android.view.WindowManager
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ProgressBar
import android.widget.TextView
import android.widget.Toast
import androidx.activity.OnBackPressedCallback
import androidx.appcompat.app.AppCompatActivity
import androidx.core.view.ViewCompat
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.core.view.updatePadding
import java.util.Locale

/**
 * 投屏页：全屏沉浸、黑底、aspect-fit 画面、触摸回传、工具栏、推流设置与断线重连。
 *
 * 连接由 [StreamClient]（应用级单例）持有，本页只负责渲染与交互；
 * 退出时断开连接，把失败原因通过 `RESULT_OK + EXTRA_ERROR` 带回连接页展示。
 */
class StreamActivity : AppCompatActivity(), StreamClient.Listener {

    companion object {
        const val EXTRA_ERROR = "com.padscreen.android.extra.ERROR"

        private const val CHROME_TIMEOUT_MS = 3000L
        private const val OVERLAY_TICK_MS = 250L
    }

    private lateinit var prefs: Prefs
    private lateinit var client: StreamClient

    private lateinit var streamView: StreamView
    private lateinit var chromeTop: LinearLayout
    private lateinit var chromeBottom: LinearLayout
    private lateinit var tvHost: TextView
    private lateinit var tvResolution: TextView
    private lateinit var tvFps: TextView
    private lateinit var tvMbps: TextView
    private lateinit var backButton: View
    private lateinit var settingsButton: ImageView
    private lateinit var btnModeDirect: TextView
    private lateinit var btnModeTrackpad: TextView
    private lateinit var tvModeHint: TextView
    private lateinit var overlayRoot: LinearLayout
    private lateinit var overlayProgress: ProgressBar
    private lateinit var tvOverlayTitle: TextView
    private lateinit var tvOverlayDetail: TextView
    private lateinit var btnOverlayBack: TextView
    private lateinit var btnOverlayRetry: TextView

    private val handler = Handler(Looper.getMainLooper())
    private var chromeVisible = true
    private val rotationDraft by viewModels<StreamDraft>()
    private var settingsSheet: SettingsSheet? = null
    private var exiting = false

    private val hideChromeRunnable = Runnable { hideChrome() }

    private val overlayTicker = object : Runnable {
        override fun run() {
            val state = client.state
            if (state !is ConnectionState.Reconnecting ||
                overlayRoot.visibility != View.VISIBLE
            ) {
                return
            }
            updateReconnectingDetail(state)
            handler.postDelayed(this, OVERLAY_TICK_MS)
        }
    }

    private val inputSink = object : StreamView.InputSink {
        override fun move(x: Double, y: Double) = client.sendMove(x, y)
        override fun down(x: Double, y: Double) = client.sendDown(x, y)
        override fun up(x: Double, y: Double) = client.sendUp(x, y)
        override fun click(x: Double, y: Double, button: String) =
            client.sendClick(x, y, button)

        override fun clickCurrent(button: String) = client.sendClickCurrent(button)
        override fun remoteMove(dx: Double, dy: Double) = client.sendRemoteMove(dx, dy)
        override fun scroll(dy: Double) = client.sendScroll(dy)
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setupWindow()
        setContentView(R.layout.activity_stream)

        prefs = Prefs(this)
        client = (application as PadScreenApp).streamClient

        streamView = findViewById(R.id.streamView)
        chromeTop = findViewById(R.id.chromeTop)
        chromeBottom = findViewById(R.id.chromeBottom)
        tvHost = findViewById(R.id.tvHost)
        tvResolution = findViewById(R.id.tvResolution)
        tvFps = findViewById(R.id.tvFps)
        tvMbps = findViewById(R.id.tvMbps)
        backButton = findViewById(R.id.backButton)
        settingsButton = findViewById(R.id.settingsButton)
        btnModeDirect = findViewById(R.id.btnModeDirect)
        btnModeTrackpad = findViewById(R.id.btnModeTrackpad)
        tvModeHint = findViewById(R.id.tvModeHint)
        overlayRoot = findViewById(R.id.overlayRoot)
        overlayProgress = findViewById(R.id.overlayProgress)
        tvOverlayTitle = findViewById(R.id.tvOverlayTitle)
        tvOverlayDetail = findViewById(R.id.tvOverlayDetail)
        btnOverlayBack = findViewById(R.id.btnOverlayBack)
        btnOverlayRetry = findViewById(R.id.btnOverlayRetry)

        streamView.inputSink = inputSink
        streamView.onInteraction = { showChrome() }
        streamView.setVideoSize(client.videoWidth, client.videoHeight)

        setTouchMode(prefs.touchMode, false)
        tvFps.text = getString(R.string.stat_fps_placeholder)
        tvMbps.text = getString(R.string.stat_mbps_placeholder)
        updateHeader()

        backButton.setOnClickListener { finishStream(currentError()) }
        settingsButton.setOnClickListener { openSettings() }
        btnModeDirect.setOnClickListener { setTouchMode(TouchMode.DIRECT, true) }
        btnModeTrackpad.setOnClickListener { setTouchMode(TouchMode.TRACKPAD, true) }
        btnOverlayRetry.setOnClickListener { retryNow() }
        btnOverlayBack.setOnClickListener { finishStream(currentError()) }

        onBackPressedDispatcher.addCallback(this, object : OnBackPressedCallback(true) {
            override fun handleOnBackPressed() {
                finishStream(currentError())
            }
        })

        applyInsets()
        updateHeader()
        showChrome()
        bindState()
        rotationDraft.pending?.let { draft ->
            rotationDraft.pending = null
            if (client.isConnected) openSettings(draft)
        }
    }

    override fun onSaveInstanceState(outState: Bundle) {
        rotationDraft.pending = settingsSheet?.takeIf { it.isShowing }?.snapshot()
        super.onSaveInstanceState(outState)
    }

    override fun onStart() {
        super.onStart()
        client.listener = this
        client.setViewerVisible(true)
        client.frameListener = { bitmap -> streamView.setFrame(bitmap) }
        streamView.setVideoSize(client.videoWidth, client.videoHeight)
        bindState()
    }

    override fun onResume() {
        super.onResume()
        hideSystemBars()
        bindState()
    }

    override fun onPause() {
        client.releaseButtons()
        handler.removeCallbacks(overlayTicker)
        super.onPause()
    }

    override fun onStop() {
        client.setViewerVisible(false)
        if (client.listener === this) client.listener = null
        client.frameListener = null
        super.onStop()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) hideSystemBars()
    }

    override fun onDestroy() {
        handler.removeCallbacksAndMessages(null)
        settingsSheet?.let { sheet ->
            sheet.setOnDismissListener(null)
            if (sheet.isShowing) sheet.dismiss()
        }
        settingsSheet = null
        streamView.inputSink = null
        streamView.onInteraction = null
        client.frameListener = null
        if (client.listener === this) client.listener = null
        streamView.releaseFrame()
        if (isFinishing && !exiting) client.disconnect()
        super.onDestroy()
    }

    // ---------------------------------------------------------------- 窗口

    private fun setupWindow() {
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        WindowCompat.setDecorFitsSystemWindows(window, false)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            window.attributes = window.attributes.apply {
                layoutInDisplayCutoutMode =
                    WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES
            }
        }
        hideSystemBars()
    }

    private fun hideSystemBars() {
        val controller = WindowCompat.getInsetsController(window, window.decorView)
        controller.systemBarsBehavior =
            WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        controller.hide(WindowInsetsCompat.Type.systemBars())
    }

    /** 让工具栏避开刘海/状态栏区域；沉浸模式下系统栏通常为 0，只剩挖孔区域。 */
    private fun applyInsets() {
        val baseTop = chromeTop.paddingTop
        val baseBottom = chromeBottom.paddingBottom
        ViewCompat.setOnApplyWindowInsetsListener(chromeTop) { view, insets ->
            val bars = insets.getInsets(
                WindowInsetsCompat.Type.systemBars() or WindowInsetsCompat.Type.displayCutout()
            )
            view.updatePadding(top = baseTop + bars.top)
            insets
        }
        ViewCompat.setOnApplyWindowInsetsListener(chromeBottom) { view, insets ->
            val bars = insets.getInsets(
                WindowInsetsCompat.Type.systemBars() or WindowInsetsCompat.Type.displayCutout()
            )
            view.updatePadding(bottom = baseBottom + bars.bottom)
            insets
        }
    }

    // ---------------------------------------------------------------- 工具栏

    private fun setTouchMode(mode: TouchMode, announce: Boolean) {
        prefs.touchMode = mode
        streamView.touchMode = mode
        btnModeDirect.isSelected = mode == TouchMode.DIRECT
        btnModeTrackpad.isSelected = mode == TouchMode.TRACKPAD
        tvModeHint.text = getString(
            if (mode == TouchMode.DIRECT) R.string.touch_hint_direct
            else R.string.touch_hint_trackpad
        )
        if (announce) {
            Toast.makeText(
                this,
                if (mode == TouchMode.DIRECT) R.string.toast_mode_direct
                else R.string.toast_mode_trackpad,
                Toast.LENGTH_SHORT
            ).show()
        }
        showChrome()
    }

    private fun showChrome() {
        chromeVisible = true
        for (view in chromeViews()) {
            view.visibility = View.VISIBLE
            view.animate().alpha(1f).setDuration(160).start()
        }
        handler.removeCallbacks(hideChromeRunnable)
        handler.postDelayed(hideChromeRunnable, CHROME_TIMEOUT_MS)
    }

    private fun hideChrome() {
        if (!chromeVisible) return
        if (settingsSheet?.isShowing == true || overlayRoot.visibility == View.VISIBLE) {
            handler.postDelayed(hideChromeRunnable, CHROME_TIMEOUT_MS)
            return
        }
        chromeVisible = false
        for (view in chromeViews()) {
            view.animate()
                .alpha(0f)
                .setDuration(220)
                .withEndAction { if (!chromeVisible) view.visibility = View.GONE }
                .start()
        }
    }

    private fun chromeViews(): List<View> = listOf(chromeTop, chromeBottom)

    // ---------------------------------------------------------------- 设置弹窗

    private fun openSettings(restored: StreamSettings? = null) {
        showChrome()
        if (settingsSheet?.isShowing == true) return
        val sheet = SettingsSheet(this, client, prefs, restored) {
            settingsSheet = null
            showChrome()
        }
        settingsSheet = sheet
        sheet.show()
    }

    // ---------------------------------------------------------------- 连接状态

    private fun bindState() {
        when (val state = client.state) {
            is ConnectionState.Connected -> {
                hideOverlay()
                updateHeader()
            }
            is ConnectionState.Connecting -> {
                val detail = client.reconnectReason.ifBlank {
                    getString(R.string.overlay_connecting_detail)
                }
                showOverlay(getString(R.string.overlay_connecting), detail, true, false)
            }
            is ConnectionState.Reconnecting -> {
                showOverlay(
                    getString(R.string.overlay_reconnecting, state.attempt),
                    getString(R.string.overlay_retry_now),
                    true,
                    true
                )
                updateReconnectingDetail(state)
                handler.removeCallbacks(overlayTicker)
                handler.postDelayed(overlayTicker, OVERLAY_TICK_MS)
            }
            is ConnectionState.Failed -> {
                if (client.rejectedPin) {
                    finishStream(state.reason)
                    return
                }
                showOverlay(getString(R.string.overlay_failed), state.reason, false, true)
            }
            else -> Unit
        }
    }

    private fun showOverlay(title: String, detail: String, progress: Boolean, retry: Boolean) {
        overlayRoot.visibility = View.VISIBLE
        overlayProgress.visibility = if (progress) View.VISIBLE else View.GONE
        tvOverlayTitle.text = title
        tvOverlayDetail.text = detail
        btnOverlayRetry.visibility = if (retry) View.VISIBLE else View.GONE
        btnOverlayBack.visibility = View.VISIBLE
    }

    private fun hideOverlay() {
        overlayRoot.visibility = View.GONE
        handler.removeCallbacks(overlayTicker)
    }

    private fun updateReconnectingDetail(state: ConnectionState.Reconnecting) {
        val seconds = ((client.reconnectRemainingMs + 999L) / 1000L).toInt()
        val countdown = if (seconds > 0) {
            getString(R.string.overlay_retry_hint, seconds)
        } else {
            getString(R.string.overlay_retry_now)
        }
        tvOverlayDetail.text = if (state.reason.isBlank()) {
            countdown
        } else {
            "$countdown\n${state.reason}"
        }
    }

    private fun retryNow() {
        handler.removeCallbacks(overlayTicker)
        overlayProgress.visibility = View.VISIBLE
        tvOverlayTitle.text = getString(R.string.overlay_connecting)
        tvOverlayDetail.text = getString(R.string.overlay_connecting_detail)
        client.retryNow()
    }

    private fun currentError(): String? {
        return when (val state = client.state) {
            is ConnectionState.Failed -> state.reason
            is ConnectionState.Reconnecting -> state.reason
            is ConnectionState.Connecting -> client.reconnectReason.takeIf { it.isNotBlank() }
            else -> null
        }
    }

    private fun finishStream(error: String?) {
        if (exiting) return
        exiting = true
        if (client.listener === this) client.listener = null
        client.disconnect()
        if (!error.isNullOrBlank()) {
            setResult(RESULT_OK, Intent().putExtra(EXTRA_ERROR, error))
        } else {
            setResult(RESULT_CANCELED)
        }
        finish()
    }

    private fun updateHeader() {
        val host = client.serverName.ifBlank { getString(R.string.stream_host_fallback) }
        tvHost.text = client.wire?.let { it.label(this@StreamActivity) + " · " + host } ?: host
        updateResolution()
        updateStats(client.stats)
    }

    private fun updateResolution() {
        val width = client.videoWidth
        val height = client.videoHeight
        tvResolution.text = if (width > 0 && height > 0) {
            getString(R.string.resolution_format, width, height)
        } else {
            getString(R.string.resolution_placeholder)
        }
    }

    private fun updateStats(stats: StreamStats) {
        tvFps.text = getString(
            R.string.stat_fps,
            String.format(Locale.US, "%.0f", stats.fps)
        )
        tvMbps.text = getString(
            R.string.stat_mbps,
            String.format(Locale.US, "%.1f", stats.mbps)
        )
    }

    // ---------------------------------------------------------------- StreamClient.Listener

    override fun onStateChanged(state: ConnectionState) {
        when (state) {
            is ConnectionState.Connected -> {
                hideOverlay()
                updateHeader()
                showChrome()
            }
            is ConnectionState.Connecting -> bindState()
            is ConnectionState.Reconnecting -> bindState()
            is ConnectionState.Failed -> bindState()
            else -> {
                if (!isFinishing && !exiting) {
                    finishStream(null)
                }
            }
        }
    }

    override fun onHello(hello: HelloInfo) {
        updateHeader()
        updateResolution()
    }

    override fun onStatsChanged(stats: StreamStats) {
        updateStats(stats)
    }

    override fun onVideoSizeChanged(width: Int, height: Int) {
        streamView.setVideoSize(width, height)
        updateResolution()
    }

    override fun onSettingsChanged(
        settings: StreamSettings,
        monitors: List<MonitorInfo>,
        display: String
    ) {
        settingsSheet?.onServerSettings(settings, monitors, display)
    }

    override fun onSettingsAck(ok: Boolean, error: String?) {
        settingsSheet?.onAck(ok, error)
    }
}
