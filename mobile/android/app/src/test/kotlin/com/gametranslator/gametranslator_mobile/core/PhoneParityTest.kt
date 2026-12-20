// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.Locale

/**
 * Telefon alt sisteminin Windows'la (C#) birebir aynı sonucu verdiğinin denemesi (Mac: PhoneParityTests.swift).
 * Vektörler windows/tools/PhoneVectors ile Windows kodundan üretilir (phone-vectors.json): sentetik kareler çizim
 * komutlarıyla, sahte yazı tanımanın okumaları betikle verilir; kareler, okuyucuya giden görüntüler (boy ve özet) ve
 * bütün çıktılar karşılaştırılır.
 */
class PhoneParityTest {
    /** Sahte yazı tanıma: betikteki okumaları sırayla verir, gelen görüntülerin boyunu ve özetini yazar. */
    private class ScriptReader : RegionReader {
        var script: List<List<TextLine>> = emptyList()
        var next = 0
        val calls = ArrayList<String>()

        fun begin(script: List<List<TextLine>>) {
            this.script = script
            next = 0
            calls.clear()
        }

        override fun read(image: PixelImage): RegionReading {
            calls.add("${image.width}x${image.height} ${hash(image)}")
            val lines = if (next < script.size) script[next] else emptyList()
            next++
            return RegionReading(lines)
        }
    }

    // Kareler

    @Test
    fun framesAreRebuiltExactly() {
        for (frame in objects(vectors.getJSONArray("frames"))) {
            val id = frame.getString("id")
            assertEquals("kare $id aynı çizilmedi", frame.getString("hash"), hash(frames.getValue(id)))
        }
    }

    @Test
    fun phoneScreenSearchAndMeasures() {
        for (entry in objects(vectors.getJSONArray("screens"))) {
            val id = entry.getString("frame")
            val image = frames.getValue(id)
            val search = PhoneScreen.search(image, trace = true)
            assertEquals("$id: ekran", describe(box(entry.opt("screen"))), describe(search.screen))
            assertEquals(id, search.screen, PhoneScreen.find(image))
            assertEquals("$id: eleme nedeni", string(entry.opt("rejection")), search.rejection)
            assertEquals("$id: iz", strings(entry.getJSONArray("trace")), search.trace)
            for (metric in objects(entry.getJSONArray("metrics"))) {
                val box = box(metric.get("box"))!!
                val label = "$id ${describe(box)}"
                assertEquals(label, metric.getInt("medianLuma"), PhoneScreen.medianLuma(image, box))
                assertEquals(label, double(metric.get("screenShare")), PhoneScreen.screenShare(image, box), 0.0)
                assertEquals(label, metric.getBoolean("stillThere"), PhoneScreen.stillThere(image, box))
                assertEquals(label, double(metric.get("textRowShare")), PhoneScreen.textRowShare(image, box), 0.0)
                val stats = PhoneScreen.uiStats(image, box)
                val expected = metric.getJSONArray("uiStats")
                assertEquals(label, expected.getInt(0), stats.median)
                assertEquals(label, double(expected.get(1)), stats.background, 0.0)
                assertEquals(label, double(expected.get(2)), stats.ink, 0.0)
                assertEquals(label, metric.getBoolean("looksLikeUi"), PhoneScreen.looksLikeUi(image, box))
                assertEquals(label, double(metric.get("angle")), PhoneTilt.angle(image, box), 0.0)
                val signature = RegionSignature.of(image, box).joinToString("") { String.format(Locale.ROOT, "%02x", it) }
                assertEquals(label, metric.getString("signature"), signature)
                assertEquals(label, metric.getString("stretchedHash"), hash(PhoneTilt.stretched(image.area(box))))
            }
            for (item in objects(entry.getJSONArray("darkOnLight"))) {
                assertEquals("$id koyu yazı", item.getBoolean("value"), PhoneScreen.darkOnLight(image, box(item.get("box"))!!))
            }
            for (item in objects(entry.getJSONArray("colors"))) {
                val colors = PhoneColors.measure(image, box(item.get("box"))!!)
                assertEquals("$id zemin rengi", item.getString("bg"), colors.background)
                assertEquals("$id yazı rengi", item.getString("fg"), colors.foreground)
            }
        }
        for (item in objects(vectors.getJSONArray("phoneShaped"))) {
            assertEquals(item.toString(), item.getBoolean("value"), PhoneScreen.phoneShaped(box(item.get("box"))!!, item.getInt("w"), item.getInt("h")))
        }
        for (item in objects(vectors.getJSONArray("warmWhite"))) {
            val c = item.getJSONArray("rgb")
            assertEquals(c.toString(), item.getBoolean("value"), PhoneScreen.warmWhite(c.getInt(0), c.getInt(1), c.getInt(2)))
        }
    }

    @Test
    fun phoneVisionHelpers() {
        val reader = ScriptReader()
        val phone = GtaPhoneReader(reader)
        for (item in objects(vectors.getJSONArray("readers"))) {
            reader.begin(listOf(lines(item.get("lines"))))
            val area = item.get("area")
            val result = phone.readLines(frames.getValue(item.getString("frame")), rect(area), darkest = item.getBoolean("darkest"))
            assertEquals("okuyucuya giden görüntü $area", calls(item.get("calls")), reader.calls)
            assertEquals("$area", describeOcr(ocr(item.get("result"))), describeOcr(result))
        }
        for (item in objects(vectors.getJSONArray("visualLines"))) {
            assertEquals(describeOcr(ocr(item.get("result"))), describeOcr(GtaPhoneReader.visualLines(ocr(item.get("lines")))))
        }
        for (item in objects(vectors.getJSONArray("pixelRects"))) {
            val a = rect(item.get("a"))
            val b = rect(item.get("b"))
            assertEquals(rect(item.get("union")), PixelRect.union(a, b))
            assertEquals(item.getBoolean("overlaps"), a.overlaps(b))
            assertEquals(item.getInt("midY"), a.midY)
            assertEquals(doubles(item.getJSONArray("fraction")), a.fraction(1920, 1080))
            assertEquals(doubles(item.getJSONArray("fraction2")), b.fraction(333, 777))
            assertEquals(box(item.get("textBox")), a.textBox(640, 360))
        }
        for (item in objects(vectors.getJSONArray("rgb"))) {
            val c = item.getJSONArray("rgb")
            val color = Rgb(c.getInt(0), c.getInt(1), c.getInt(2))
            assertEquals(item.getInt("low"), color.low)
            assertEquals(item.getInt("high"), color.high)
            assertEquals(item.getInt("sum"), color.sum)
            assertEquals(item.getString("hex"), color.hex)
            assertEquals(item.getInt("distance"), Rgb.distance(color, Rgb(100, 100, 100)))
        }
        val median = GtaPhoneVision.median(listOf(Rgb(1, 200, 30), Rgb(5, 100, 31), Rgb(3, 150, 2), Rgb(9, 9, 9)))
        assertEquals(ints(vectors.getJSONArray("rgbMedian")), listOf(median.r, median.g, median.b))
        for (item in objects(vectors.getJSONArray("px"))) {
            val p = GtaPhoneVision.px(frames.getValue("chat"), item.getInt("x"), item.getInt("y"))
            assertEquals(ints(item.getJSONArray("rgb")), listOf(p.r, p.g, p.b))
        }
    }

    @Test
    fun phonePiecesSplit() {
        val splits = objects(vectors.getJSONArray("splits"))
        assertTrue(splits.size > 20)
        for (item in splits) {
            assertEquals(item.getString("name"), pieces(item.get("pieces")), describe(PhonePieces.split(lines(item.get("lines")))))
        }
        for (item in objects(vectors.getJSONArray("screenAreas"))) {
            assertEquals(item.getString("name"), describe(box(item.opt("area"))), describe(GamePhone.screenArea(lines(item.get("lines")))))
        }
        for (item in objects(vectors.getJSONArray("nameLists"))) {
            assertEquals(item.getString("t"), item.getBoolean("value"), PhonePieces.isNameList(item.getString("t")))
        }
        for (item in objects(vectors.getJSONArray("places"))) {
            assertEquals(item.getString("t"), item.getBoolean("value"), PhonePieces.isPlace(item.getString("t")))
        }
        for (item in objects(vectors.getJSONArray("trailingIcons"))) {
            assertEquals(item.getString("t"), item.getString("value"), PhonePieces.withoutTrailingIcon(item.getString("t")))
        }
        for (item in objects(vectors.getJSONArray("withoutIcon"))) {
            val line = lines(item.get("in"))[0]
            val expected = lines(item.get("out"))[0]
            val result = PhonePieces.withoutIcon(line)
            assertEquals(line.text, expected.text, result.text)
            assertEquals(line.text, describe(expected.box), describe(result.box))
        }
    }

    /** Gerçek oyun karelerinin okumaları (gta6-phone-frames.json) ekran yeri vektörlerinde aynen yer alır. */
    @Test
    fun realFramesAreCoveredByScreenAreaVectors() {
        val real = JSONArray(resource("/gta6-phone-frames.json"))
        val byName = objects(vectors.getJSONArray("screenAreas")).associateBy { it.getString("name") }
        assertTrue(real.length() > 0)
        for (frame in objects(real)) {
            val id = frame.getString("frame")
            val vector = byName[id] ?: throw AssertionError("$id ekran yeri vektörlerinde yok")
            val expected = objects(frame.getJSONArray("lines")).map { TextLine(it.getString("text"), box(it.get("box"))) }
            assertEquals(id, expected, lines(vector.get("lines")))
            assertEquals(id, describe(box(vector.opt("area"))), describe(GamePhone.screenArea(expected)))
        }
    }

    @Test
    fun phoneSessions() {
        val reader = ScriptReader()
        for (session in objects(vectors.getJSONArray("sessions"))) {
            val name = session.getString("name")
            val phone = PhoneSession(reader)
            for ((index, step) in objects(session.getJSONArray("steps")).withIndex()) {
                val label = "$name #${index + 1} (${step.getString("frame")})"
                val image = frames.getValue(step.getString("frame"))
                reader.begin(objectsOrArrays(step.getJSONArray("script")).map { lines(it) })
                val known = step.opt("known")
                if (known is JSONArray) {
                    val set = strings(known).toSet()
                    phone.known = { it in set }
                } else {
                    phone.known = null
                }
                val found = step.opt("found")
                val result = if (found == "find") phone.step(image) else phone.step(image, box(found))
                assertEquals(label, step.getString("change"), result.change.raw)
                assertEquals("$label: okuyucuya giden görüntüler", calls(step.get("calls")), reader.calls)
                assertEquals(label, string(step.opt("note")), phone.note)
                assertEquals(label, describe(box(step.opt("candidate"))), describe(phone.candidate))
                assertEquals(label, step.getBoolean("isOpen"), phone.isOpen)
                val view = step.opt("view")
                if (view is JSONObject) {
                    assertEquals(label, describe(box(view.opt("screen"))), describe(result.view?.screen))
                    assertEquals(label, pieces(view.get("pieces")), describe(result.view?.pieces ?: emptyList()))
                } else {
                    assertNull(label, result.view)
                }
            }
        }
        fun phonePieces(value: Any?): List<PhonePiece> = if (value !is JSONArray) emptyList() else objects(value).map {
            PhonePiece(PhonePieceKind.of(it.getString("k"))!!, it.getString("t"), box(it.get("b"))!!, string(it.opt("n")))
        }
        for (item in objects(vectors.getJSONArray("sessionPredicates"))) {
            val a = phonePieces(item.opt("a"))
            val b = phonePieces(item.opt("b"))
            assertEquals("${a.map { it.text }}", item.getBoolean("isMessagingA"), PhoneSession.isMessaging(a))
            (item.opt("isMessagingB") as? Boolean)?.let { assertEquals(it, PhoneSession.isMessaging(b)) }
            (item.opt("sameContent") as? Boolean)?.let { assertEquals("${a.map { p -> p.text }} / ${b.map { p -> p.text }}", it, PhoneSession.sameContent(a, b)) }
            (item.opt("samePiece") as? Boolean)?.let { assertEquals(it, PhoneSession.samePiece(a[0], b[0])) }
        }
    }

    @Test
    fun phoneMemoryAndTracker() {
        val memory = PhoneMemory()
        val vectors = vectors.getJSONObject("memory")
        for (op in objects(vectors.getJSONArray("ops"))) {
            if (op.getString("op") == "remember") {
                memory.remember(op.getString("source"), op.getString("translation"))
            } else {
                assertEquals(op.getString("cut"), string(op.opt("result")), memory.complete(op.getString("cut")))
            }
        }
        for (item in objects(vectors.getJSONArray("texts"))) {
            val text = item.getString("t")
            assertEquals(text, item.getBoolean("isCut"), PhoneMemory.isCut(text))
            assertEquals(text, item.getString("uncut"), PhoneMemory.uncut(text))
            assertEquals(text, item.getString("visibleHead"), PhoneMemory.visibleHead(text))
        }
        for (tracker in objects(Companion.vectors.getJSONArray("trackers"))) {
            val pieces = PieceTracker(tracker.getLong("keepMs"))
            for (step in objects(tracker.getJSONArray("steps"))) {
                val anchor = doubles(step.getJSONArray("anchor"))
                val read = objects(step.getJSONArray("read")).map { Piece(it.getString("t"), box(it.get("b"))!!) }
                val result = pieces.track(read, anchor[0], anchor[1], step.getLong("now"))
                val expected = objects(step.getJSONArray("result")).map { "${it.getString("t")} ${describe(box(it.get("b")))}" }
                assertEquals("an ${step.get("now")}", expected, result.map { "${it.text} ${describe(it.box)}" })
            }
        }
        for (item in objects(Companion.vectors.getJSONArray("sameText"))) {
            assertEquals(item.toString(), item.getBoolean("value"), PieceTracker.sameText(item.getString("a"), item.getString("b")))
        }
    }

    @Test
    fun numberFormatsMatchDotNet() {
        for (item in objects(vectors.getJSONArray("formats"))) {
            val v = double(item.get("v"))
            assertEquals("$v", item.getString("f0"), NetMath.fixed(v, 0))
            assertEquals("$v", item.getString("f2"), NetMath.fixed(v, 2))
            assertEquals("$v", item.getString("f3"), NetMath.fixed(v, 3))
            assertEquals("$v", double(item.get("round4")), NetMath.round(v, 4), 0.0)
        }
    }

    companion object {
        private fun resource(name: String): String =
            PhoneParityTest::class.java.getResourceAsStream(name)!!.use { String(it.readBytes(), Charsets.UTF_8) }

        val vectors: JSONObject by lazy { JSONObject(resource("/phone-vectors.json")) }

        val frames: Map<String, PixelImage> by lazy { objects(vectors.getJSONArray("frames")).associate { it.getString("id") to render(it) } }

        /** C# üreticisindeki Canvas'ın aynısı (yalnız tamsayı işlemleri). */
        fun render(frame: JSONObject): PixelImage {
            val w = frame.getInt("w")
            val h = frame.getInt("h")
            val channels = Array(3) { IntArray(w * h) }
            fun set(x: Int, y: Int, r: Int, g: Int, b: Int) {
                if (x < 0 || y < 0 || x >= w || y >= h) return
                channels[0][y * w + x] = r
                channels[1][y * w + x] = g
                channels[2][y * w + x] = b
            }
            fun off(uy: Int, shear: Int, pivot: Int): Int = (uy - pivot) * shear / 1000
            fun inRound(ux: Int, uy: Int, x: Int, y: Int, w: Int, h: Int, radius: Int): Boolean {
                if (radius <= 0) return true
                val cx = if (ux < x + radius) x + radius else if (ux >= x + w - radius) x + w - radius - 1 else ux
                val cy = if (uy < y + radius) y + radius else if (uy >= y + h - radius) y + h - radius - 1 else uy
                val dx = ux - cx
                val dy = uy - cy
                return dx * dx + dy * dy <= radius * radius
            }
            val ops = frame.getJSONArray("ops")
            for (o in 0 until ops.length()) {
                val op = ops.getJSONArray(o)
                val long = LongArray(op.length() - 1) { (op.get(it + 1) as Number).toLong() }
                val v = IntArray(long.size) { long[it].toInt() }
                when (op.getString(0)) {
                    "fill" -> for (y in 0 until h) for (x in 0 until w) set(x, y, v[0], v[1], v[2])
                    "vgrad" -> {
                        val d = maxOf(1, h - 1)
                        for (y in 0 until h) {
                            val r = v[0] + (v[3] - v[0]) * y / d
                            val g = v[1] + (v[4] - v[1]) * y / d
                            val b = v[2] + (v[5] - v[2]) * y / d
                            for (x in 0 until w) set(x, y, r, g, b)
                        }
                    }
                    "noise" -> {
                        var s = long[0].toInt().toUInt()
                        val amp = v[1]
                        for (i in 0 until w * h) {
                            for (ch in 0 until 3) {
                                s = s xor (s shl 13)
                                s = s xor (s shr 17)
                                s = s xor (s shl 5)
                                val d = (s % (2 * amp + 1).toUInt()).toInt() - amp
                                channels[ch][i] = minOf(maxOf(channels[ch][i] + d, 0), 255)
                            }
                        }
                    }
                    "rrect" -> {
                        val x = v[0]
                        val y = v[1]
                        val rw = v[2]
                        val rh = v[3]
                        val radius = v[4]
                        val shear = v[8]
                        val pivot = v[9]
                        for (uy in y until y + rh) {
                            val o2 = off(uy, shear, pivot)
                            for (ux in x until x + rw) if (inRound(ux, uy, x, y, rw, rh, radius)) set(ux + o2, uy, v[5], v[6], v[7])
                        }
                    }
                    "ink" -> {
                        val x = v[0]
                        val y = v[1]
                        val iw = v[2]
                        val ih = v[3]
                        val seed = long[7].toInt().toUInt()
                        val shear = v[8]
                        val pivot = v[9]
                        for (uy in y until y + ih) {
                            val o2 = off(uy, shear, pivot)
                            val row = uy - y
                            for (ux in x until x + iw) {
                                val col = ux - x
                                val ch = col / 6
                                var hash = seed * 2_654_435_761u + ch.toUInt() * 40503u
                                hash = hash xor (hash shr 15)
                                val space = ch > 0 && hash % 6u == 0u
                                val top = if (((hash shr 8) and 1u) == 0u) ih / 3 else 0
                                if (col % 6 < 4 && !space && row >= top && (((row + col) and 1) == 0 || col % 6 == 0)) set(ux + o2, uy, v[4], v[5], v[6])
                            }
                        }
                    }
                    else -> throw AssertionError("bilinmeyen çizim komutu ${op.getString(0)}")
                }
            }
            val pixels = IntArray(w * h) { opaquePixel(channels[0][it], channels[1][it], channels[2][it]) }
            return PixelImage(w, h, pixels)
        }

        /** R, G, B baytlarının FNV-1a 64 özeti (üreticideki Vectors.Hash). */
        fun hash(image: PixelImage): String {
            var h = -3750763034362895579L // 14695981039346656037
            for (i in 0 until image.width * image.height) {
                val p = image.pixels[i]
                for (shift in intArrayOf(16, 8, 0)) {
                    h = h xor ((p shr shift) and 0xFF).toLong()
                    h *= 1_099_511_628_211L
                }
            }
            return String.format(Locale.ROOT, "%016x", h)
        }

        // JSON yardımcıları

        fun objects(array: JSONArray): List<JSONObject> = (0 until array.length()).map { array.getJSONObject(it) }

        fun objectsOrArrays(array: JSONArray): List<Any?> = (0 until array.length()).map { array.get(it) }

        fun strings(array: JSONArray): List<String> = (0 until array.length()).map { array.getString(it) }

        fun ints(array: JSONArray): List<Int> = (0 until array.length()).map { array.getInt(it) }

        fun doubles(array: JSONArray): List<Double> = (0 until array.length()).map { double(array.get(it)) }

        fun double(value: Any?): Double = (value as Number).toDouble()

        fun string(value: Any?): String? = value as? String

        fun box(value: Any?): TextBox? {
            val array = value as? JSONArray ?: return null
            return TextBox(double(array.get(0)), double(array.get(1)), double(array.get(2)), double(array.get(3)))
        }

        fun lines(value: Any?): List<TextLine> = objects(value as JSONArray).map { TextLine(it.getString("t"), box(it.opt("b"))) }

        fun calls(value: Any?): List<String> = objects(value as JSONArray).map { "${it.getInt("w")}x${it.getInt("h")} ${it.getString("hash")}" }

        fun rect(value: Any?): PixelRect {
            val r = value as JSONArray
            return PixelRect(r.getInt(0), r.getInt(1), r.getInt(2), r.getInt(3))
        }

        fun ocr(value: Any?): List<PhoneOcrLine> = objects(value as JSONArray).map { PhoneOcrLine(it.getString("t"), rect(it.get("r"))) }

        fun describe(box: TextBox?): String = if (box == null) "nil" else "[${box.left}, ${box.top}, ${box.right}, ${box.bottom}]"

        fun describe(pieces: List<PhonePiece>): List<String> = pieces.map { "${it.kind.raw}|${it.text}|${it.name ?: "<nil>"}|${describe(it.box)}" }

        fun pieces(value: Any?): List<String> =
            objects(value as JSONArray).map { "${it.getString("k")}|${it.getString("t")}|${string(it.opt("n")) ?: "<nil>"}|${describe(box(it.get("b")))}" }

        fun describeOcr(lines: List<PhoneOcrLine>): List<String> = lines.map { "${it.text}|${it.rect.x},${it.rect.y},${it.rect.w},${it.rect.h}" }
    }
}
