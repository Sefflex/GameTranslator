// SPDX-License-Identifier: AGPL-3.0-only

using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using GameTranslator.Core;

namespace GameTranslator.App.Services;

/// <summary>
/// Bilgisayardaki altyazı pencereleri: "Konuşmacı adı renkli" açıksa her konuşmacının adı kendi renginde yazılır
/// (TV, OBS ve ikinci ekranla aynı renkler, <see cref="SpeakerColors"/>).
/// </summary>
internal static class SpeakerText
{
    public static void Show(TextBlock block, string text, SubtitleStyle? style, SpeakerColors speakers, bool paragraphs = false)
    {
        if (style is not { SpeakerColor: true } || paragraphs)
        {
            block.Text = text;
            return;
        }
        var parts = speakers.Split(text, SpeakerColors.Palette(style.TextColor));
        if (parts.All(p => p.Color is null))
        {
            block.Text = text;
            return;
        }
        block.Inlines.Clear();
        foreach (var (part, color) in parts)
        {
            var run = new Run(part);
            if (color is not null) run.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            block.Inlines.Add(run);
        }
    }
}
