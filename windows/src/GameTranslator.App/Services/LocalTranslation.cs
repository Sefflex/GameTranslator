// SPDX-License-Identifier: AGPL-3.0-only

using System.IO;
using GameTranslator.Core;
using GameTranslator.Translation;

namespace GameTranslator.App.Services;

/// <summary>
/// Yerel çevirinin ekran kartı desteği: NVIDIA'nın CUDA kütüphaneleri (<see cref="CudaRuntimeStore"/>) yalnız kullanıcı
/// "Ekran kartında çalıştır"ı seçince iner. İndirme durumu ayarlar ekranına buradan bildirilir.
/// Ölçüm (RTX 4060 Ti, aynı model): işlemcide cümle başına ~124 ms, ekran kartında ~32 ms.
/// </summary>
public static class LocalTranslation
{
    public static CudaRuntimeStore Cuda { get; } = new(Path.Combine(AppPaths.Models, "cuda12"));

    /// <summary>İndirme ilerlemesi (0–1) ya da bitti/başarısız olunca çağrılır (arka plan iş parçacığından).</summary>
    public static event Action? CudaChanged;

    public static double CudaProgress { get; private set; }
    public static string? CudaError { get; private set; }

    /// <summary>Ekran kartı seçilebilir mi: CTranslate2 çalışma zamanı uygulamayla geldi ve NVIDIA sürücüsü kurulu.</summary>
    public static bool GpuPossible => MarianTranslator.FastRuntimeAvailable && CudaRuntimeStore.NvidiaDriverPresent;

    /// <summary>CUDA kütüphaneleri hazırsa klasörü; değilse null (çeviri işlemcide).</summary>
    public static string? CudaDirectoryIfReady => GpuPossible && Cuda.IsInstalled ? Cuda.InstallDirectory : null;

    /// <summary>Kütüphaneler yoksa indirmeyi başlatır (tek görev paylaşılır); günlüğe ve ayarlar ekranına bildirir.</summary>
    public static void StartCudaDownload()
    {
        if (!GpuPossible || Cuda.IsInstalled || Cuda.Downloading) return;
        CudaError = null;
        CudaProgress = 0;
        SubtitleLog.Write($"ekran kartı dosyaları (NVIDIA CUDA, {Cuda.DownloadBytes / 1_000_000} MB) iniyor");
        var task = Cuda.StartDownload(new Progress(value => { CudaProgress = value; CudaChanged?.Invoke(); }));
        CudaChanged?.Invoke();
        _ = task.ContinueWith(done =>
        {
            CudaError = done.Exception?.GetBaseException().Message;
            SubtitleLog.Write(CudaError is null
                ? "ekran kartı dosyaları indi - çeviri yeniden başlatılınca ekran kartında çalışacak"
                : $"ekran kartı dosyaları inemedi ({CudaError}) - çeviri işlemcide sürüyor");
            CudaChanged?.Invoke();
        }, TaskScheduler.Default);
    }

    /// <summary>Arka plan iş parçacığından da güvenle raporlayan ilerleme (Progress&lt;T&gt; arayüz bağlamını yakalar).</summary>
    private sealed class Progress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
