// SPDX-License-Identifier: AGPL-3.0-only

using System.Windows;
using GameTranslator.Shell;

namespace GameTranslator.App.Views;

/// <summary>Sürüm duyurusu penceresi (bir kez gösterilir; bkz. Services.ReleaseNotice).</summary>
public partial class NoticeWindow : Window
{
    /// <summary>"Şimdi dene" Capiche bağlantısını açar (oyun penceresi için denetleyici gerekir).</summary>
    private AppController? controller;

    internal NoticeWindow() => InitializeComponent();

    public static void Open(Window? owner, AppController controller)
    {
        var window = new NoticeWindow { controller = controller };
        // Henüz gösterilmemiş pencere Owner olamaz (WPF hata verir); o zaman ekranın ortasında açılır.
        if (owner is { IsVisible: true }) window.Owner = owner;
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        window.ShowDialog();
    }

    private void OnTry(object sender, RoutedEventArgs e)
    {
        Close();
        if (controller is not null) CapicheLink.Open(controller);
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
