// SPDX-License-Identifier: AGPL-3.0-only

using System.Diagnostics;
using GameTranslator.Shell;

namespace GameTranslator.App.Views;

/// <summary>
/// Capiche bağlantısı (duyuru penceresi ve ana ekrandaki düğme). Tıklanınca oyunun görüntüsü ayrı pencerede açılır
/// (GameViewWindow) ve Capiche sayfası tarayıcıda açılır.
/// </summary>
public static class CapicheLink
{
    public const string Url = "https://capiche.gg/tr?ref=gametranslator";

    /// <summary>Bağış sayfası (ana ekrandaki bağış düğmesi).</summary>
    public const string DonateUrl = "https://ko-fi.com/kovayaro";

    public static void Open(AppController controller)
    {
        GameViewWindow.Open(controller);
        Browse(Url);
    }

    /// <summary>Adresi varsayılan tarayıcıda açar; açılamazsa sessizce geçer.</summary>
    public static void Browse(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception) { }
    }
}
