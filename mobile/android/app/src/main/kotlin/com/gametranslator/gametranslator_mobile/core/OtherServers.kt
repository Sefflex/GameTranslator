// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import java.net.InetSocketAddress
import java.net.Socket
import java.util.concurrent.Callable
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit

/**
 * Ağdaki başka GameTranslator altyazı sunucuları (çoğu zaman açık duran bilgisayar uygulaması). TV uygulaması ağı
 * tarayıp ilk bulduğu sunucuya bağlanır; bilgisayardaki uygulama açıksa TV ona bağlanır ve telefonun çevirisi TV'ye
 * hiç gitmez (TV uygulaması 1.0.6'dan itibaren çeviri yapanı seçer). Telefon bunu görüp kullanıcıya söyler.
 */
object OtherServers {
    /** [host]:[port] bir GameTranslator sunucusu mu (`/hello` yanıtına bakılır). Ulaşılamıyorsa false. */
    fun isServer(host: String, port: Int = SubtitleServer.DEFAULT_PORT, timeoutMs: Int = 700): Boolean {
        val socket = Socket()
        return try {
            socket.connect(InetSocketAddress(host, port), timeoutMs)
            socket.soTimeout = timeoutMs
            socket.getOutputStream().apply {
                write("GET /hello HTTP/1.1\r\nHost: $host:$port\r\nConnection: close\r\n\r\n".toByteArray(Charsets.US_ASCII))
                flush()
            }
            val buffer = ByteArray(1024)
            val text = StringBuilder()
            val input = socket.getInputStream()
            while (text.length < 2048) {
                val count = input.read(buffer)
                if (count <= 0) break
                text.append(String(buffer, 0, count, Charsets.US_ASCII))
            }
            val body = text.toString().lowercase()
            body.startsWith("http/1.1 200") && (body.contains("gametranslator") || body.contains("couchsubs"))
        } catch (error: Exception) {
            false
        } finally {
            runCatching { socket.close() }
        }
    }

    /**
     * [own] adresinin /24 ağında, kendisi dışındaki ilk GameTranslator sunucusunun adresi; yoksa null. Bloklar
     * (en çok birkaç saniye). [probe] testte değiştirilir.
     */
    fun find(own: String, probe: (String) -> Boolean = { isServer(it) }): String? {
        val parts = own.split('.')
        if (parts.size != 4 || parts.any { it.toIntOrNull() == null }) return null
        val prefix = parts.take(3).joinToString(".") + "."
        val pool = Executors.newFixedThreadPool(32) { r -> Thread(r, "gt-server-scan").apply { isDaemon = true } }
        try {
            val tasks = (1..254).map { prefix + it }.filter { it != own }
                .map { host -> pool.submit(Callable { if (probe(host)) host else null }) }
            return tasks.firstNotNullOfOrNull { runCatching { it.get(15, TimeUnit.SECONDS) }.getOrNull() }
        } finally {
            pool.shutdownNow()
        }
    }
}
