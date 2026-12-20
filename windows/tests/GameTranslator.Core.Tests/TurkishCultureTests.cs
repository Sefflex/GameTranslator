// SPDX-License-Identifier: AGPL-3.0-only

using System.Globalization;
using GameTranslator.Core;
using GameTranslator.Core.Profiles;

namespace GameTranslator.Core.Tests;

/// <summary>
/// Türkçe Windows'ta büyük/küçük harf duyarsız eşleşmeler İngilizce kurallarla yapılır: Türkçe kültürde "I" ile "i"
/// ayrı harflerdir, "MISSED CALL" "Missed call" kalıbına uymuyordu.
/// </summary>
public class TurkishCultureTests
{
    private static T InTurkish<T>(Func<T> body)
    {
        var (culture, ui) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("tr-TR");
        try
        {
            return body();
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, ui);
        }
    }

    private static Reading Card(string text) => new([new TextLine(text, new TextBox(0.7, 0.8, 0.95, 0.83))]);

    [Theory]
    [InlineData("MISSED CALL")]
    [InlineData("INCOMING CALL")]
    [InlineData("CALLING")]
    [InlineData("Missed call")]
    public void CallCardIsRecognisedOnATurkishSystem(string text) => Assert.True(InTurkish(() => Gta6Text.IsCallCard(Card(text))));

    [Fact]
    public void DirectionsAreRecognisedOnATurkishSystem() =>
        Assert.True(InTurkish(() => Gta6Text.IsDirections("TURN LEFT IN 500 FT")) == Gta6Text.IsDirections("TURN LEFT IN 500 FT"));
}
