// SPDX-License-Identifier: AGPL-3.0-only

using GameTranslator.Core;
using Xunit;

namespace GameTranslator.Core.Tests;

/// <summary>
/// Çeviride sayıların değeri korunmalı (Mac/iPhone: core NumberGuard.swift ile aynı kurallar). Örnekler Google'ın
/// 2026-11-22'deki gerçek çıktılarıdır: yerelleştirme kabul, değerin değişmesi (124 ft → 120 metre) kabul değil.
/// </summary>
public sealed class NumberGuardTests
{
    [Theory]
    [InlineData("It costs $1,250.", "Fiyatı 1.250 dolar.")]
    [InlineData("Pay me $82 by 3:45 PM.", "Öğleden sonra 3:45'e kadar bana 82 dolar öde.")]
    [InlineData("You got 20% off.", "%20 indirim kazandın.")]
    [InlineData("Bring $1.5M and meet me at 11:30.", "1,5 milyon dolar getir ve 11:30'da benimle buluş.")]
    [InlineData("Bring 3 guys.", "Üç adam getir.")]
    [InlineData("Get in the car", "Arabaya bin")]
    public void LocalizedNumbersAreAccepted(string english, string translated) => Assert.Empty(NumberGuard.Missing(translated, english));

    [Fact]
    public void AChangedValueIsReported() => Assert.Equal(["124 ft"], NumberGuard.Missing("Mağaza 120 metre uzaklıktadır.", "The store is 124 ft away."));

    [Fact]
    public void ALostNumberIsReported()
    {
        Assert.Equal(["$82"], NumberGuard.Missing("Pahalı.", "It costs $82."));
        Assert.Equal(["30"], NumberGuard.Missing("Otuz adam getir.", "Bring 30 guys."));
        Assert.Equal(["3 ft"], NumberGuard.Missing("Üç fit uzakta.", "It's 3 ft away."));
    }

    [Fact]
    public void Tokens() => Assert.Equal(["$1.5M", "3", "22", "11:30", "20%", "2.3 mi"],
        NumberGuard.Tokens("Bring $1.5M and 3 guys to pier 22 at 11:30 PM, 20% cut, 2.3 mi away"));

    [Fact]
    public void ProtectAndRestore()
    {
        var p = NumberGuard.Protect("The store is 124 ft away.");
        Assert.Equal("The store is ⟦0⟧ away.", p.Text);
        Assert.Equal("Mağaza 124 ft uzaklıkta.", NumberGuard.Restore("Mağaza ⟦0⟧ uzaklıkta.", p));
        Assert.Equal("Mağaza 124 ft uzaklıkta.", NumberGuard.Restore("Mağaza ⟦ 0 ⟧ uzaklıkta.", p));
        Assert.Null(NumberGuard.Restore("Mağaza uzakta.", p));
    }

    private sealed class Fake(Func<string, string> answer) : ITextTranslator
    {
        public List<string> Calls { get; } = [];
        public Task<string> TranslateAsync(string text, CancellationToken cancellationToken = default)
        {
            Calls.Add(text);
            return Task.FromResult(answer(text));
        }
    }

    [Fact]
    public async Task AGoodFirstTranslationIsKept()
    {
        var engine = new Fake(_ => "Fiyatı 1.250 dolar.");
        Assert.Equal("Fiyatı 1.250 dolar.", await new NumberGuardTranslator(engine).TranslateAsync("It costs $1,250."));
        Assert.Single(engine.Calls);
    }

    [Fact]
    public async Task AChangedValueIsTranslatedAgainWithPlaceholders()
    {
        var engine = new Fake(text => text.Contains("⟦0⟧") ? "Mağaza ⟦0⟧ uzaklıkta." : "Mağaza 120 metre uzaklıktadır.");
        Assert.Equal("Mağaza 124 ft uzaklıkta.", await new NumberGuardTranslator(engine).TranslateAsync("The store is 124 ft away."));
    }

    [Fact]
    public async Task TheNumberIsAppendedWhenEverythingFails() =>
        Assert.Equal("Pahalı. ($82)", await new NumberGuardTranslator(new Fake(_ => "Pahalı.")).TranslateAsync("It costs $82."));
}
