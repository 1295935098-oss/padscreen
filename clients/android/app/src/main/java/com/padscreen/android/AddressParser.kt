package com.padscreen.android

/**
 * 地址解析：接受 `192.168.1.8`、`192.168.1.8:8765`、
 * `http://192.168.1.8:8765`、`ws://192.168.1.8:8765/ws?pin=1234` 等写法。
 * 未显式给出端口时使用 [DEFAULT_PORT]（8765）。
 */
object AddressParser {

    const val DEFAULT_PORT = 8765

    data class Address(val host: String, val port: Int) {
        /** 用于界面展示：默认端口省略，IPv6 自动加方括号。 */
        val display: String
            get() {
                val hostPart = if (host.contains(':') && !host.startsWith("[")) "[$host]" else host
                return if (port == DEFAULT_PORT) hostPart else "$hostPart:$port"
            }

        /** 用于拼 `ws://host:port/ws`，IPv6 字面量需要方括号。 */
        val hostForUrl: String
            get() = if (host.contains(':') && !host.startsWith("[")) "[$host]" else host
    }

    enum class Problem { EMPTY, INVALID, IPV6, PORT, MISSING_PORT }

    sealed class Result {
        data class Ok(val address: Address) : Result()
        data class Invalid(val problem: Problem) : Result()
    }

    fun parse(rawHost: String, rawPort: String): Result {
        val hostText = rawHost.trim()
        if (hostText.isEmpty()) {
            return Result.Invalid(Problem.EMPTY)
        }

        var text = hostText
        val schemeIndex = text.indexOf("://")
        if (schemeIndex >= 0) text = text.substring(schemeIndex + 3)
        text = text.substringBefore('/').substringBefore('?').substringBefore('#').trim()
        if (text.isEmpty()) {
            return Result.Invalid(Problem.INVALID)
        }

        var host = text
        var embeddedPort: Int? = null

        if (text.startsWith("[")) {
            val end = text.indexOf(']')
            if (end <= 1) {
                return Result.Invalid(Problem.IPV6)
            }
            host = text.substring(1, end)
            val rest = text.substring(end + 1)
            if (rest.isNotEmpty()) {
                if (!rest.startsWith(":")) {
                    return Result.Invalid(Problem.IPV6)
                }
                val parsed = rest.substring(1).toIntOrNull()
                if (parsed == null || parsed !in 1..65535) {
                    return Result.Invalid(Problem.PORT)
                }
                embeddedPort = parsed
            }
            if (host.length > 45 || !IPV6_PATTERN.matches(host)) {
                return Result.Invalid(Problem.IPV6)
            }
        } else {
            val colon = text.lastIndexOf(':')
            if (colon >= 0) {
                val portPart = text.substring(colon + 1)
                if (portPart.isEmpty()) {
                    return Result.Invalid(Problem.MISSING_PORT)
                }
                if (portPart.all { it.isDigit() }) {
                    val parsed = portPart.toIntOrNull()
                    if (parsed == null || parsed !in 1..65535) {
                        return Result.Invalid(Problem.PORT)
                    }
                    embeddedPort = parsed
                    host = text.substring(0, colon)
                } else {
                    return Result.Invalid(Problem.IPV6)
                }
            }
            if (host.isEmpty()) {
                return Result.Invalid(Problem.EMPTY)
            }
            if (host.contains(':')) {
                return Result.Invalid(Problem.IPV6)
            }
            if (host.length > 253 || !HOST_PATTERN.matches(host)) {
                return Result.Invalid(Problem.INVALID)
            }
        }

        val port = embeddedPort ?: parsePortField(rawPort)
        if (port == null) {
            return Result.Invalid(Problem.PORT)
        }
        return Result.Ok(Address(host, port))
    }

    private fun parsePortField(raw: String): Int? {
        val text = raw.trim()
        if (text.isEmpty()) return DEFAULT_PORT
        val value = text.toIntOrNull() ?: return null
        if (value !in 1..65535) return null
        return value
    }

    private val HOST_PATTERN = Regex("^[A-Za-z0-9](?:[A-Za-z0-9._-]{0,251}[A-Za-z0-9])?$")
    private val IPV6_PATTERN = Regex("^[0-9A-Fa-f:.]{2,45}$")
}
