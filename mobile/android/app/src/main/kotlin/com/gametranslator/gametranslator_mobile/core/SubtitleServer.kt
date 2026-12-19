// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import java.io.ByteArrayOutputStream
import java.io.OutputStream
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.Locale
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledExecutorService
import java.util.concurrent.TimeUnit
import kotlin.math.max
import kotlin.math.min

/** Oyundaki altyazının ekrandaki yeri, kenarlara oranla (0–1). */
data class TextBox(val left: Double, val top: Double, val right: Double, val bottom: Double)

/** TV'de altyazının görünümü (Windows'taki SubtitleStyle ile aynı alanlar). */
data class SubtitleStyle(
    val fontSize: Int = 46,
    val bottomPercent: Int = 7,
    /** cover, above, below, fixed */
    val placement: String = "cover",
    val background: Int = 72,
    val bold: Boolean = false,
    /** white, yellow, cyan, green, orange */
    val textColor: String = "white",
    /** inApp, overlay (yalnız Android TV uygulaması kullanır) */
    val displayMode: String = "inApp",
    val stackPrevious: Boolean = true,
    /** Konuşmacı adı renkli: her konuşmacı kendi rengini alır (TV 1.0.9+). */
    val speakerColor: Boolean = false,
    /** "" standart yazı, "quicksand" uygulamaya gömülü GTA 6'ya yakın font (TV 1.0.9+). */
    val font: String = "",
    /** Ek alan kutusunun zemininin koyuluğu, yüzde (TV 1.0.12+). */
    val regionBackground: Int = 100,
    /** Ek alan yazısının boyu, kutuya göre seçilen boyun yüzdesi (70–150). */
    val regionScale: Int = 100,
    /** Ek alan yazısının rengi; "" altyazının rengi. */
    val regionColor: String = "",
)

/** Windows'taki SubtitleTextColors / SpeakerColors ile aynı renkler. */
object SubtitleColors {
    fun hex(color: String): String = when (color) {
        "yellow" -> "#FFE600"
        "cyan" -> "#38BDF8"
        "green" -> "#10B981"
        "orange" -> "#FF9F0A"
        else -> "#FFFFFF"
    }

    private val speakers = listOf("#FFD60A" to "yellow", "#64D2FF" to "cyan", "#FF9F0A" to "orange", "#30D158" to "green",
        "#FF7AB6" to null, "#C49BFF" to null)

    /** Yazı rengine karışmayan konuşmacı renkleri; ilki eski tek renkle aynıdır. */
    fun speakerPalette(textColor: String): List<String> = speakers.filter { it.second != textColor }.map { it.first }
}

/**
 * TV uygulamasının bağlandığı yerel Server-Sent Events sunucusu. `GET /events` akışında `subtitle`, `clear`, `style`,
 * `region`, `screen`, `phone`, `chat`, `menu`, `hints`, `speakers`, `profile` ve `ping` olaylarını yayınlar; `GET /hello`
 * ile TV telefonu ağda tanır. Windows'taki SubtitleServer.cs ile aynı protokol (yeni olayların çerçeveleri [EventFrames]).
 */
class SubtitleServer(private val port: Int = DEFAULT_PORT, private val pingIntervalMs: Long = 15000) {
    /** /obs adresinde sunulan sayfa; verilmediyse adres 404 döner. */
    @Volatile var overlayPage: ByteArray? = null

    /**
     * /ekran (ve /screen) adresinde sunulan ikinci ekran sayfası: TV uygulaması kurulamayan TV'lerde çeviri bir tabletin
     * ya da ikinci bir telefonun tarayıcısında büyük yazıyla gösterilir (Windows'taki /ekran ile aynı dosya).
     * Verilmediyse adres 404 döner. Sayfa /events akışına "viewer=obs" ile bağlanır; TV sayılmaz.
     */
    @Volatile var screenPage: ByteArray? = null

    /** Uygulamaya gömülü font (Quicksand Bold); TV style olayındaki fontUrl'den yükler. */
    @Volatile var fontFile: ByteArray? = null
        set(value) {
            field = value
            fontPath = value?.let(::fontPathOf) ?: ""
        }
    @Volatile private var fontPath: String = ""

    /**
     * Arapça altyazının gömülü fontu (Noto Naskh Arabic; seçilen font Arap harflerini içermeyebilir): verilince style
     * olayı `arabicFontUrl` alanında adresini taşır (Windows'taki gibi). Verilmediyse alan yazılmaz.
     */
    @Volatile var arabicFontFile: ByteArray? = null
        set(value) {
            field = value
            arabicFontPath = value?.let(::fontPathOf) ?: ""
        }
    @Volatile private var arabicFontPath: String = ""

    companion object {
        const val DEFAULT_PORT = 8787
        internal const val PING_FRAME = ": ping\n\nevent: ping\ndata: {}\n\n"
        /**
         * TV uygulaması yanıtta küçük harfle "gametranslator" arar. `active`: çeviri şu an çalışıyor; ağda başka bir
         * GameTranslator da açıksa (bilgisayardaki uygulama) TV uygulaması (1.0.6+) çeviri yapana bağlanır.
         */
        internal fun helloBody(active: Boolean) = "{\"active\":$active,\"app\":\"gametranslator\"}"

        internal fun jsonString(text: String): String {
            val out = StringBuilder(text.length + 2).append('"')
            for (c in text) when (c) {
                '"' -> out.append("\\\"")
                '\\' -> out.append("\\\\")
                '\n' -> out.append("\\n")
                '\r' -> out.append("\\r")
                '\t' -> out.append("\\t")
                else -> if (c < ' ') out.append(String.format(Locale.ROOT, "\\u%04x", c.code)) else out.append(c)
            }
            return out.append('"').toString()
        }

        /** Dört basamağa yuvarlanır, sondaki sıfırlar atılır (0.8750 → 0.875). */
        internal fun number(value: Double): String {
            val text = String.format(Locale.ROOT, "%.4f", min(1.0, max(0.0, value))).trimEnd('0').trimEnd('.')
            return if (text.isEmpty()) "0" else text
        }

        internal fun boxJson(b: TextBox) =
            "{\"bottom\":${number(b.bottom)},\"left\":${number(b.left)},\"right\":${number(b.right)},\"top\":${number(b.top)}}"

        internal fun frame(name: String, json: String) = "event: $name\ndata: $json\n\n"

        /** Font dosyasının sunucudaki adresi: içeriğin SHA-1'inin ilk 12 hanesi ("/font/0123456789ab.ttf"). */
        internal fun fontPathOf(data: ByteArray): String {
            val digest = java.security.MessageDigest.getInstance("SHA-1").digest(data)
            return "/font/" + digest.joinToString("") { "%02x".format(it) }.take(12) + ".ttf"
        }

        internal fun subtitleFrame(text: String, durationMs: Int, box: TextBox?, replaces: Boolean, at: Long): String {
            val json = StringBuilder("{\"at\":").append(at)
            if (box != null) json.append(",\"box\":").append(boxJson(box))
            json.append(",\"duration\":").append(durationMs)
            if (replaces) json.append(",\"replace\":true")
            // Oyunun altyazısının gerçek yeri: TV (1.0.5+) örtme yerleşiminde çeviriyi bu alana sığdırır, kara zemin
            // İngilizce kadar kalır. Eski TV uygulamaları bu alanı yok sayar.
            if (box != null) json.append(",\"source\":").append(boxJson(box))
            json.append(",\"text\":").append(jsonString(text)).append('}')
            return frame("subtitle", json.toString())
        }

        /**
         * Windows'taki StyleJson ile aynı alanlar. Örtmede çevirinin kendi zemini kapatılır (yalnız örtü kalır), önceki
         * satır da üstüne yığılmaz. fontUrl: gömülü fontun sunucudaki adresi (yoksa ""). arabicFontUrl: Arapça altyazının
         * gömülü fontunun adresi (Windows'taki gibi; null ise alan yazılmaz: Arapça font verilmemiş).
         */
        internal fun styleFrame(s: SubtitleStyle, fontUrl: String = "", arabicFontUrl: String? = null): String {
            val cover = s.placement == "cover"
            val palette = if (s.speakerColor) SubtitleColors.speakerPalette(s.textColor) else emptyList()
            val family = fontFamily(s.font)
            val json = StringBuilder("{")
            if (arabicFontUrl != null) json.append("\"arabicFontUrl\":").append(jsonString(arabicFontUrl)).append(',')
            json.append("\"background\":").append(if (cover) 0 else min(100, max(0, s.background)))
                .append(",\"bold\":").append(s.bold)
                .append(",\"bottomPercent\":").append(s.bottomPercent)
                .append(",\"color\":").append(jsonString(SubtitleColors.hex(s.textColor)))
                .append(",\"displayMode\":").append(jsonString(s.displayMode))
                .append(",\"fontFamily\":").append(jsonString(family ?: ""))
                .append(",\"fontSize\":").append(s.fontSize)
                .append(",\"fontUrl\":").append(jsonString(if (family == null) "" else fontUrl))
                .append(",\"placement\":").append(jsonString(s.placement))
                .append(",\"regionBackground\":").append(min(100, max(0, s.regionBackground)))
                .append(",\"regionColor\":").append(jsonString(if (s.regionColor.isEmpty()) "" else SubtitleColors.hex(s.regionColor)))
                .append(",\"regionScale\":").append(min(150, max(70, s.regionScale)))
                .append(",\"speakerColor\":").append(jsonString(palette.firstOrNull() ?: ""))
                .append(",\"speakerColors\":[").append(palette.joinToString(",") { jsonString(it) }).append(']')
                .append(",\"stackPrevious\":").append(s.stackPrevious && !cover)
                .append(",\"textColor\":").append(jsonString(s.textColor))
                .append('}')
            return frame("style", json.toString())
        }

        /** Ayardaki fontun TV'deki adı; null standart yazı. */
        internal fun fontFamily(font: String): String? = when (font.trim().lowercase(Locale.ROOT)) {
            "quicksand" -> "Quicksand"
            else -> null
        }

        internal fun regionFrame(id: String, text: String, box: TextBox?, lineHeight: Double?): String {
            val json = StringBuilder("{")
            if (box != null) json.append("\"box\":").append(boxJson(box)).append(',')
            json.append("\"id\":").append(jsonString(id))
            if (lineHeight != null) json.append(",\"line\":").append(number(lineHeight))
            json.append(",\"text\":").append(jsonString(text)).append('}')
            return frame("region", json.toString())
        }
    }

    private class Client(val socket: Socket, val viewer: Boolean, val appVersion: String?) {
        val out: OutputStream = socket.getOutputStream()
        val writeLock = Any()
        /** Menü yazılırken gelen son menü; eski menüler kuyrukta birikmez. */
        val pendingMenu = java.util.concurrent.atomic.AtomicReference<String?>(null)
        val menuBusy = java.util.concurrent.atomic.AtomicBoolean(false)
    }

    private val clients = CopyOnWriteArrayList<Client>()
    private var listener: ServerSocket? = null
    private var pingTimer: ScheduledExecutorService? = null
    private val workers = Executors.newCachedThreadPool { r -> Thread(r, "gt-subtitle-server").apply { isDaemon = true } }
    @Volatile private var lastStyle: SubtitleStyle? = null
    /**
     * Son gönderilen profil, ipucu ve konuşmacı rengi çerçeveleri: aynısı yeniden gönderilmez; profil ve renkler yeni
     * bağlanan ekrana da gider. [gate] altında okunur ve yazılır.
     */
    private var lastProfile: String? = null
    private var lastHints: String? = null
    private var lastSpeakers: String? = null
    private val gate = Any()
    /** Son gönderilen menü çerçevesi (null: menü kapalı); yeni bağlanan TV'ye de gönderilir. */
    @Volatile private var lastMenu: String? = null
    /** `GET` ile verilen dosyalar (menü görüntüleri): adres → içerik ve tür. */
    private val files = java.util.concurrent.ConcurrentHashMap<String, Pair<ByteArray, String>>()
    /** Menü görüntüleri, eklenme sırasıyla; en çok 400 tutulur. */
    private val imagePaths = ArrayDeque<String>()

    /** Çeviri şu an çalışıyor mu (/hello yanıtında TV'ye bildirilir). */
    @Volatile var active: Boolean = false

    /** Bağlı TV sayısı değişince çağrılır (sunucu iş parçacığında). */
    var onClientsChanged: ((Int) -> Unit)? = null

    val connectedClients: Int get() = clients.count { !it.viewer }

    /** Bağlı TV uygulamalarının sürümleri (`/events?app=`; bildirmeyen eski uygulama: null; OBS ve ikinci ekran sayılmaz). */
    val tvAppVersions: List<String?> get() = clients.filter { !it.viewer }.map { it.appVersion }

    /** Dinlenen port; başlamadıysa 0. */
    @Volatile var boundPort: Int = 0
        private set

    /** Sunucuyu başlatır ve dinlenen portu döner. Port doluysa rastgele bir port seçilir (TV zaten ağı tarar: yalnız 8787). */
    @Synchronized
    fun start(): Int {
        if (listener != null) return boundPort
        val server = try {
            ServerSocket().apply { reuseAddress = true; bind(InetSocketAddress(port)) }
        } catch (error: java.io.IOException) {
            ServerSocket(0)
        }
        listener = server
        boundPort = server.localPort
        workers.execute { acceptLoop(server) }
        pingTimer = Executors.newSingleThreadScheduledExecutor { r -> Thread(r, "gt-subtitle-ping").apply { isDaemon = true } }.also {
            it.scheduleAtFixedRate({ broadcast(PING_FRAME) }, pingIntervalMs, pingIntervalMs, TimeUnit.MILLISECONDS)
        }
        return boundPort
    }

    @Synchronized
    fun stop() {
        pingTimer?.shutdownNow()
        pingTimer = null
        try { listener?.close() } catch (_: java.io.IOException) {}
        listener = null
        active = false
        boundPort = 0
        val closing = clients.toList()
        clients.clear()
        for (client in closing) close(client.socket)
        onClientsChanged?.invoke(0)
    }

    fun sendSubtitle(text: String, durationMs: Int = 15000, box: TextBox? = null, replaces: Boolean = false) =
        broadcast(subtitleFrame(text, durationMs, box, replaces, System.currentTimeMillis()))

    fun clear() = broadcast(frame("clear", "{}"))

    fun sendStyle(style: SubtitleStyle) {
        lastStyle = style
        broadcast(currentStyleFrame(style))
    }

    private fun currentStyleFrame(style: SubtitleStyle) = styleFrame(style, fontPath, arabicFontPath.ifEmpty { null })

    /** Sürekli okunan ek alanın çevirisi (boş metin: o alanın kutusu kalkar). Ana altyazıya dokunmaz (TV 1.0.11+). */
    fun sendRegion(id: String, text: String, box: TextBox?, lineHeight: Double? = null) =
        broadcast(regionFrame(id, text, box, lineHeight))

    /** Bütün ek alan kutularını kaldırır. */
    fun clearRegions() = broadcast(frame("region-clear", "{}"))

    /** "Ekranı çevir" sonuçları (bkz. [EventFrames.screen]). TV öncekinin yerine bunları koyar. */
    fun sendScreen(items: List<EventFrames.ScreenItem>, durationMs: Int) = broadcast(EventFrames.screen(items, durationMs))

    /** TV'deki "ekranı çevir" çevirilerini kaldırır (altyazıya dokunmaz). */
    fun clearScreen() = broadcast(EventFrames.SCREEN_CLEAR)

    /** Telefon paneli (`phone` olayı, TV 1.0.21+; bkz. [EventFrames.phone]). [screen] null ise panel kalkar. */
    fun sendPhone(screen: TextBox?, pieces: List<EventFrames.PhonePanelPiece>, background: String? = null, foreground: String? = null,
        column: Boolean = false) = broadcast(EventFrames.phone(screen, pieces, background, foreground, column))

    /** Telefon bildirimi balonu (`chat` olayı; bkz. [EventFrames.chat]). Boş metin balonu kaldırır. */
    fun sendChat(sender: String?, text: String, box: TextBox?, background: String?, foreground: String?, lineHeight: Double? = null,
        avatar: String? = null, badge: String? = null) =
        broadcast(EventFrames.chat(sender, text, box, background, foreground, lineHeight, avatar, badge))

    /** Tuş ipuçlarının çevirileri (`hints` olayı). Aynı ipuçları yeniden gönderilmez. */
    fun sendHints(hints: List<ButtonHint>) {
        val frame = EventFrames.hints(hints)
        synchronized(gate) {
            if (frame == lastHints) return
            lastHints = frame
            broadcast(frame)
        }
    }

    /**
     * Konuşmacıların oyundaki renkleri (`speakers` olayı: ad → "rgb(…)"). Değişmediyse gönderilmez; yeni bağlanan ekrana da
     * gönderilir.
     */
    fun sendSpeakerColors(colors: Map<String, String>) {
        val frame = EventFrames.speakers(colors)
        synchronized(gate) {
            if (frame == lastSpeakers) return
            lastSpeakers = frame
            broadcast(frame)
        }
    }

    /**
     * Etkin oyun profili (`profile` olayı): kimliği (null: profil yok) ve alanları. Değişmediyse gönderilmez; yeni bağlanan
     * ekrana da gönderilir. Profili tanıyan TV sürümü için bkz. [EventFrames.supportsProfile] ve [tvAppVersions].
     */
    fun sendProfile(id: String?, areas: List<EventFrames.ProfileFrameArea>) {
        val frame = EventFrames.profile(id, areas)
        synchronized(gate) {
            if (frame == lastProfile) return
            lastProfile = frame
            broadcast(frame)
        }
    }

    /**
     * Oyun menüsünün çevirisi (`menu` olayı) yalnız TV'lere gider. Menü sık değişir: her TV'ye sırayla yazılır, yazma
     * sürerken gelenlerden yalnız sonuncusu gönderilir (eski menüler kuyrukta birikmez).
     */
    fun sendMenu(menu: EventFrames.MenuFrame) {
        val frame = EventFrames.menu(menu)
        lastMenu = frame
        sendMenuFrame(frame)
    }

    /** TV'deki menü çevirisini kaldırır. */
    fun clearMenu() {
        lastMenu = null
        sendMenuFrame(EventFrames.MENU_CLEAR)
    }

    /**
     * Menü görüntüsünü (PNG) `/menu/<özet>.png` adresinden verir ve adresi döner. Adres içerikten türer: aynı görüntü aynı
     * adreste kalır, TV önbellekten alır. Son 400 görüntü tutulur.
     */
    fun publishImage(png: ByteArray): String {
        val path = EventFrames.menuImagePath(png)
        synchronized(imagePaths) {
            if (!files.containsKey(path)) {
                files[path] = png to "image/png"
                imagePaths.addLast(path)
                while (imagePaths.size > 400) files.remove(imagePaths.removeFirst())
            }
        }
        return path
    }

    private fun sendMenuFrame(frame: String) {
        for (client in clients) if (!client.viewer) queueMenu(client, frame)
    }

    /** Çerçeveyi bekleyen menü yapar; bağlantıya yazan yoksa yazmayı başlatır. */
    private fun queueMenu(client: Client, frame: String) {
        client.pendingMenu.set(frame)
        if (client.menuBusy.compareAndSet(false, true)) workers.execute { pumpMenu(client) }
    }

    /** Bekleyen menü kalmayana dek yazar. Yazma hatası alan bağlantı kopmuş sayılır. */
    private fun pumpMenu(client: Client) {
        try {
            while (true) {
                val frame = client.pendingMenu.getAndSet(null) ?: break
                write(client, frame)
            }
        } catch (error: java.io.IOException) {
            client.menuBusy.set(false)
            remove(client)
            return
        }
        client.menuBusy.set(false)
        // Bayrak bırakılırken yeni menü geldiyse onu da yaz.
        if (client.pendingMenu.get() != null && client.menuBusy.compareAndSet(false, true)) workers.execute { pumpMenu(client) }
    }

    private fun acceptLoop(server: ServerSocket) {
        while (true) {
            val socket = try { server.accept() } catch (error: java.io.IOException) { return }
            workers.execute { serve(socket) }
        }
    }

    private fun serve(socket: Socket) {
        try {
            socket.keepAlive = true
            // Altyazı çerçeveleri küçüktür; Nagle beklemesi her satırı TV'ye geç ulaştırmasın.
            socket.tcpNoDelay = true
            socket.soTimeout = 10000
            val requestLine = readRequestLine(socket) ?: return close(socket)
            val parts = requestLine.split(' ')
            val method = parts.getOrElse(0) { "" }
            val target = parts.getOrElse(1) { "" }
            val path = target.substringBefore('?')
            when {
                method == "OPTIONS" -> respondAndClose(socket, "204 No Content", "")
                method == "GET" && path == "/events" -> openStream(socket, target.contains("viewer=obs"), EventFrames.appVersion(target))
                method == "GET" && path == "/hello" -> respondAndClose(socket, "200 OK", helloBody(active))
                method == "GET" && fontPath.isNotEmpty() && path == fontPath ->
                    fontFile?.let { respondFile(socket, it, "font/ttf") } ?: respondAndClose(socket, "404 Not Found", "")
                method == "GET" && arabicFontPath.isNotEmpty() && path == arabicFontPath ->
                    arabicFontFile?.let { respondFile(socket, it, "font/ttf") } ?: respondAndClose(socket, "404 Not Found", "")
                method == "GET" && files.containsKey(path) ->
                    files[path]?.let { respondFile(socket, it.first, it.second) } ?: respondAndClose(socket, "404 Not Found", "")
                method == "GET" && path == "/obs" -> overlayPage?.let { respondPage(socket, it) } ?: respondAndClose(socket, "404 Not Found", "")
                method == "GET" && (path == "/ekran" || path == "/screen") ->
                    screenPage?.let { respondPage(socket, it) } ?: respondAndClose(socket, "404 Not Found", "")
                else -> respondAndClose(socket, "404 Not Found", "")
            }
        } catch (error: java.io.IOException) {
            close(socket)
        }
    }

    /** Başlıkların sonuna (boş satır) kadar okur, ilk satırı döner. 64 KB'yi aşan istek kapatılır. */
    private fun readRequestLine(socket: Socket): String? {
        val input = socket.getInputStream()
        val head = ByteArrayOutputStream()
        val buffer = ByteArray(8192)
        while (head.size() < 65536) {
            val count = input.read(buffer)
            if (count <= 0) return null
            head.write(buffer, 0, count)
            val text = head.toString("US-ASCII")
            if (text.contains("\r\n\r\n")) return text.substringBefore("\r\n")
        }
        return null
    }

    /** Tarayıcıda ya da OBS'te açılan altyazı sayfaları (Windows'taki /obs ve /ekran ile aynı dosyalar). */
    private fun respondPage(socket: Socket, page: ByteArray) {
        val head = "HTTP/1.1 200 OK\r\nAccess-Control-Allow-Origin: *\r\nContent-Type: text/html; charset=utf-8\r\n" +
            "Cache-Control: no-cache\r\nContent-Length: ${page.size}\r\nConnection: close\r\n\r\n"
        socket.getOutputStream().apply { write(head.toByteArray(Charsets.US_ASCII)); write(page); flush() }
        close(socket)
    }

    private fun respondFile(socket: Socket, data: ByteArray, type: String) {
        val head = "HTTP/1.1 200 OK\r\nAccess-Control-Allow-Origin: *\r\nContent-Type: $type\r\n" +
            "Cache-Control: max-age=31536000\r\nContent-Length: ${data.size}\r\nConnection: close\r\n\r\n"
        socket.getOutputStream().apply { write(head.toByteArray(Charsets.US_ASCII)); write(data); flush() }
        close(socket)
    }

    private fun respondAndClose(socket: Socket, status: String, body: String) {
        val head = "HTTP/1.1 $status\r\nAccess-Control-Allow-Origin: *\r\nContent-Length: ${body.length}\r\nConnection: close\r\n\r\n$body"
        socket.getOutputStream().apply { write(head.toByteArray(Charsets.US_ASCII)); flush() }
        close(socket)
    }

    private fun openStream(socket: Socket, viewer: Boolean, appVersion: String? = null) {
        val head = StringBuilder()
            .append("HTTP/1.1 200 OK\r\n")
            .append("Content-Type: text/event-stream; charset=utf-8\r\n")
            .append("Cache-Control: no-cache\r\n")
            .append("Connection: keep-alive\r\n")
            .append("Access-Control-Allow-Origin: *\r\n\r\n")
            .append("retry: 2000\n\n")
        lastStyle?.let { head.append(currentStyleFrame(it)) }
        val client = Client(socket, viewer, if (viewer) null else appVersion)
        socket.soTimeout = 0
        // Profil ve konuşmacı renkleri yeni bağlanan ekrana da gider. Bağlantı aynı kilit altında listeye girer ki arada
        // gönderilen yeni profil kaçmasın; başlık yazılana dek bağlantıya başka çerçeve yazılmaz.
        synchronized(client.writeLock) {
            synchronized(gate) {
                lastProfile?.let { head.append(it) }
                lastSpeakers?.let { head.append(it) }
                clients.add(client)
            }
            try {
                write(client, head.toString())
            } catch (error: java.io.IOException) {
                remove(client)
                throw error
            }
        }
        onClientsChanged?.invoke(connectedClients)
        // Açık menü yeni bağlanan TV'de de görünsün.
        if (!viewer) lastMenu?.let { queueMenu(client, it) }
        // İstemci bağlantıyı kapattığında listeden çıkarılır.
        try {
            val input = socket.getInputStream()
            val buffer = ByteArray(1024)
            while (input.read(buffer) > 0) { /* gelen veri yok sayılır */ }
        } catch (_: java.io.IOException) {
        }
        remove(client)
    }

    private fun remove(client: Client) {
        if (!clients.remove(client)) return
        close(client.socket)
        onClientsChanged?.invoke(connectedClients)
    }

    /** Gönderim hatası alan bağlantı kopmuş sayılır ve listeden çıkarılır. */
    private fun broadcast(frame: String) {
        for (client in clients) {
            workers.execute {
                try { write(client, frame) } catch (error: java.io.IOException) { remove(client) }
            }
        }
    }

    private fun write(client: Client, text: String) {
        synchronized(client.writeLock) {
            client.out.write(text.toByteArray(Charsets.UTF_8))
            client.out.flush()
        }
    }

    private fun close(socket: Socket) {
        try { socket.close() } catch (_: java.io.IOException) {}
    }
}
