// SPDX-License-Identifier: AGPL-3.0-only

namespace GameTranslator.Core.Tests;

/// Sürekli okunan ek alanlar: ne sıklıkla okunur, hangi okuma çevrilir.
public class LiveAreaWatcherTests
{
    private const string Quest = "Find the old lighthouse keeper\nTalk to him about the storm";

    [Fact]
    public void NothingIsReadWhenNoAreaIsLive()
    {
        var watcher = new LiveAreaWatcher();
        Assert.Equal(0, watcher.NextDue(_ => false, 10_000));
    }

    [Fact]
    public void OneLiveAreaIsReadAtItsInterval()
    {
        var watcher = new LiveAreaWatcher();
        Assert.Equal(2, watcher.NextDue(slot => slot == 2, 10_000));
        Assert.Equal(0, watcher.NextDue(slot => slot == 2, 10_000 + LiveAreaWatcher.EveryMs - 1));
        Assert.Equal(2, watcher.NextDue(slot => slot == 2, 10_000 + LiveAreaWatcher.EveryMs));
    }

    [Fact]
    public void SeveralAreasTakeTurnsWithAGapBetweenReads()
    {
        var watcher = new LiveAreaWatcher();
        var read = new List<int>();
        for (long now = 0; now <= 3 * LiveAreaWatcher.EveryMs; now += 50)
        {
            var slot = watcher.NextDue(_ => true, 50_000 + now);
            if (slot != 0) read.Add(slot);
        }
        // İlk turda üç alan sırayla; aynı anda iki okuma yok, hiçbiri aç kalmıyor
        Assert.Equal([1, 2, 3], read.Take(3));
        Assert.True(read.Count(slot => slot == 1) >= 3 && read.Count(slot => slot == 3) >= 3);

        var again = new LiveAreaWatcher();
        Assert.Equal(1, again.NextDue(_ => true, 1000));
        Assert.Equal(0, again.NextDue(_ => true, 1000 + LiveAreaWatcher.GapMs - 1));
        Assert.Equal(2, again.NextDue(_ => true, 1000 + LiveAreaWatcher.GapMs));
    }

    [Fact]
    public void TextIsTranslatedOnceAfterItHoldsStill()
    {
        var watcher = new LiveAreaWatcher();
        Assert.False(watcher.ShouldTranslate(1, Quest));   // ilk görüş: panel açılıyor olabilir
        Assert.True(watcher.ShouldTranslate(1, Quest));    // aynı kaldı: çevir
        Assert.False(watcher.ShouldTranslate(1, Quest));   // aynı yazı yeniden çevrilmez
        Assert.False(watcher.ShouldTranslate(1, Quest));
    }

    [Fact]
    public void RecognitionJitterDoesNotRetranslate()
    {
        var watcher = new LiveAreaWatcher();
        watcher.ShouldTranslate(1, Quest);
        Assert.True(watcher.ShouldTranslate(1, Quest));
        Assert.False(watcher.ShouldTranslate(1, "Find the old lighthouse keeper.\nTalk to hirn about the storm"));
        Assert.False(watcher.ShouldTranslate(1, "find the old lighthouse keeper  talk to him about the storm!"));
    }

    [Fact]
    public void HalfDrawnPanelWaitsForTheFullText()
    {
        var watcher = new LiveAreaWatcher();
        Assert.False(watcher.ShouldTranslate(1, "Find the old"));
        Assert.False(watcher.ShouldTranslate(1, Quest));   // değişti: bir okuma daha bekle
        Assert.True(watcher.ShouldTranslate(1, Quest));
    }

    [Fact]
    public void NewTextInTheAreaIsTranslated()
    {
        var watcher = new LiveAreaWatcher();
        watcher.ShouldTranslate(1, Quest);
        Assert.True(watcher.ShouldTranslate(1, Quest));
        const string next = "Return to the harbour before nightfall";
        Assert.False(watcher.ShouldTranslate(1, next));
        Assert.True(watcher.ShouldTranslate(1, next));
    }

    [Fact]
    public void SameTextComingBackAfterTheAreaEmptiedIsTranslatedAgain()
    {
        var watcher = new LiveAreaWatcher();
        watcher.ShouldTranslate(1, Quest);
        Assert.True(watcher.ShouldTranslate(1, Quest));
        // Tek boş kare (geçiş) unutturmaz
        Assert.False(watcher.ShouldTranslate(1, ""));
        Assert.False(watcher.ShouldTranslate(1, Quest));
        Assert.False(watcher.ShouldTranslate(1, Quest));
        // İki boş okuma: alan boşaldı
        Assert.False(watcher.ShouldTranslate(1, null));
        Assert.False(watcher.ShouldTranslate(1, " "));
        Assert.False(watcher.ShouldTranslate(1, Quest));
        Assert.True(watcher.ShouldTranslate(1, Quest));
    }

    [Fact]
    public void AreasAreIndependentAndAFailedTranslationIsRetried()
    {
        var watcher = new LiveAreaWatcher();
        watcher.ShouldTranslate(1, Quest);
        Assert.False(watcher.ShouldTranslate(2, Quest));
        Assert.True(watcher.ShouldTranslate(1, Quest));
        Assert.True(watcher.ShouldTranslate(2, Quest));

        watcher.Forget(1);   // çeviri gösterilemedi
        Assert.True(watcher.ShouldTranslate(1, Quest));

        watcher.Reset();
        Assert.False(watcher.ShouldTranslate(1, Quest));
        Assert.True(watcher.ShouldTranslate(1, Quest));
    }

    [Theory]
    [InlineData("HP 120", "HP 119", true)]             // rakamlar sayılmaz: sayaç oynadıkça yeniden çevrilmez
    [InlineData("Quest updated", "Quest updated!", true)]
    [InlineData("Collect herbs 3/5", "Collect herbs 4/5", true)]
    [InlineData("Quest updated", "New objective", false)]
    [InlineData("", "", false)]
    public void SamenessIgnoresPunctuationButNotContent(string a, string b, bool same)
    {
        var x = LiveAreaWatcher.Normalize(a);
        var y = LiveAreaWatcher.Normalize(b);
        Assert.Equal(same, LiveAreaWatcher.Same(x, y));
    }
}
