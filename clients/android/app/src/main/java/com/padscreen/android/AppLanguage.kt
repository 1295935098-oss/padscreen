package com.padscreen.android

import android.content.Context
import android.widget.TextView
import androidx.appcompat.app.AlertDialog
import androidx.appcompat.app.AppCompatDelegate
import androidx.core.os.LocaleListCompat
import androidx.lifecycle.ViewModel

/** Transient form data survives Android's locale recreation, never process death. */
class ConnectionDraft : ViewModel() {
    var pin: String? = null
    var wasEditing = false
}

class StreamDraft : ViewModel() {
    var pending: StreamSettings? = null
}

fun TextView.bindLanguagePicker(owner: Context = context) {
    setOnClickListener {
        val tag = AppCompatDelegate.getApplicationLocales().get(0)?.toLanguageTag().orEmpty()
        val choices = listOf("", "zh-Hans", "en", "zh-Hant", "ar", "bn", "cs", "da", "de", "el", "es", "fa", "fi", "fr", "he", "hi", "hu", "id", "it", "ja", "ko", "ms", "nl", "pl", "pt", "pt-BR", "ro", "ru", "sv", "th", "fil", "tr", "uk", "vi")
        val code = when (tag) {
            "zh", "zh-CN", "zh-SG" -> "zh-Hans"
            "zh-TW", "zh-MO", "zh-HK" -> "zh-Hant"
            "tl" -> "fil"
            else -> tag
        }
        val current = choices.indexOf(code).takeIf { it >= 0 }
            ?: choices.indexOf(code.substringBefore('-')).coerceAtLeast(0)
        val labels = arrayOf(context.getString(R.string.lang_system),
            "简体中文",
            "English",
            "繁體中文",
            "العربية",
            "বাংলা",
            "Čeština",
            "Dansk",
            "Deutsch",
            "Ελληνικά",
            "Español",
            "فارسی",
            "Suomi",
            "Français",
            "עברית",
            "हिन्दी",
            "Magyar",
            "Bahasa Indonesia",
            "Italiano",
            "日本語",
            "한국어",
            "Bahasa Melayu",
            "Nederlands",
            "Polski",
            "Português (Portugal)",
            "Português (Brasil)",
            "Română",
            "Русский",
            "Svenska",
            "ไทย",
            "Filipino",
            "Türkçe",
            "Українська",
            "Tiếng Việt")
        // The settings sheet has a bottom-aligned window. Anchor this list
        // to the activity instead, with room for system bars on both edges.
        val picker = AlertDialog.Builder(owner)
            .setTitle(R.string.language)
            .setSingleChoiceItems(labels, -1) { dialog, index ->
                dialog.dismiss()
                if (index != current) {
                    AppCompatDelegate.setApplicationLocales(LocaleListCompat.forLanguageTags(choices[index]))
                }
            }
            .setNegativeButton(R.string.display_pick_cancel, null)
            .show()
        val metrics = owner.resources.displayMetrics
        val height = minOf((metrics.heightPixels * .76f).toInt(), (548 * metrics.density).toInt())
        picker.window?.setLayout(android.view.ViewGroup.LayoutParams.WRAP_CONTENT, height)
        val list = picker.listView
        list.setItemChecked(current, true)
        list.setSelectionFromTop((current - 3).coerceAtLeast(0), 0)
    }
}

fun WiredTarget.label(context: Context): String =
    context.getString(if (mode == WiredMode.ADB) R.string.wire_adb else R.string.wire_usb)

fun AddressParser.Problem.messageId() = when (this) {
    AddressParser.Problem.EMPTY -> R.string.error_host_empty
    AddressParser.Problem.INVALID -> R.string.error_host_invalid
    AddressParser.Problem.IPV6 -> R.string.error_ipv6
    AddressParser.Problem.PORT -> R.string.error_port
    AddressParser.Problem.MISSING_PORT -> R.string.error_missing_port
}

fun MonitorInfo.displayLabel(context: Context) =
    title(context.getString(R.string.screen_primary), context.getString(R.string.screen_virtual))

/** Windows v14 and v15 report these errors in the original wire language. */
fun Context.displayError(message: String): String = when (message) {
    "服务正在退出。" -> getString(R.string.server_quitting)
    "请稍候，上一项分辨率正在验证画面。" -> getString(R.string.server_verifying)
    "无法识别的显示模式。" -> getString(R.string.server_mode)
    "所选显示器已不可用，请刷新列表后重新选择。" -> getString(R.string.server_gone)
    "显示器主副屏状态已变化，请刷新后重试。" -> getString(R.string.server_changed)
    "只能更改已识别的 Parsec 虚拟副屏分辨率。" -> getString(R.string.server_not_virtual)
    "虚拟屏尺寸刚刚发生变化，请刷新列表后重新选择。" -> getString(R.string.server_size_changed)
    "当前虚拟屏在此刷新率下不支持这个尺寸。" -> getString(R.string.server_size_unavailable)
    "驱动拒绝了分辨率切换，原有设置已保留。" -> getString(R.string.server_driver_rejected)
    "未能验证屏幕分辨率，请刷新列表并检查 Windows 显示设置。" -> getString(R.string.server_unverified)
    "未确认新画面，已恢复原分辨率。" -> getString(R.string.server_restored)
    "未确认新画面，请检查 Windows 显示设置。" -> getString(R.string.server_rollback_failed)
    else -> message
}
