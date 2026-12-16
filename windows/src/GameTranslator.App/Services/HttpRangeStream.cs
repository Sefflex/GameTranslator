// SPDX-License-Identifier: AGPL-3.0-only

using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;

namespace GameTranslator.App.Services;

/// <summary>
/// Uzaktaki bir dosyayı HTTP Range istekleriyle parça parça okuyan, ileri geri gidilebilen salt okunur akış. Zip
/// arşivinden (NVIDIA'nın .whl paketi) yalnız gereken dosyaları indirmek için: ZipArchive önce sondaki dizini, sonra
/// istenen girdileri okur, paketin geri kalanı inmez. Sunucu Range desteklemiyorsa dosya bir kez geçici klasöre indirilir
/// ve oradan okunur.
/// </summary>
internal sealed class HttpRangeStream : Stream
{
    /// <summary>Bir istekte alınan en küçük parça (4 MB): zip'in küçük okumaları için her seferinde istek atılmaz.</summary>
    private const int Chunk = 4 * 1024 * 1024;

    private readonly HttpClient http;
    private readonly string url;
    private readonly long length;
    private long position;
    private long cacheStart = -1;
    private byte[] cache = [];

    /// <summary>Sunucu Range desteklemediğinde tümü indirilmiş geçici dosya (yoksa null).</summary>
    private readonly Stream? whole;
    private readonly string? wholePath;

    /// <summary>Şimdiye kadar indirilen bayt (günlükte ne kadar indiği yazılır).</summary>
    public long Downloaded { get; private set; }

    private HttpRangeStream(HttpClient http, string url, long length, Stream? whole, string? wholePath)
    {
        this.http = http;
        this.url = url;
        this.length = length;
        this.whole = whole;
        this.wholePath = wholePath;
    }

    /// <summary>Dosyanın boyunu ve Range desteğini HEAD isteğiyle öğrenir; destek yoksa dosyayı tümüyle indirir.</summary>
    public static async Task<HttpRangeStream> OpenAsync(HttpClient http, string url, CancellationToken token)
    {
        using var head = new HttpRequestMessage(HttpMethod.Head, url);
        using var response = await http.SendAsync(head, token);
        response.EnsureSuccessStatusCode();
        var size = response.Content.Headers.ContentLength ?? 0;
        if (response.Headers.AcceptRanges.Contains("bytes") && size > 0)
            return new HttpRangeStream(http, url, size, null, null);

        var path = Path.Combine(Path.GetTempPath(), $"gt-nvidia-{Guid.NewGuid():N}.whl");
        await using (var file = File.Create(path))
        {
            await using var body = await http.GetStreamAsync(url, token);
            await body.CopyToAsync(file, token);
        }
        var local = File.OpenRead(path);
        return new HttpRangeStream(http, url, local.Length, local, path) { Downloaded = local.Length };
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => length;

    public override long Position
    {
        get => whole?.Position ?? position;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        if (whole is not null) return whole.Seek(offset, origin);
        position = origin switch
        {
            SeekOrigin.Current => position + offset,
            SeekOrigin.End => length + offset,
            _ => offset,
        };
        return position;
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
        await ReadAsync(buffer.AsMemory(offset, count), token).ConfigureAwait(false);

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        if (whole is not null) return await whole.ReadAsync(buffer, token).ConfigureAwait(false);
        if (position >= length || buffer.Length == 0) return 0;

        if (cacheStart < 0 || position < cacheStart || position >= cacheStart + cache.Length)
        {
            cacheStart = position;
            var end = Math.Min(length, position + Math.Max(Chunk, buffer.Length)) - 1;
            // Ağ hatasında üç kez daha denenir (1, 2, 3 sn bekleyerek): yüzlerce MB'lık indirmede tek kopma her şeyi bozmasın.
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    request.Headers.Range = new RangeHeaderValue(cacheStart, end);
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    cache = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                    Downloaded += cache.Length;
                    break;
                }
                catch (HttpRequestException) when (attempt < 4)
                {
                    await Task.Delay(1000 * attempt, token).ConfigureAwait(false);
                }
            }
        }

        var count = (int)Math.Min(buffer.Length, cacheStart + cache.Length - position);
        cache.AsMemory((int)(position - cacheStart), count).CopyTo(buffer);
        position += count;
        return count;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && whole is not null)
        {
            whole.Dispose();
            try { File.Delete(wholePath!); } catch { }
        }
        base.Dispose(disposing);
    }
}
