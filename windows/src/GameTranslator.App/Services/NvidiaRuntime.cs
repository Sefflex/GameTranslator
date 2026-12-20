// SPDX-License-Identifier: AGPL-3.0-only

using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using GameTranslator.Core;

namespace GameTranslator.App.Services;

/// <summary>
/// Akıcı ekranın NVIDIA kare üretimi ve görüntü büyütmesi için gereken NVIDIA bileşeni (NVIDIA Video Effects). Uygulamayla
/// dağıtılmaz; kullanıcı lisansı kabul edince NVIDIA'nın kendi paket sunucusundaki .whl paketinden yalnız gereken DLL'ler
/// ve lisans metinleri indirilir (HttpRangeStream ile, paketin tümü inmez) ve uygulama verisi klasörüne konur.
/// </summary>
public static class NvidiaRuntime
{
    public const string Version = "0.2.0.0";

    public const string WheelUrl = $"https://pypi.nvidia.com/nvidia-vfx/nvidia_vfx-{Version}-cp312-abi3-win_amd64.whl";

    /// <summary>Kullanıcıya indirmeden önce gösterilen NVIDIA lisansı ve yapay zekâ ürünlerine özel koşullar.</summary>
    public const string LicenseUrl = "https://www.nvidia.com/en-us/agreements/enterprise-software/nvidia-software-license-agreement/";

    public const string AiTermsUrl = "https://www.nvidia.com/en-us/agreements/enterprise-software/product-specific-terms-for-ai-products/";

    private const string Licenses = $"nvidia_vfx-{Version}.dist-info/licenses/packaging/";

    /// <summary>Paketten alınan dosyalar: paketteki yol, açılmış boy, SHA-256 ve paketteki sıkıştırılmış boy (indirilecek
    /// miktarı göstermek için).</summary>
    private static readonly (string Entry, long Size, string Sha256, long Packed)[] Files =
    [
        ("nvvfx/libs/cudart64_12.dll", 584304, "663b5fe65aa6c654b8b085a879f49deb19f2cb033b8f2ff8dffd06cdefe0d1db", 182123),
        ("nvvfx/libs/NVCVImage.dll", 2694256, "689a64586c804468127647b7ed24acc36a9a9780502ffe95ad11aa4fe3286a39", 431249),
        ("nvvfx/libs/nvngxruntime.dll", 83568, "d2dbd1993000a2eed2c7ad8cd417ffc738ea180003daacf190e737121869d637", 44159),
        ("nvvfx/libs/NVVideoEffects.dll", 104560, "c6b042fc57bdb6bea88c9c52cb951582377d3f1643acf52a52d197195a1ea8f4", 52524),
        ("nvvfx/libs/nvVFXVideoFrameGeneration.dll", 207321712, "270cf4fff9329908f9770d306cb51b910ee04323af5520cd02a98a2e22aba795", 185509707),
        ("nvvfx/libs/nvVFXVideoSuperRes.dll", 42608, "93601175949d0f5b5c033d6c9e58ca465a45ef1dd961eaea34d4ffb979f72850", 22934),
        ("nvvfx/libs/nvngx_vsr.dll", 59120752, "0cc98643a76c05ca6d73ec81a898d545b18e5c080667d72854a1bfaebd56e1ed", 48926893),
        (Licenses + "NVIDIA-Software-License-Agreement-2025.05.05.pdf", 186823, "887d7381eed7cd2e6d9fbfa9c9bbda4e32df20bf506cff79dc5c8dae20ccc531", 179413),
        (Licenses + "product-specific-terms-for-nvidia-ai-products-2025.05.05.pdf", 66627, "5c755ab1145deb6ce422c2d376f4c3adb55da9f6f2492f35e6d4759e7e3e5499", 64041),
        (Licenses + "NVIDIA-Open-Model-License-Agreements-24-10-2025.pdf", 79005, "4d2fb590aa9b30c47f2058bff17291df7fa2aa0c1bd775a20703da9bb267cfab", 74925),
        (Licenses + "THIRD_PARTY.md", 13449, "079c2cec811e34bbe321cd66578c7f1092c68550a5d0bfc5edd96f02e8fe68b8", 4697),
    ];

    /// <summary>Eksik dosyalar için inecek yaklaşık bayt (sıkıştırılmış boyların toplamı).</summary>
    public static long DownloadBytes => Files.Where(f => !Present(f)).Sum(f => f.Packed);

    /// <summary>Bileşenin konduğu klasör: sürüm başına ayrı, yeni sürüm eskisinin üstüne yazılmaz.</summary>
    public static string Folder { get; } = Path.Combine(AppPaths.Data, "nvidia-vfx", Version);

    public static bool IsInstalled => Files.All(Present);

    /// <summary>Dosya var ve boyu doğru (her açılışta SHA-256 hesaplanmaz; o kurulum sırasında yapılır).</summary>
    private static bool Present((string Entry, long Size, string Sha256, long Packed) f)
    {
        var path = Path.Combine(Folder, Path.GetFileName(f.Entry));
        return File.Exists(path) && new FileInfo(path).Length == f.Size;
    }

    /// <summary>Eksik ya da bozuk dosyaları paketten indirip denetler. Her dosya önce ".part" olarak yazılır, özeti tutarsa
    /// yerine taşınır; tutmazsa silinir ve hata verilir.</summary>
    public static async Task InstallAsync(IProgress<double>? progress, CancellationToken token)
    {
        Directory.CreateDirectory(Folder);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GameTranslator");
        await using var remote = await HttpRangeStream.OpenAsync(http, WheelUrl, token);
        using var zip = new ZipArchive(remote, ZipArchiveMode.Read);

        var needed = Files.Where(f => !Present(f) || !HashMatches(f)).ToList();
        var total = needed.Sum(f => f.Size);
        long done = 0;
        foreach (var file in needed)
        {
            token.ThrowIfCancellationRequested();
            var entry = zip.GetEntry(file.Entry) ?? throw new InvalidDataException($"NVIDIA package: {file.Entry} missing");
            var target = Path.Combine(Folder, Path.GetFileName(file.Entry));
            var partial = target + ".part";
            await using (var input = entry.Open())
            {
                await using var output = File.Create(partial);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[1024 * 1024];
                int read;
                while ((read = await input.ReadAsync(buffer, token)) > 0)
                {
                    sha.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                    done += read;
                    progress?.Report(Math.Min(1.0, (double)done / total));
                }
                if (Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant() != file.Sha256)
                {
                    output.Close();
                    File.Delete(partial);
                    throw new InvalidDataException($"NVIDIA package: {Path.GetFileName(file.Entry)} checksum mismatch");
                }
            }
            File.Move(partial, target, overwrite: true);
        }
        SubtitleLog.Write($"akıcı ekran: NVIDIA bileşeni kuruldu ({Folder}), indirilen ~{remote.Downloaded / (1024 * 1024)} MB");
    }

    private static bool HashMatches((string Entry, long Size, string Sha256, long Packed) f)
    {
        try
        {
            using var source = File.OpenRead(Path.Combine(Folder, Path.GetFileName(f.Entry)));
            return Convert.ToHexString(SHA256.HashData(source)).ToLowerInvariant() == f.Sha256;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Bileşeni siler (ayarlardan kaldırılınca).</summary>
    public static void Remove()
    {
        try
        {
            if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
        }
        catch { }
    }
}
