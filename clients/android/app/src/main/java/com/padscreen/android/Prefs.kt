package com.padscreen.android

import android.content.Context
import android.content.SharedPreferences

/** 连接参数与推流设置的本地持久化（SharedPreferences 明文，仅保存局域网连接便利信息）。 */
class Prefs(context: Context) {

    private val prefs: SharedPreferences =
        context.applicationContext.getSharedPreferences(NAME, Context.MODE_PRIVATE)

    var host: String
        get() = prefs.getString(KEY_HOST, "") ?: ""
        set(value) {
            prefs.edit().putString(KEY_HOST, value).apply()
        }

    var port: Int
        get() = prefs.getInt(KEY_PORT, AddressParser.DEFAULT_PORT)
        set(value) {
            prefs.edit().putInt(KEY_PORT, value).apply()
        }

    var pin: String
        get() = prefs.getString(KEY_PIN, "") ?: ""
        set(value) {
            prefs.edit().putString(KEY_PIN, value).apply()
        }

    // Wi-Fi, USB tether and ADB are separate trust decisions. Never take a PIN
    // entered for one transport and try it against the other two.
    var lastWired: Boolean
        get() = prefs.getBoolean("wired.last", false)
        set(value) { prefs.edit().putBoolean("wired.last", value).apply() }

    var rememberWired: Boolean
        get() = prefs.getBoolean("wired.remember", true)
        set(value) {
            val edit = prefs.edit().putBoolean("wired.remember", value)
            if (!value) WiredMode.values().forEach {
                edit.remove("wired.pin." + it.name).remove("wired.pinPort." + it.name)
            }
            edit.apply()
        }

    var tetherHost: String
        get() = prefs.getString("wired.lease", "").orEmpty()
        set(value) { prefs.edit().putString("wired.lease", value).apply() }

    var wiredPort: Int
        get() = prefs.getInt("wired.port", AddressParser.DEFAULT_PORT).takeIf { it in 1..65535 }
            ?: AddressParser.DEFAULT_PORT
        set(value) { prefs.edit().putInt("wired.port", value).apply() }

    fun wiredPin(mode: WiredMode, port: Int): String {
        if (!rememberWired || prefs.getInt("wired.pinPort." + mode.name, 0) != port) return ""
        return prefs.getString("wired.pin." + mode.name, "").orEmpty()
    }

    fun rememberWire(target: WiredTarget, pin: String, remember: Boolean) {
        val edit = prefs.edit().putBoolean("wired.last", true).putInt("wired.port", target.port)
        if (target.link != null) edit.putString("wired.lease", target.host)
        val key = "wired.pin." + target.mode.name
        val portKey = "wired.pinPort." + target.mode.name
        if (remember && rememberWired) edit.putString(key, pin).putInt(portKey, target.port)
        else edit.remove(key).remove(portKey)
        edit.apply()
    }

    fun forgetWire(mode: WiredMode) {
        prefs.edit().remove("wired.pin." + mode.name).remove("wired.pinPort." + mode.name).apply()
    }

    var touchMode: TouchMode
        get() = TouchMode.fromSaved(prefs.getString(KEY_TOUCH_MODE, null))
        set(value) {
            prefs.edit().putString(KEY_TOUCH_MODE, value.name).apply()
        }

    var settings: StreamSettings
        get() = StreamSettings(
            fps = StreamSettings.nearestFps(prefs.getInt(KEY_FPS, 30)),
            maxw = StreamSettings.nearestMaxw(prefs.getInt(KEY_MAXW, 1920)),
            quality = StreamSettings.clampQuality(prefs.getInt(KEY_QUALITY, StreamSettings.DEFAULT_QUALITY)),
            mode = CaptureMode.fromWire(prefs.getString(KEY_MODE, CaptureMode.MIRROR.wire)),
            display = prefs.getString(KEY_DISPLAY, "") ?: ""
        )
        set(value) {
            prefs.edit()
                .putInt(KEY_FPS, value.fps)
                .putInt(KEY_MAXW, value.maxw)
                .putInt(KEY_QUALITY, value.quality)
                .putString(KEY_MODE, value.mode.wire)
                .putString(KEY_DISPLAY, value.display)
                .apply()
        }

    private companion object {
        const val NAME = "padscreen"
        const val KEY_HOST = "host"
        const val KEY_PORT = "port"
        const val KEY_PIN = "pin"
        const val KEY_TOUCH_MODE = "touchMode"
        const val KEY_FPS = "settings.fps"
        const val KEY_MAXW = "settings.maxw"
        const val KEY_QUALITY = "settings.quality"
        const val KEY_MODE = "settings.mode"
        const val KEY_DISPLAY = "settings.display"
    }
}
