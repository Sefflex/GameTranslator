// SPDX-License-Identifier: AGPL-3.0-only

namespace GameTranslator.Shell;

/// <summary>
/// Kurulumdan sonra eski kurulum klasöründe kalmış ayar ve verileri yeni klasöre taşır. Kurulum klasörü yenisiyle
/// değiştirilirken eskisi yanında "<c>ad.&lt;rastgele&gt;</c>" adıyla kalabiliyor; içindeki settings.json ve diğer
/// dosyalar yeni klasöre geçmezse kullanıcının ayarları kaybolmuş görünür.
/// </summary>
public static class InstallDataRescue
{
    /// <summary>
    /// <paramref name="root"/> klasöründe olmayan girdileri en yeni eski kurulumdan taşır (taşınamazsa kopyalar); var olan
    /// hiçbir şeyin üstüne yazılmaz. Kurtarılan girdi sayısını döner.
    /// </summary>
    public static int Run(string root, Action<string>? log = null)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var parent = Path.GetDirectoryName(root);
        var name = Path.GetFileName(root);
        if (parent is null || !Directory.Exists(parent) || !Directory.Exists(root)) return 0;
        var previous = FindPrevious(parent, name);
        if (previous is null) return 0;
        var rescued = 0;
        foreach (var entry in Directory.EnumerateFileSystemEntries(previous))
        {
            var entryName = Path.GetFileName(entry);
            var target = Path.Combine(root, entryName);
            if (File.Exists(target) || Directory.Exists(target)) continue;
            try
            {
                if (Directory.Exists(entry)) Directory.Move(entry, target);
                else File.Move(entry, target);
                rescued++;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Taşıma başka birime ya da kilitli dosyaya takılırsa kopyalanır.
                try
                {
                    if (Directory.Exists(entry)) CopyDirectory(entry, target);
                    else File.Copy(entry, target);
                    rescued++;
                }
                catch (Exception copyError) when (copyError is IOException or UnauthorizedAccessException)
                {
                    log?.Invoke($"kurulum: {entryName} eski kurulumdan alınamadı ({copyError.Message})");
                }
            }
        }
        log?.Invoke($"kurulum: eski kurulumdan {rescued} ayar/veri girdisi korundu ({Path.GetFileName(previous)})");
        return rescued;
    }

    /// <summary>
    /// Yanındaki eski kurulum klasörlerinden (<c>ad.</c> + en az 8 harf/rakam) ayarları en son yazılmış olanı; ayar
    /// dosyası olmayanlar sayılmaz. Yoksa null.
    /// </summary>
    private static string? FindPrevious(string parent, string name)
    {
        string? best = null;
        var bestTime = DateTime.MinValue;
        foreach (var folder in Directory.EnumerateDirectories(parent, name + ".*"))
        {
            var folderName = Path.GetFileName(folder);
            if (folderName.Length <= name.Length + 1 || !folderName.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase)) continue;
            var suffix = folderName[(name.Length + 1)..];
            if (suffix.Length < 8 || !suffix.All(char.IsAsciiLetterOrDigit)) continue;
            var written = DateTime.MinValue;
            foreach (var file in new[] { "settings.json", "secure.dat" })
            {
                var path = Path.Combine(folder, file);
                if (File.Exists(path) && File.GetLastWriteTimeUtc(path) > written) written = File.GetLastWriteTimeUtc(path);
            }
            if (written == DateTime.MinValue || written <= bestTime) continue;
            best = folder;
            bestTime = written;
        }
        return best;
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: false);
        foreach (var folder in Directory.EnumerateDirectories(from))
            CopyDirectory(folder, Path.Combine(to, Path.GetFileName(folder)));
    }
}
