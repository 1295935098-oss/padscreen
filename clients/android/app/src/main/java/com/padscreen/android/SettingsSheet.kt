package com.padscreen.android

import android.app.Activity
import android.app.Dialog
import android.content.DialogInterface
import android.graphics.Color
import android.graphics.drawable.ColorDrawable
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.view.WindowManager
import android.widget.LinearLayout
import android.widget.SeekBar
import android.widget.TextView
import android.widget.Toast
import androidx.appcompat.app.AlertDialog
import kotlin.math.min

/**
 * 推流设置底部弹窗：帧率 / 分辨率 / 画质 / 模式 / 显示器。
 *
 * - 初始值来自 `hello.settings` 与本地历史应用结果；
 * - 应用后发送 `settings`，等待 `settings_ack`（[onAck]），失败原因显示在状态条；
 * - 显示器列表为空时不会崩溃，只显示「未获取到显示器列表」并允许继续调整其它参数；
 * - 成功应用后把最终生效参数写回 [Prefs]。
 */
class SettingsSheet(
    private val activity: Activity,
    private val client: StreamClient,
    private val prefs: Prefs,
    private val restored: StreamSettings?,
    private val onDismissed: () -> Unit
) : Dialog(activity, R.style.Theme_PadScreen_Sheet) {

    private val tvNow: TextView
    private val tvQualityValue: TextView
    private val qualitySeek: SeekBar
    private val tvModeHint: TextView
    private val displaySelector: LinearLayout
    private val tvDisplayName: TextView
    private val tvStatus: TextView
    private val applyButton: TextView
    private val cancelButton: TextView
    private val closeButton: View

    private val fpsButtons = ArrayList<Pair<TextView, Int>>(6)
    private val maxwButtons = ArrayList<Pair<TextView, Int>>(4)
    private var btnModeMirror: TextView? = null
    private var btnModeExtend: TextView? = null

    private var draft = StreamSettings()
    fun snapshot(): StreamSettings? = if (busy) null else draft.copy()
    private var monitors: List<MonitorInfo> = emptyList()
    private var busy = false
    private var qualityDragging = false

    init {
        setContentView(R.layout.dialog_settings)
        findViewById<TextView>(R.id.languageButton).bindLanguagePicker(activity)
        window?.setBackgroundDrawable(ColorDrawable(Color.TRANSPARENT))
        window?.addFlags(WindowManager.LayoutParams.FLAG_DIM_BEHIND)
        window?.setDimAmount(0.6f)
        setCanceledOnTouchOutside(true)

        tvNow = findViewById(R.id.tvSettingsNow)
        tvQualityValue = findViewById(R.id.tvQualityValue)
        qualitySeek = findViewById(R.id.qualitySeek)
        tvModeHint = findViewById(R.id.tvModeHint)
        displaySelector = findViewById(R.id.displaySelector)
        tvDisplayName = findViewById(R.id.tvDisplayName)
        tvStatus = findViewById(R.id.tvStatus)
        applyButton = findViewById(R.id.applySettingsButton)
        cancelButton = findViewById(R.id.cancelSettingsButton)
        closeButton = findViewById(R.id.closeSettingsButton)

        fpsButtons.add(findViewById<TextView>(R.id.btnFps24) to 24)
        fpsButtons.add(findViewById<TextView>(R.id.btnFps30) to 30)
        fpsButtons.add(findViewById<TextView>(R.id.btnFps45) to 45)
        fpsButtons.add(findViewById<TextView>(R.id.btnFps60) to 60)
        fpsButtons.add(findViewById<TextView>(R.id.btnFps90) to 90)
        fpsButtons.add(findViewById<TextView>(R.id.btnFps120) to 120)

        maxwButtons.add(findViewById<TextView>(R.id.btnMaxw1280) to 1280)
        maxwButtons.add(findViewById<TextView>(R.id.btnMaxw1600) to 1600)
        maxwButtons.add(findViewById<TextView>(R.id.btnMaxw1920) to 1920)
        maxwButtons.add(findViewById<TextView>(R.id.btnMaxw2560) to 2560)
        maxwButtons.add(findViewById<TextView>(R.id.btnMaxw4096) to 4096)

        btnModeMirror = findViewById(R.id.btnModeMirror)
        btnModeExtend = findViewById(R.id.btnModeExtend)

        bindListeners()
        resetDraftFromServer()
        restored?.let { draft = it }
        if (client.isConnected) {
            showStatus(activity.getString(R.string.settings_idle), STATUS_INFO)
        } else {
            showStatus(activity.getString(R.string.settings_not_connected), STATUS_ERROR)
        }
        render()
    }

    override fun show() {
        super.show()
        val metrics = activity.resources.displayMetrics
        val maxWidth = (560 * metrics.density).toInt()
        val width = min(metrics.widthPixels, maxWidth)
        // 设置项较多：窗口固定为屏幕可用高度的 88%，滚动区占中间，底部“应用”始终可见。
        val height = min(metrics.heightPixels, (metrics.heightPixels * 0.82f).toInt())
        window?.setLayout(width, height)
        window?.setGravity(Gravity.BOTTOM or Gravity.CENTER_HORIZONTAL)
    }

    // ---------------------------------------------------------------- 初始化

    private fun bindListeners() {
        setOnDismissListener(DialogInterface.OnDismissListener { onDismissed() })

        for ((button, value) in fpsButtons) {
            button.setOnClickListener {
                draft.fps = value
                render()
            }
        }
        for ((button, value) in maxwButtons) {
            button.setOnClickListener {
                draft.maxw = value
                render()
            }
        }

        qualitySeek.setOnSeekBarChangeListener(object : SeekBar.OnSeekBarChangeListener {
            override fun onProgressChanged(seekBar: SeekBar?, progress: Int, fromUser: Boolean) {
                draft.quality = StreamSettings.clampQuality(QUALITY_MIN_PROGRESS + progress)
                tvQualityValue.text = draft.quality.toString()
            }

            override fun onStartTrackingTouch(seekBar: SeekBar?) {
                qualityDragging = true
            }

            override fun onStopTrackingTouch(seekBar: SeekBar?) {
                qualityDragging = false
                render()
            }
        })

        btnModeMirror?.setOnClickListener {
            draft.mode = CaptureMode.MIRROR
            normalizeDisplay()
            render()
        }
        btnModeExtend?.setOnClickListener {
            draft.mode = CaptureMode.EXTEND
            normalizeDisplay()
            render()
        }

        displaySelector.setOnClickListener { chooseDisplay() }
        closeButton.setOnClickListener { dismiss() }
        cancelButton.setOnClickListener { dismiss() }
        applyButton.setOnClickListener { apply() }
    }

    private fun resetDraftFromServer() {
        draft.fps = StreamSettings.nearestFps(client.settings.fps)
        draft.maxw = StreamSettings.nearestMaxw(client.settings.maxw)
        draft.quality = StreamSettings.clampQuality(client.settings.quality)
        draft.mode = client.settings.mode
        draft.display = client.display.ifBlank { client.settings.display }
        monitors = client.monitors
        normalizeDisplay()
        render()
    }

    // ---------------------------------------------------------------- 外部回调（由 StreamActivity 转发）

    fun onServerSettings(settings: StreamSettings, serverMonitors: List<MonitorInfo>, display: String) {
        monitors = serverMonitors
        if (!busy) {
            draft.fps = StreamSettings.nearestFps(settings.fps)
            draft.maxw = StreamSettings.nearestMaxw(settings.maxw)
            draft.quality = StreamSettings.clampQuality(settings.quality)
            draft.mode = settings.mode
            if (display.isNotBlank()) draft.display = display
        }
        normalizeDisplay()
        render()
    }

    fun onAck(ok: Boolean, error: String?) {
        busy = false
        if (ok) {
            draft.fps = StreamSettings.nearestFps(client.settings.fps)
            draft.maxw = StreamSettings.nearestMaxw(client.settings.maxw)
            draft.quality = StreamSettings.clampQuality(client.settings.quality)
            draft.mode = client.settings.mode
            if (client.display.isNotBlank()) {
                draft.display = client.display
            } else if (client.settings.display.isNotBlank()) {
                draft.display = client.settings.display
            }
            monitors = client.monitors
            normalizeDisplay()

            prefs.settings = client.settings.copy()

            val modeLabel = activity.getString(modeTitleRes(client.settings.mode))
            showStatus(activity.getString(R.string.settings_success), STATUS_SUCCESS)
            Toast.makeText(
                activity,
                activity.getString(
                    R.string.toast_settings_applied,
                    client.settings.fps,
                    client.settings.maxw,
                    client.settings.quality,
                    modeLabel
                ),
                Toast.LENGTH_SHORT
            ).show()
        } else {
            showStatus(error?.let { activity.displayError(it) } ?: activity.getString(R.string.error_settings_rejected), STATUS_ERROR)
        }
        render()
    }

    // ---------------------------------------------------------------- 渲染

    private fun render() {
        for ((button, value) in fpsButtons) {
            button.isSelected = value == draft.fps
        }
        for ((button, value) in maxwButtons) {
            button.isSelected = value == draft.maxw
        }

        if (!qualityDragging) {
            qualitySeek.progress = (draft.quality - QUALITY_MIN_PROGRESS).coerceIn(0, 55)
            tvQualityValue.text = draft.quality.toString()
        }

        btnModeMirror?.isSelected = draft.mode == CaptureMode.MIRROR
        btnModeExtend?.isSelected = draft.mode == CaptureMode.EXTEND

        if (draft.mode == CaptureMode.EXTEND) {
            if (hasVirtualMonitor()) {
                tvModeHint.text = activity.getString(R.string.mode_extend_desc)
                tvModeHint.setTextColor(activity.getColor(R.color.muted))
            } else {
                tvModeHint.text = activity.getString(R.string.mode_extend_unavailable)
                tvModeHint.setTextColor(activity.getColor(R.color.amber))
            }
        } else {
            tvModeHint.text = activity.getString(R.string.mode_mirror_desc)
            tvModeHint.setTextColor(activity.getColor(R.color.muted))
        }

        if (monitors.isEmpty()) {
            tvDisplayName.text = activity.getString(R.string.display_empty)
            tvDisplayName.setTextColor(activity.getColor(R.color.dim))
            displaySelector.isEnabled = false
            displaySelector.alpha = 0.6f
        } else {
            val selected = monitors.firstOrNull { it.name == draft.display }
            tvDisplayName.text = selected?.displayLabel(activity) ?: draft.display.ifBlank {
                activity.getString(R.string.display_not_available)
            }
            tvDisplayName.setTextColor(activity.getColor(R.color.text))
            displaySelector.isEnabled = true
            displaySelector.alpha = 1f
        }

        renderSummary()
        findViewById<TextView>(R.id.languageButton).isEnabled = !busy

        if (busy) {
            applyButton.isEnabled = false
            applyButton.alpha = 0.6f
            applyButton.text = activity.getString(R.string.setting_applying)
        } else {
            val canApply = client.isConnected
            applyButton.isEnabled = canApply
            applyButton.alpha = if (canApply) 1f else 0.5f
            applyButton.text = activity.getString(R.string.setting_apply)
        }
    }

    private fun renderSummary() {
        val settings = client.settings
        val modeLabel = activity.getString(modeTitleRes(settings.mode))
        val displayLabel = displayLabelFor(client.display.ifBlank { settings.display })
        val summary = if (displayLabel.isNullOrBlank()) {
            activity.getString(
                R.string.settings_summary_no_display,
                settings.fps,
                settings.maxw,
                settings.quality,
                modeLabel
            )
        } else {
            activity.getString(
                R.string.settings_summary_with_display,
                settings.fps,
                settings.maxw,
                settings.quality,
                modeLabel,
                displayLabel
            )
        }
        tvNow.text = activity.getString(R.string.setting_current, summary)
    }

    private fun showStatus(message: String, kind: Int) {
        tvStatus.visibility = View.VISIBLE
        tvStatus.text = message
        when (kind) {
            STATUS_SUCCESS -> {
                tvStatus.setTextColor(activity.getColor(R.color.green))
                tvStatus.setBackgroundResource(0)
            }
            STATUS_ERROR -> {
                tvStatus.setTextColor(activity.getColor(R.color.red))
                tvStatus.setBackgroundResource(R.drawable.bg_error)
            }
            else -> {
                tvStatus.setTextColor(activity.getColor(R.color.muted))
                tvStatus.setBackgroundResource(0)
            }
        }
    }

    // ---------------------------------------------------------------- 交互

    private fun chooseDisplay() {
        if (monitors.isEmpty()) {
            Toast.makeText(activity, R.string.display_not_available, Toast.LENGTH_SHORT).show()
            return
        }
        val labels = Array(monitors.size) { monitors[it].displayLabel(activity) }
        val checked = monitors.indexOfFirst { it.name == draft.display }
        AlertDialog.Builder(activity, R.style.Theme_PadScreen_Alert)
            .setTitle(R.string.display_pick_title)
            .setSingleChoiceItems(labels, checked) { dialog, which ->
                val monitor = monitors.getOrNull(which)
                if (monitor != null) {
                    draft.display = monitor.name
                    draft.mode =
                        if (monitor.isPrimary) CaptureMode.MIRROR else CaptureMode.EXTEND
                    normalizeDisplay()
                    render()
                }
                dialog.dismiss()
            }
            .setNegativeButton(R.string.display_pick_cancel, null)
            .show()
    }

    private fun apply() {
        if (busy) return
        if (!client.isConnected) {
            showStatus(activity.getString(R.string.settings_not_connected), STATUS_ERROR)
            render()
            return
        }
        busy = true
        showStatus(activity.getString(R.string.settings_waiting), STATUS_INFO)
        render()
        client.applySettings(draft.copy())
    }

    // ---------------------------------------------------------------- 工具

    private fun hasVirtualMonitor(): Boolean = monitors.any { !it.isPrimary }

    private fun normalizeDisplay() {
        if (monitors.isEmpty()) {
            if (draft.display.isBlank()) draft.display = ""
            return
        }
        if (draft.mode == CaptureMode.EXTEND) {
            val selectedTarget = monitors.firstOrNull { it.name == draft.display && !it.isPrimary }
            val target = selectedTarget
                ?: monitors.firstOrNull { it.isVirtual }
                ?: monitors.firstOrNull { !it.isPrimary }
            if (target != null) {
                draft.display = target.name
                return
            }
        }
        if (monitors.any { it.name == draft.display }) return
        val fallback = monitors.firstOrNull { it.isPrimary } ?: monitors.first()
        draft.display = fallback.name
    }

    private fun displayLabelFor(name: String): String? {
        if (name.isBlank()) return null
        val monitor = monitors.firstOrNull { it.name == name }
        return monitor?.displayLabel(activity) ?: name.replace("\\\\.\\", "")
    }

    private fun modeTitleRes(mode: CaptureMode): Int =
        if (mode == CaptureMode.EXTEND) R.string.mode_extend else R.string.mode_mirror

    private companion object {
        const val QUALITY_MIN_PROGRESS = 35

        const val STATUS_INFO = 0
        const val STATUS_SUCCESS = 1
        const val STATUS_ERROR = 2
    }
}
