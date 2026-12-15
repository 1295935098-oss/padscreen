package com.padscreen.android

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import okhttp3.ConnectionPool
import okhttp3.OkHttpClient
import okhttp3.Request
import org.json.JSONObject
import java.io.IOException
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.Proxy
import java.net.Socket
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import javax.net.SocketFactory

/** Bind the service check AND the subsequent WebSocket to the USB source.
 * Never fall through to an HTTP proxy or reuse a socket opened on another route. */
private class UsbSocketFactory(private val link: UsbLink) : SocketFactory() {
    override fun createSocket(): Socket {
        val socket = Socket()
        try {
            socket.bind(InetSocketAddress(link.local, 0))
            return socket
        } catch (ex: Exception) {
            socket.close()
            throw ex
        }
    }

    private fun unsupported(): Socket = throw IOException("Expected a source-bound USB socket")
    override fun createSocket(host: String, port: Int) = unsupported()
    override fun createSocket(host: String, port: Int, local: InetAddress, localPort: Int) = unsupported()
    override fun createSocket(host: InetAddress, port: Int) = unsupported()
    override fun createSocket(host: InetAddress, port: Int, local: InetAddress, localPort: Int) = unsupported()
}

internal fun OkHttpClient.onWire(link: UsbLink?): OkHttpClient {
    val builder = newBuilder().proxy(Proxy.NO_PROXY).followRedirects(false)
        .followSslRedirects(false).retryOnConnectionFailure(false)
        .connectionPool(ConnectionPool(0, 1, TimeUnit.SECONDS))
    if (link != null) builder.socketFactory(UsbSocketFactory(link))
    return builder.build()
}

/** Only talks to PadScreen's unauthenticated info endpoint. No PIN is sent
 * during discovery. A plain open port, captive portal or redirect is not a match. */
object WiredDiscovery {
    private const val MAX_BODY = 8192L
    private const val PARALLEL = 16
    private val base = OkHttpClient.Builder()
        .connectTimeout(340, TimeUnit.MILLISECONDS)
        .readTimeout(800, TimeUnit.MILLISECONDS)
        .callTimeout(1250, TimeUnit.MILLISECONDS)
        .build()
    private val loopback = base.onWire(null)

    internal fun isPadScreen(json: String, port: Int): Boolean = runCatching {
        val root = JSONObject(json)
        val server = root.getJSONObject("server")
        root.getString("app") == "PadScreen" && root.getInt("protocol") == 1 &&
            server.getString("platform") == "windows" && server.getInt("port") == port &&
            root.getString("auth") == "pin" && root.getString("codec") == "jpeg" &&
            root.getJSONObject("endpoints").getString("websocket") == "/ws"
    }.getOrDefault(false)

    private fun matches(http: OkHttpClient, target: WiredTarget): Boolean = try {
        val req = Request.Builder()
            .url("http://" + target.host + ":" + target.port + "/api/info")
            .header("Accept", "application/json")
            .header("Connection", "close")
            .build()
        http.newCall(req).execute().use { response ->
            val body = response.body
            if (response.code != 200 || body == null ||
                body.contentLength() > MAX_BODY || body.source().request(MAX_BODY + 1)
            ) false else isPadScreen(body.source().readUtf8(), target.port)
        }
    } catch (_: Exception) {
        false
    }

    suspend fun links(): List<UsbLink> = withContext(Dispatchers.IO) { UsbLink.current() }

    suspend fun adb(port: Int): WiredTarget? = withContext(Dispatchers.IO) {
        val target = WiredTarget("127.0.0.1", port, null)
        target.takeIf { matches(loopback, it) }
    }

    /** Only the one USB downstream link, a maximum of 253 addresses, one PadScreen
     * service port. Stop scheduling on the first match, cancellation or detachment. */
    suspend fun tether(link: UsbLink, port: Int, previous: String): WiredTarget? =
        withContext(Dispatchers.IO) {
            if (!attached(link)) return@withContext null
            val http = base.onWire(link)
            val candidates = link.candidates(previous)
            // A stable DHCP lease needs only one request, without waiting for
            // unrelated candidate timeouts. Skip the previous IP if it just failed.
            val hasExactLease = link.containsPeer(previous)
            if (hasExactLease) {
                val last = WiredTarget(previous, port, link)
                if (matches(http, last) && attached(link)) return@withContext last
                if (!isActive || !attached(link)) return@withContext null
            }
            val found = AtomicReference<WiredTarget?>(null)
            val next = AtomicInteger(if (hasExactLease) 1 else 0)
            val detached = java.util.concurrent.atomic.AtomicBoolean(false)
            coroutineScope {
                repeat(minOf(PARALLEL, candidates.size)) {
                    launch(Dispatchers.IO) {
                        while (isActive && found.get() == null && !detached.get()) {
                            val index = next.getAndIncrement()
                            if (index >= candidates.size) break
                            if (index > 0 && index % PARALLEL == 0 && !attached(link)) {
                                detached.set(true)
                                break
                            }
                            val target = WiredTarget(candidates[index], port, link)
                            if (matches(http, target)) found.compareAndSet(null, target)
                        }
                    }
                }
            }
            found.get()?.takeIf { attached(link) }
        }

    private fun attached(link: UsbLink) = runCatching {
        NetworkInterface.getByInetAddress(link.local)?.name == link.name
    }.getOrDefault(false)

    /** A health check for an already paired target or a manually entered tether IP. */
    suspend fun confirm(target: WiredTarget): Boolean = withContext(Dispatchers.IO) {
        val link = target.link
        if (link == null) matches(loopback, target)
        else attached(link) && matches(base.onWire(link), target) && attached(link)
    }

    suspend fun rediscover(old: WiredTarget): WiredTarget? {
        if (old.link == null) return adb(old.port)
        val active = links()
        for (link in active) tether(link, old.port, old.host)?.let { return it }
        return null
    }
}
