package com.padscreen.android

import org.json.JSONArray
import org.json.JSONObject
import kotlin.math.abs

/**
 * PadScreen 局域网协议 v1 的数据模型。
 *
 * 参考 `docs/protocol.md` 与 `docs/platforms.md`：
 * - 所有坐标都是相对当前被投屏显示器的归一化坐标 `0.0 .. 1.0`（左上角为原点）。
 * - 文本消息均为 JSON；二进制消息是一整张 JPEG。
 */

/** 一台显示器，来自 `hello.monitors`。 */
data class MonitorInfo(
    val name: String,
    val label: String,
    val width: Int,
    val height: Int,
    val isPrimary: Boolean,
    val isVirtual: Boolean
) {
    /** Windows 的 DeviceName 形如 `\\.\DISPLAY1`，界面里只显示 DISPLAY1。 */
    val shortName: String
        get() = name.replace("\\\\.\\", "")

    fun title(primary: String, virtual: String): String {
        // Translate only known display suffixes, preserving GPU and device names.
        if (label.isNotBlank()) return label.split(" · ").mapIndexed { index, part ->
            if (index == 0) part else when (part) {
                "主屏", "Primary" -> primary
                "虚拟", "Virtual" -> virtual
                else -> part
            }
        }.joinToString(" · ")
        val parts = ArrayList<String>(4)
        parts.add(shortName)
        if (width > 0 && height > 0) parts.add("${width}×${height}")
        if (isPrimary) parts.add(primary)
        if (isVirtual) parts.add(virtual)
        return parts.joinToString(" · ")
    }
}

/** 触摸操作模式。 */
enum class TouchMode {
    DIRECT,
    TRACKPAD;

    companion object {
        fun fromSaved(value: String?): TouchMode =
            if (value == TRACKPAD.name) TRACKPAD else DIRECT
    }
}

/** 推流模式，与 Windows 端 `settings.mode` 一致。 */
enum class CaptureMode(val wire: String) {
    MIRROR("mirror"),
    EXTEND("extend");

    companion object {
        fun fromWire(value: String?): CaptureMode =
            if (value == EXTEND.wire) EXTEND else MIRROR
    }
}

/**
 * 推流设置，与 Windows 端 `settings` 协议字段一一对应。
 * 客户端发送前会用 [nearestFps] / [nearestMaxw] / [clampQuality] 归一化，
 * 因为 Windows 端只接受协议里的固定档位。
 */
data class StreamSettings(
    var fps: Int = 60,
    var maxw: Int = 1280,
    var quality: Int = DEFAULT_QUALITY,
    var mode: CaptureMode = CaptureMode.MIRROR,
    var display: String = ""
) {
    companion object {
        val FPS_OPTIONS = intArrayOf(24, 30, 45, 60, 90, 120)
        val MAXW_OPTIONS = intArrayOf(1280, 1600, 1920, 2560, 4096)
        const val DEFAULT_QUALITY = 60
        const val QUALITY_MIN = 35
        const val QUALITY_MAX = 90

        fun nearestFps(value: Int): Int = FPS_OPTIONS.minByOrNull { abs(it - value) } ?: 30

        fun nearestMaxw(value: Int): Int = MAXW_OPTIONS.minByOrNull { abs(it - value) } ?: 1920

        fun clampQuality(value: Int): Int = value.coerceIn(QUALITY_MIN, QUALITY_MAX)
    }
}

/** 服务端每秒推送的统计信息。 */
data class StreamStats(
    val fps: Double = 0.0,
    val mbps: Double = 0.0,
    val quality: Int = 0,
    val latencyMs: Int = 0,
    val clients: Int = 0
)

/** `hello` 握手消息解析结果。 */
data class HelloInfo(
    val name: String,
    val platform: String,
    val width: Int,
    val height: Int,
    val sourceWidth: Int,
    val sourceHeight: Int,
    val monitor: String,
    val settings: StreamSettings,
    val monitors: List<MonitorInfo>
) {
    val monitorShortName: String
        get() = monitor.replace("\\\\.\\", "")
}

/**
 * `settings` / `hello.settings` / `settings_ack` 的增量补丁：
 * 只覆盖消息里真正出现过的字段，避免旧服务端省略字段时把已有设置重置成默认值。
 */
data class SettingsPatch(
    val fps: Int? = null,
    val maxw: Int? = null,
    val quality: Int? = null,
    val mode: CaptureMode? = null,
    val display: String? = null
) {
    fun applyTo(target: StreamSettings) {
        fps?.let { target.fps = it.coerceIn(5, 60) }
        maxw?.let { target.maxw = it.coerceIn(640, 4096) }
        quality?.let { target.quality = StreamSettings.clampQuality(it) }
        mode?.let { target.mode = it }
        display?.let { if (it.isNotEmpty()) target.display = it }
    }

    val isEmpty: Boolean
        get() = fps == null && maxw == null && quality == null && mode == null && display == null
}

/** `settings_ack` 解析结果。 */
data class SettingsAck(
    val ok: Boolean,
    val error: String?,
    val patch: SettingsPatch?
)

/** 轻量 JSON 解析工具；任何字段缺失/类型异常都退化为默认值，绝不让协议解析抛异常崩溃。 */
object ProtocolParser {

    fun parseJson(text: String): JSONObject? = try {
        JSONObject(text)
    } catch (e: Exception) {
        null
    }

    fun parseHello(root: JSONObject): HelloInfo {
        val settings = StreamSettings()
        parseSettingsPatch(root.optJSONObject("settings"))?.applyTo(settings)

        val monitorRaw = root.optString("monitor", "")
        val monitors = parseMonitors(root.optJSONArray("monitors"))

        if (settings.display.isEmpty() && monitorRaw.isNotEmpty()) {
            settings.display = monitorRaw
        }
        if (settings.display.isEmpty() && monitors.isNotEmpty()) {
            val implied = if (settings.mode == CaptureMode.EXTEND) {
                monitors.firstOrNull { it.isVirtual }
            } else {
                monitors.firstOrNull { it.isPrimary }
            } ?: monitors.first()
            settings.display = implied.name
        }

        return HelloInfo(
            name = root.optString("name", "").ifBlank { "Windows" },
            platform = root.optString("platform", "windows"),
            width = root.optInt("w", 0),
            height = root.optInt("h", 0),
            sourceWidth = root.optInt("sw", 0),
            sourceHeight = root.optInt("sh", 0),
            monitor = monitorRaw,
            settings = settings,
            monitors = monitors
        )
    }

    fun parseMonitors(array: JSONArray?): List<MonitorInfo> {
        if (array == null || array.length() == 0) return emptyList()
        val result = ArrayList<MonitorInfo>(array.length())
        for (index in 0 until array.length()) {
            val item = array.optJSONObject(index) ?: continue
            val name = item.optString("name", "")
            if (name.isEmpty()) continue
            result.add(
                MonitorInfo(
                    name = name,
                    label = item.optString("label", ""),
                    width = item.optInt("w", 0),
                    height = item.optInt("h", 0),
                    isPrimary = item.optBoolean("primary", false),
                    isVirtual = item.optBoolean("virtual", false)
                )
            )
        }
        return result
    }

    /** 解析 `settings` 或 `hello.settings`；没有可识别字段时返回 null。 */
    fun parseSettingsPatch(root: JSONObject?): SettingsPatch? {
        if (root == null) return null
        val fps = if (root.has("fps")) root.optInt("fps", 0).takeIf { it > 0 } else null
        val maxw = if (root.has("maxw")) root.optInt("maxw", 0).takeIf { it > 0 } else null
        val quality = if (root.has("quality")) root.optInt("quality", 0).takeIf { it > 0 } else null
        val mode = if (root.has("mode")) CaptureMode.fromWire(root.optString("mode", "")) else null
        val display = if (root.has("display")) root.optString("display", "") else null
        val patch = SettingsPatch(fps, maxw, quality, mode, display?.takeIf { it.isNotEmpty() })
        return if (patch.isEmpty) null else patch
    }

    fun parseStats(root: JSONObject): StreamStats = StreamStats(
        fps = root.optDouble("fps", 0.0),
        mbps = root.optDouble("mbps", 0.0),
        quality = root.optInt("quality", 0),
        latencyMs = root.optInt("ms", 0),
        clients = root.optInt("clients", 0)
    )

    fun parseSettingsAck(root: JSONObject): SettingsAck {
        val ok = root.optBoolean("ok", false)
        val error = root.optString("error", "").takeIf { it.isNotEmpty() }
        val patch = parseSettingsPatch(root)
        return SettingsAck(ok, error, patch)
    }
}
