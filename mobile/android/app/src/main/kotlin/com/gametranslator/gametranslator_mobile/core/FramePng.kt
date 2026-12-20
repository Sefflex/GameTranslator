// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import java.io.ByteArrayOutputStream
import java.util.Base64
import java.util.zip.Deflater
import kotlin.math.max
import kotlin.math.min

/**
 * Karenin bir bölgesini PNG'ye (8 bit RGB, süzgeçsiz) çevirir (Windows: FramePng): bildirim balonunun uygulama işaretini
 * ekran sayfasına göndermek ve tanılama için kare kaydetmek için. Parça yazımı [MenuPng]'ninkidir.
 *
 * Çözülmüş pikseller Windows'takiyle bayt bayt aynıdır; sıkıştırılmış baytlar aynı değildir (Windows .NET'in ZLibStream'ini,
 * burada java.util.zip.Deflater kullanılır; ikisi de "en hızlı" düzeyde).
 */
object FramePng {
    /** Bölge karenin içine kırpılır (sol üst kare içinde, en az 1×1). Boş karede boş veri döner. */
    fun encode(frame: PixelImage, x: Int, y: Int, width: Int, height: Int): ByteArray {
        if (frame.width <= 0 || frame.height <= 0) return ByteArray(0)
        val cx = min(max(x, 0), frame.width - 1)
        val cy = min(max(y, 0), frame.height - 1)
        val cw = min(max(width, 1), frame.width - cx)
        val ch = min(max(height, 1), frame.height - cy)
        // Her satır bir süzgeç baytıyla (0: yok) başlar, ardından RGB.
        val stride = cw * 3 + 1
        val raw = ByteArray(ch * stride)
        for (row in 0 until ch) {
            var at = row * stride + 1
            val source = (cy + row) * frame.width + cx
            for (column in 0 until cw) {
                val p = frame.pixels[source + column]
                raw[at] = (p shr 16).toByte()
                raw[at + 1] = (p shr 8).toByte()
                raw[at + 2] = p.toByte()
                at += 3
            }
        }
        val png = ByteArrayOutputStream()
        png.write(byteArrayOf(137.toByte(), 80, 78, 71, 13, 10, 26, 10))
        // Bit derinliği 8, RGB, sıkıştırma / süzgeç / taramasız.
        MenuPng.chunk(png, "IHDR", MenuPng.bigEndian(cw) + MenuPng.bigEndian(ch) + byteArrayOf(8, 2, 0, 0, 0))
        MenuPng.chunk(png, "IDAT", zlib(raw))
        MenuPng.chunk(png, "IEND", ByteArray(0))
        return png.toByteArray()
    }

    /** İşaretin kutusundaki bölge. */
    fun encode(frame: PixelImage, rect: PixelRect): ByteArray = encode(frame, rect.x, rect.y, rect.w, rect.h)

    fun dataUrl(frame: PixelImage, x: Int, y: Int, width: Int, height: Int): String =
        "data:image/png;base64," + Base64.getEncoder().encodeToString(encode(frame, x, y, width, height))

    /** zlib akışı (RFC 1950): başlık, DEFLATE verisi, Adler-32. */
    private fun zlib(data: ByteArray): ByteArray {
        val deflater = Deflater(Deflater.BEST_SPEED)
        try {
            deflater.setInput(data)
            deflater.finish()
            val out = ByteArrayOutputStream(data.size / 2 + 64)
            val buffer = ByteArray(8192)
            while (!deflater.finished()) out.write(buffer, 0, deflater.deflate(buffer))
            return out.toByteArray()
        } finally {
            deflater.end()
        }
    }
}
