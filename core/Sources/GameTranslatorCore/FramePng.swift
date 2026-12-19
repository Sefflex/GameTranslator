// SPDX-License-Identifier: AGPL-3.0-only

import Foundation
#if canImport(Compression)
import Compression
#endif

/// Karenin bir bölgesini PNG'ye (8 bit RGB, süzgeçsiz) çevirir (Windows: FramePng): bildirim balonunun uygulama
/// işaretini ekran sayfasına göndermek ve tanılama için kare kaydetmek için. Dış kütüphane gerekmez.
///
/// Çözülmüş pikseller Windows'takiyle bayt bayt aynıdır; sıkıştırılmış baytlar aynı değildir (Windows .NET'in
/// ZLibStream'ini "Fastest" düzeyiyle kullanır). Apple platformlarında DEFLATE Compression çerçevesiyle yapılır,
/// başka yerde sıkıştırmasız DEFLATE bloklarıyla.
public enum FramePng {
    /// Bölge karenin içine kırpılır (sol üst kare içinde, en az 1×1). Boş karede boş veri döner.
    public static func encode(_ frame: PixelImage, x: Int, y: Int, width: Int, height: Int) -> Data {
        guard frame.width > 0, frame.height > 0 else { return Data() }
        let x = min(max(x, 0), frame.width - 1)
        let y = min(max(y, 0), frame.height - 1)
        let width = min(max(width, 1), frame.width - x)
        let height = min(max(height, 1), frame.height - y)
        // Her satır bir süzgeç baytıyla (0: yok) başlar, ardından RGB.
        let stride = width * 3 + 1
        var raw = [UInt8](repeating: 0, count: height * stride)
        frame.pixels.withUnsafeBufferPointer { pixels in
            for row in 0..<height {
                var at = row * stride + 1
                let source = (y + row) * frame.width + x
                for column in 0..<width {
                    let p = pixels[source + column]
                    raw[at] = UInt8((p >> 16) & 0xFF)
                    raw[at + 1] = UInt8((p >> 8) & 0xFF)
                    raw[at + 2] = UInt8(p & 0xFF)
                    at += 3
                }
            }
        }
        var png: [UInt8] = [137, 80, 78, 71, 13, 10, 26, 10]
        var header = bigEndian(UInt32(width)) + bigEndian(UInt32(height))
        header += [8, 2, 0, 0, 0] // bit derinliği 8, RGB, sıkıştırma / süzgeç / taramasız
        chunk(&png, "IHDR", header)
        chunk(&png, "IDAT", zlib(raw))
        chunk(&png, "IEND", [])
        return Data(png)
    }

    /// İşaretin kutusundaki bölge.
    public static func encode(_ frame: PixelImage, _ rect: PixelRect) -> Data {
        encode(frame, x: rect.x, y: rect.y, width: rect.w, height: rect.h)
    }

    public static func dataUrl(_ frame: PixelImage, x: Int, y: Int, width: Int, height: Int) -> String {
        "data:image/png;base64," + encode(frame, x: x, y: y, width: width, height: height).base64EncodedString()
    }

    private static func bigEndian(_ value: UInt32) -> [UInt8] {
        [UInt8(value >> 24), UInt8((value >> 16) & 0xFF), UInt8((value >> 8) & 0xFF), UInt8(value & 0xFF)]
    }

    /// PNG parçası: uzunluk, tür, veri ve türle verinin CRC-32'si.
    private static func chunk(_ output: inout [UInt8], _ type: String, _ data: [UInt8]) {
        output += bigEndian(UInt32(data.count))
        let body = Array(type.utf8) + data
        output += body
        output += bigEndian(Gzip.crc32(body))
    }

    /// zlib akışı (RFC 1950): başlık, DEFLATE verisi, Adler-32.
    static func zlib(_ data: [UInt8]) -> [UInt8] {
        var out: [UInt8] = [0x78, 0x01]
        out += deflate(data)
        var a: UInt32 = 1
        var b: UInt32 = 0
        for byte in data {
            a = (a + UInt32(byte)) % 65521
            b = (b + a) % 65521
        }
        out += bigEndian((b << 16) | a)
        return out
    }

    private static func deflate(_ data: [UInt8]) -> [UInt8] {
        #if canImport(Compression)
        if !data.isEmpty {
            // Sıkıştırılmış veri sıkıştırılmamışın biraz üstüne çıkabilir; sığmazsa saklı bloklara düşülür.
            let capacity = data.count + data.count / 8 + 64
            var output = [UInt8](repeating: 0, count: capacity)
            let written = output.withUnsafeMutableBufferPointer { target in
                data.withUnsafeBufferPointer { source in
                    compression_encode_buffer(target.baseAddress!, capacity, source.baseAddress!, data.count, nil, COMPRESSION_ZLIB)
                }
            }
            if written > 0 { return Array(output[0..<written]) }
        }
        #endif
        return stored(data)
    }

    /// Sıkıştırmasız DEFLATE blokları.
    private static func stored(_ data: [UInt8]) -> [UInt8] {
        var out: [UInt8] = []
        var offset = 0
        repeat {
            let count = min(65535, data.count - offset)
            let final: UInt8 = offset + count >= data.count ? 1 : 0
            out += [final, UInt8(count & 0xFF), UInt8(count >> 8), UInt8(~count & 0xFF), UInt8((~count >> 8) & 0xFF)]
            out += data[offset..<(offset + count)]
            offset += count
        } while offset < data.count
        return out
    }
}
