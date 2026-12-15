package com.padscreen.android

import kotlinx.coroutines.runBlocking
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import org.junit.Assert.*
import org.junit.Test
import java.net.InetAddress
import java.net.Inet4Address
import java.net.NetworkInterface
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

class WiredTest {
    private fun link(name: String = "rndis0", ip: String = "192.168.42.129", prefix: Int = 24) =
        UsbLink.from(name, InetAddress.getByName(ip), prefix)

    private fun info(port: Int) =
        """{"app":"PadScreen","version":"1.0.10","protocol":1,"server":{"platform":"windows","port":$port},"codec":"jpeg","auth":"pin","endpoints":{"websocket":"/ws"}}"""

    @Test fun deviceNamesAndUnknownAdapters() {
        listOf("rndis0", "usb0", "usb1", "ncm0", "RNDIS", "usbnet0", "usb_rndis0").forEach {
            assertNotNull(it, link(it))
        }
        listOf("wlan0", "wlan1", "p2p0", "eth0", "rmnet0", "rndis0.1", "lo", "tun0", "wlan-usb0", "dummy0", "bt-pan").forEach {
            assertNull(it, link(it))
        }
    }

    @Test fun refusesPublicLoopbackOverlargeAndInvalidAddresses() {
        listOf("127.0.0.1", "::1", "0.0.0.0", "169.254.3.1", "192.0.2.1",
            "192.168.4.0", "192.168.4.255", "172.32.8.1").forEach { assertNull(it, link(ip = it)) }
        listOf(0, 8, 16, 23, 31, 32).forEach { assertNull(link(prefix = it)) }
    }

    @Test fun aDhcpLeaseOnAnyUsablePeerCanBeFound() {
        for (prefix in 24..30) {
            val local = link(prefix = prefix)!!
            val candidates = local.candidates("")
            assertEquals((1 shl (32 - prefix)) - 3, candidates.size)
            assertTrue(candidates.all { local.containsPeer(it) })
            assertEquals(candidates.size, candidates.toSet().size)
            assertFalse("192.168.42.129" in candidates)
            assertFalse("192.168.42.255" in candidates)
            assertFalse("192.168.42.0" in candidates)
        }
    }

    @Test fun privateClassAndOctetBoundaries() {
        listOf("10.0.0.254", "172.16.0.1", "172.31.255.254", "192.168.255.254").forEach { ip ->
            val local = link(ip = ip)!!
            assertEquals(253, local.candidates(ip).size)
            assertFalse(local.containsPeer(ip))
        }
        val point = link("ncm0", "10.0.5.253", 30)!!
        assertEquals(listOf("10.0.5.254"), point.candidates("10.0.4.1"))
    }

    @Test fun changedLeasePrefersHintButStaysOnNewUsbSubnet() {
        val local = link(ip = "192.168.230.211")!!
        assertEquals("192.168.230.6", local.candidates("192.168.230.6").first())
        val changed = local.candidates("192.168.41.176")
        assertEquals("192.168.230.176", changed.first())
        assertFalse("192.168.41.176" in changed)
        assertTrue("192.168.230.11" in changed)
        assertEquals(253, local.candidates("wrong.address").size)
    }

    @Test fun neverTreatsArbitraryHostsAsTrustedWire() {
        val local = link()!!
        listOf("localhost", "192.168.42.129", "192.168.42.1/24", "192.168.42.001", "192.168.42.1?pin=0",
            "+192.168.42.1", "192.168.43.111", "127.0.0.1").forEach {
            assertTrue(runCatching { WiredTarget(it, 8765, local) }.isFailure)
        }
        assertTrue(runCatching { WiredTarget("192.168.1.2", 8765, null) }.isFailure)
        assertTrue(runCatching { WiredTarget("127.0.0.1", 0, null) }.isFailure)
        assertTrue(runCatching { WiredTarget("127.0.0.1", 65536, null) }.isFailure)
        assertEquals(WiredMode.ADB, WiredTarget("127.0.0.1", 8765, null).mode)
        assertEquals(WiredMode.TETHER, WiredTarget("192.168.42.3", 4444, local).mode)
    }

    @Test fun recognizesOnlyExpectedProtocol() {
        val valid = info(8765)
        assertTrue(WiredDiscovery.isPadScreen(valid, 8765))
        listOf("{}", "not json", valid.replace("PadScreen", "different"),
            valid.replace("windows", "ios"), valid.replace("jpeg", "png"),
            valid.replace("pin", "none"), valid.replace("/ws", "/other"),
            valid.replace("protocol\":1", "protocol\":2"), info(8766)).forEach {
            assertFalse(it, WiredDiscovery.isPadScreen(it, 8765))
        }
    }

    @Test fun realLocalHttpAndCustomPortWithoutPin() = runBlocking {
        MockWebServer().use { server ->
            server.start(InetAddress.getByName("127.0.0.1"), 0)
            val port = server.port
            server.enqueue(MockResponse().setBody(info(port)))
            val match = WiredDiscovery.adb(port)!!
            assertEquals("127.0.0.1", match.host)
            assertEquals(port, match.port)
            val req = server.takeRequest()
            assertEquals("/api/info", req.path)
            assertNull(req.getHeader("Authorization"))
            assertEquals(0L, req.bodySize)
            server.enqueue(MockResponse().setBody(info(port)))
            assertEquals(match, WiredDiscovery.rediscover(match))
        }
    }

    @Test fun rejectsRedirectsOversizeAndCaptivePortals() = runBlocking {
        MockWebServer().use { server ->
            server.start(InetAddress.getByName("127.0.0.1"), 0)
            val port = server.port
            server.enqueue(MockResponse().setResponseCode(302).setHeader("Location", "/login"))
            server.enqueue(MockResponse().setResponseCode(401).setBody(info(port)))
            server.enqueue(MockResponse().setBody("<html>login</html>"))
            server.enqueue(MockResponse().setBody(info(port) + " ".repeat(8200)))
            server.enqueue(MockResponse().setChunkedBody(info(port) + " ".repeat(8200), 2048))
            repeat(5) { assertNull(WiredDiscovery.adb(port)) }
            assertEquals(5, server.requestCount)
        }
    }

    @Test fun normalManualAddressesStillAccepted() {
        val a = AddressParser.parse("192.168.0.75:8999", "8765") as AddressParser.Result.Ok
        assertEquals("192.168.0.75", a.address.host)
        assertEquals(8999, a.address.port)
        assertEquals("127.0.0.1", (AddressParser.parse("127.0.0.1","8765") as AddressParser.Result.Ok).address.host)
    }

    // Test only. Substitute the isolated loopback adapter for the real downstream
    // link. Production enumeration rejects loopback and never sees this fixture.
    private fun syntheticUsb(): UsbLink {
        val local = InetAddress.getByName("127.0.0.1") as Inet4Address
        return link()!!.copy(name = NetworkInterface.getByInetAddress(local).name, local = local, prefix = 29)
    }

    @Test fun rememberedLeaseIsConfirmedBeforeAnyOtherPeer() = runBlocking {
        val usb = syntheticUsb()
        MockWebServer().use { server ->
            server.start(InetAddress.getByName("127.0.0.4"), 0)
            server.enqueue(MockResponse().setBody(info(server.port)))
            val peer = WiredDiscovery.tether(usb, server.port, "127.0.0.4")
            assertEquals(WiredTarget("127.0.0.4", server.port, usb), peer)
            assertEquals(1, server.requestCount)
            assertEquals("/api/info", server.takeRequest().path)
        }
    }

    @Test fun discoveryAndFrameConnectionUseSameBoundLink() = runBlocking {
        val usb = syntheticUsb()
        MockWebServer().use { server ->
            server.start(InetAddress.getByName("127.0.0.6"), 0)
            server.enqueue(MockResponse().setBody(info(server.port)))
            val match = WiredDiscovery.tether(usb, server.port, "127.0.0.3")!!
            assertEquals("127.0.0.6", match.host)
            assertEquals(WiredMode.TETHER, match.mode)
            assertEquals("/api/info", server.takeRequest().path)
            val hello = CountDownLatch(1)
            server.enqueue(MockResponse().withWebSocketUpgrade(object : WebSocketListener() {
                override fun onOpen(webSocket: WebSocket, response: okhttp3.Response) {
                    webSocket.send("hello")
                }
            }))
            val ws = OkHttpClient().onWire(match.link).newWebSocket(
                Request.Builder().url("ws://" + match.host + ":" + match.port + "/ws").build(),
                object : WebSocketListener() {
                    override fun onMessage(webSocket: WebSocket, text: String) {
                        if (text == "hello") hello.countDown()
                    }
                }
            )
            try {
                assertTrue(hello.await(5, TimeUnit.SECONDS))
                assertEquals("/ws", server.takeRequest().path)
            } finally { ws.cancel() }
        }
    }

    @Test fun unpluggedTetherDoesNotFallBackToOtherNetworks() = runBlocking {
        val link = syntheticUsb().copy(name = "disconnected_test_adapter")
        MockWebServer().use { server ->
            server.start(InetAddress.getByName("127.0.0.2"), 0)
            server.enqueue(MockResponse().setBody(info(server.port)))
            val old = WiredTarget("127.0.0.2", server.port, link)
            assertFalse(WiredDiscovery.confirm(old))
            assertNull(WiredDiscovery.tether(link, server.port, old.host))
            assertEquals(0, server.requestCount)
        }
    }
}
