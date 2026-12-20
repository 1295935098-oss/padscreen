package com.padscreen.android

import java.net.Inet4Address
import java.net.InetAddress
import java.net.NetworkInterface

/** Only phone-side tether adapters. Ordinary Wi-Fi, Ethernet, cellular, VPN and bridges
 * are deliberately excluded, even when their subnet happens to be private. */
data class UsbLink private constructor(val name: String, val local: Inet4Address, val prefix: Int) {
    private val address = toInt(local)
    private val mask = -1 shl (32 - prefix)
    private val base = address and mask
    private val last = base or mask.inv()

    fun containsPeer(host: String): Boolean {
        val ip = literal(host) ?: return false
        return (ip and mask) == base && ip != address && ip != base && ip != last
    }

    /** DHCP can give the attached PC a different lease after a cable reconnect.
     * Try the cached address and the new subnet with the last host byte first. */
    fun candidates(previous: String): List<String> {
        val hint = literal(previous)?.let { base or (it and mask.inv()) }
        val found = linkedSetOf<String>()
        fun add(ip: Int) {
            if (ip in (base + 1) until last && ip != address) found.add(format(ip))
        }
        if (hint != null) add(hint)
        listOf(address + 1, address - 1, base + 1, base + 2, base + 100, base + 101, last - 1).forEach(::add)
        for (ip in (base + 1) until last) add(ip)
        return found.toList()
    }

    companion object {
        private val device = Regex("^(?:rndis|usb|ncm|usbnet|usb_rndis|rndis_usb|usb_ncm|ncm_usb)[0-9]{0,2}$")
        fun from(name: String, local: InetAddress, prefix: Int): UsbLink? {
            if (!device.matches(name.lowercase()) || local !is Inet4Address ||
                !local.isSiteLocalAddress || prefix !in 24..30
            ) return null
            val hostBits = (1 shl (32 - prefix)) - 1
            val id = toInt(local) and hostBits
            return if (id == 0 || id == hostBits) null else UsbLink(name, local, prefix)
        }

        /** No /proc/net or privileged tethering APIs. Run off the main thread. */
        fun current(): List<UsbLink> = runCatching {
            val all = NetworkInterface.getNetworkInterfaces()?.toList().orEmpty()
            all.flatMap { net ->
                runCatching {
                    if (!device.matches(net.name.lowercase()) || !net.isUp || net.isLoopback) emptyList()
                    else net.interfaceAddresses.mapNotNull { ip ->
                        from(net.name, ip.address, ip.networkPrefixLength.toInt())
                    }
                }.getOrDefault(emptyList())
            }.distinct().take(2)
        }.getOrDefault(emptyList())

        private fun toInt(ip: Inet4Address) =
            ip.address.fold(0) { value, byte -> (value shl 8) or (byte.toInt() and 255) }

        private fun literal(host: String): Int? {
            val parts = host.split('.')
            if (parts.size != 4) return null
            var value = 0
            for (part in parts) {
                val octet = part.toIntOrNull() ?: return null
                if (octet !in 0..255 || octet.toString() != part) return null
                value = (value shl 8) or octet
            }
            return value
        }

        private fun format(ip: Int) =
            (3 downTo 0).joinToString(".") { ((ip ushr (8 * it)) and 255).toString() }
    }
}

enum class WiredMode { TETHER, ADB }

/** A loopback tunnel and a tether lease never share remembered credentials. */
data class WiredTarget(val host: String, val port: Int, val link: UsbLink?) {
    val mode = if (link == null) WiredMode.ADB else WiredMode.TETHER
    init {
        require(port in 1..65535)
        require(if (link == null) host == "127.0.0.1" else link.containsPeer(host))
    }
    fun label(): String = if (mode == WiredMode.ADB) "USB · ADB" else "USB 共享"
}
