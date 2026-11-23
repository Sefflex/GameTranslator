// SPDX-License-Identifier: AGPL-3.0-only

using GameTranslator.Shell;
using Xunit;

namespace GameTranslator.Shell.Tests;

/// <summary>
/// Bilgisayar ekranında "İngilizcenin üstüne" yerleşimi TV ile aynı kurallarla: çeviri yatayda ortada durur, yazı boyu
/// satırdan satıra değişmez (tv/webos/app.js coverSpan / coverFontSize ile aynı).
/// </summary>
public sealed class CoverLayoutTests
{
    [Fact]
    public void AHalfReadLineNearTheMiddleIsCenteredAndStillCovered()
    {
        var (left, right) = CoverLayout.Span(0.30, 0.52);
        Assert.Equal(0.5, (left + right) / 2, 9);
        Assert.True(left <= 0.30 && right >= 0.52);
    }

    [Fact]
    public void AFullLineInTheMiddleStaysTheSame()
    {
        var (left, right) = CoverLayout.Span(0.30, 0.70);
        Assert.Equal(0.30, left, 9);
        Assert.Equal(0.70, right, 9);
    }

    [Fact]
    public void ALineAtTheEdgeIsNotPulledToTheMiddle() => Assert.Equal((0.05, 0.30), CoverLayout.Span(0.05, 0.30));

    [Fact]
    public void ShortAndLongTranslationsUseTheSameSize()
    {
        Assert.Equal(46, CoverLayout.FontSize(46, s => s * 1.2, 500));
        Assert.Equal(46, CoverLayout.FontSize(46, s => s * 3.6, 500));
    }

    [Fact]
    public void OnlyAParagraphTallerThanTheLimitShrinksAndNeverBelowTheFloor()
    {
        var size = CoverLayout.FontSize(46, s => s * 12, 432);
        Assert.True(size < 46 && size >= 25 && size * 12 <= 432, size.ToString());
        Assert.Equal(25, CoverLayout.FontSize(46, s => s * 100, 432));
    }
}
