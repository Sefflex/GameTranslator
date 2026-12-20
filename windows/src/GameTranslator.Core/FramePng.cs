// SPDX-License-Identifier: AGPL-3.0-only

using System.IO.Compression;
using System.Text;

namespace GameTranslator.Core;

/// <summary>
/// Karenin bir bölgesini PNG'ye (8 bit RGB, süzgeçsiz) çevirir: bildirim balonunun simgesini ekran sayfasına göndermek
/// ve tanılama için kare kaydetmek için. Dış kütüphane gerekmez; sıkıştırma <see cref="ZLibStream"/> ile.
/// </summary>
public static class FramePng
{
    private static readonly uint[] Table = MakeTable();

    public static byte[] Encode(Frame frame, int x, int y, int width, int height)
    {
        x = Math.Clamp(x, 0, frame.Width - 1);
        y = Math.Clamp(y, 0, frame.Height - 1);
        width = Math.Clamp(width, 1, frame.Width - x);
        height = Math.Clamp(height, 1, frame.Height - y);
        // Her satır bir süzgeç baytıyla (0: yok) başlar, ardından RGB.
        var raw = new byte[height * ((width * 3) + 1)];
        for (var row = 0; row < height; row++)
        {
            var at = row * ((width * 3) + 1);
            raw[at++] = 0;
            for (var column = 0; column < width; column++)
            {
                var i = ((y + row) * frame.Stride) + ((x + column) * 4);
                raw[at++] = frame.Pixels[i + 2];
                raw[at++] = frame.Pixels[i + 1];
                raw[at++] = frame.Pixels[i];
            }
        }
        using var output = new MemoryStream();
        output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var header = new byte[13];
        WriteBig(header, 0, width);
        WriteBig(header, 4, height);
        header[8] = 8; // bit derinliği
        header[9] = 2; // RGB
        Chunk(output, "IHDR", header);
        using (var compressed = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true)) zlib.Write(raw);
            Chunk(output, "IDAT", compressed.ToArray());
        }
        Chunk(output, "IEND", []);
        return output.ToArray();
    }

    public static string DataUrl(Frame frame, int x, int y, int width, int height) =>
        "data:image/png;base64," + Convert.ToBase64String(Encode(frame, x, y, width, height));

    private static void WriteBig(byte[] buffer, int at, int value)
    {
        buffer[at] = (byte)(value >> 24);
        buffer[at + 1] = (byte)(value >> 16);
        buffer[at + 2] = (byte)(value >> 8);
        buffer[at + 3] = (byte)value;
    }

    /// <summary>PNG parçası: uzunluk, tür, veri ve türle verinin CRC-32'si.</summary>
    private static void Chunk(Stream output, string type, byte[] data)
    {
        var length = new byte[4];
        WriteBig(length, 0, data.Length);
        output.Write(length);
        var body = new byte[4 + data.Length];
        for (var i = 0; i < 4; i++) body[i] = (byte)type[i];
        data.CopyTo(body, 4);
        output.Write(body);
        var crc = new byte[4];
        WriteBig(crc, 0, (int)Crc(body));
        output.Write(crc);
    }

    private static uint[] MakeTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static uint Crc(byte[] data)
    {
        var crc = uint.MaxValue;
        foreach (var b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
}

/// <summary>
/// Karenin bir bölgesini verilen yüksekliğe (en/boy korunarak) iki doğrusal ölçekleyip PNG yapar: oyundaki bir resmi
/// (ör. GTA menü kartındaki görsel) çeviri sayfasında aynı boyda göstermek için.
/// </summary>
public static class PhonePng
{
    private static readonly uint[] CrcTable = MakeCrcTable();

    public static string? DataUrl(Frame frame, PixelRect rect, int height) =>
        Encode(frame, rect, height) is { } png ? "data:image/png;base64," + Convert.ToBase64String(png) : null;

    /// <summary>Bölge karenin dışına taşarsa kırpılır; 4 pikselden küçük kalırsa null.</summary>
    public static byte[]? Encode(Frame frame, PixelRect rect, int height)
    {
        var x0 = Math.Max(0, rect.X);
        var y0 = Math.Max(0, rect.Y);
        var sourceWidth = Math.Min(rect.W, frame.Width - x0);
        var sourceHeight = Math.Min(rect.H, frame.Height - y0);
        if (sourceWidth < 4 || sourceHeight < 4 || height < 1) return null;
        var width = Math.Max(1, sourceWidth * height / sourceHeight);
        var raw = new byte[height * ((width * 3) + 1)];
        for (var ty = 0; ty < height; ty++)
        {
            var at = ty * ((width * 3) + 1);
            raw[at] = 0;
            var sy = Math.Clamp(((ty + 0.5) * sourceHeight / height) - 0.5, 0, sourceHeight - 1);
            var top = (int)sy;
            var y1 = Math.Min(top + 1, sourceHeight - 1);
            var fy = sy - top;
            for (var tx = 0; tx < width; tx++)
            {
                var sx = Math.Clamp(((tx + 0.5) * sourceWidth / width) - 0.5, 0, sourceWidth - 1);
                var left = (int)sx;
                var x1 = Math.Min(left + 1, sourceWidth - 1);
                var fx = sx - left;
                for (var k = 0; k < 3; k++)
                {
                    // PNG RGB sırasında, kare BGRA: R için 2. bayt.
                    var channel = 2 - k;
                    double P(int x, int y) => frame.Pixels[((y0 + y) * frame.Stride) + ((x0 + x) * 4) + channel];
                    var upper = P(left, top) + ((P(x1, top) - P(left, top)) * fx);
                    var lower = P(left, y1) + ((P(x1, y1) - P(left, y1)) * fx);
                    raw[at + 1 + (tx * 3) + k] = (byte)Math.Clamp(Math.Round(upper + ((lower - upper) * fy)), 0, 255);
                }
            }
        }
        using var output = new MemoryStream();
        output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var header = new byte[13];
        WriteBig(header, 0, (uint)width);
        WriteBig(header, 4, (uint)height);
        header[8] = 8;
        header[9] = 2;
        Chunk(output, "IHDR", header);
        using (var compressed = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true)) zlib.Write(raw);
            Chunk(output, "IDAT", compressed.ToArray());
        }
        Chunk(output, "IEND", []);
        return output.ToArray();
    }

    private static void Chunk(Stream output, string type, byte[] data)
    {
        var length = new byte[4];
        WriteBig(length, 0, (uint)data.Length);
        output.Write(length);
        var name = Encoding.ASCII.GetBytes(type);
        output.Write(name);
        output.Write(data);
        var crc = Crc(Crc(uint.MaxValue, name), data) ^ 0xFFFFFFFFu;
        var tail = new byte[4];
        WriteBig(tail, 0, crc);
        output.Write(tail);
    }

    private static void WriteBig(byte[] target, int at, uint value)
    {
        target[at] = (byte)(value >> 24);
        target[at + 1] = (byte)(value >> 16);
        target[at + 2] = (byte)(value >> 8);
        target[at + 3] = (byte)value;
    }

    /// <summary>CRC-32 sürdürme: başlangıç değeri uint.MaxValue, sonuç en sonda tersine çevrilir.</summary>
    internal static uint Crc(uint crc, byte[] data)
    {
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint[] MakeCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}
