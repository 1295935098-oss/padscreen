# PadScreen Android 使用 release 构建时才需要；当前 APK 由 assembleDebug 产出，不开启混淆。
-keep class com.padscreen.android.** { *; }
