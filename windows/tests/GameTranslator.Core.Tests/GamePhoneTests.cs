// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;
using GameTranslator.Core;
using Xunit;

namespace GameTranslator.Core.Tests;

/// <summary>
/// GTA 6 telefonunun sohbet ekranı (Mac: core GamePhone.swift ile aynı kurallar ve aynı deneme verisi:
/// Fixtures/gta6-phone-frames.json, kendi kaydımızdan çıkarılan karelerin okuması).
/// </summary>
public sealed class GamePhoneTests
{
    private sealed record LineJson(string text, double[] box);
    private sealed record FrameJson(string frame, string kind, LineJson[] lines);

    internal static readonly IReadOnlyList<(string Id, string Kind, Reading Reading)> Frames =
        JsonSerializer.Deserialize<List<FrameJson>>(File.ReadAllText(PackFixtures.Path("gta6-phone-frames.json")))!
            .Select(f => (f.frame, f.kind, new Reading(f.lines.Select(l => new TextLine(l.text, new TextBox(l.box[0], l.box[1], l.box[2], l.box[3]))))))
            .ToList();

    internal static Reading Frame(string id) => Frames.First(f => f.Id == id).Reading;

    [Fact]
    public void EveryChatFrameIsRecognized()
    {
        foreach (var f in Frames.Where(f => f.Kind == "phone")) Assert.True(GamePhone.Chat(f.Reading) is not null, f.Id);
    }

    [Fact]
    public void MenusMapsHomeScreenAndGameplayAreNotChats()
    {
        foreach (var f in Frames.Where(f => f.Kind != "phone")) Assert.True(GamePhone.Chat(f.Reading) is null, $"{f.Id} ({f.Kind})");
    }

    [Fact]
    public void BubblesOfAStraightPhone()
    {
        var chat = GamePhone.Chat(Frame("A01336"))!;
        Assert.Equal("Donnie", chat.Contact);
        Assert.Equal([
            "As we disgust. Our rendezvous willb here",
            "Good work covering with Brian b4. Were in this 2gether remember that! Left a taste of the profits 4u in yr mailbox. And fck the king fishers. Well be fine.",
            "I mean. That shit was wild huh????",
            "Serisly tho fuk those Kingfishers!",
        ], chat.Bubbles.Where(b => !b.IsPlace).Select(b => b.Text));
        Assert.Equal(["Pelican Valley"], chat.Bubbles.Where(b => b.IsPlace).Select(b => b.Text));
    }

    [Fact]
    public void BubblesOfATiltedPhone()
    {
        var chat = GamePhone.Chat(Frame("B00058"))!;
        Assert.Equal("Brian", chat.Contact);
        Assert.Equal([
            "Left the Phoenix at your place",
            "Ok. There's some cash in the back. You can take it for your trouble. And you should go to a store or something to get a change of clothes so the cops aren't all over you.",
            "Meet here. Bring a piece.",
        ], chat.Bubbles.Where(b => !b.IsPlace).Select(b => b.Text));
        Assert.Equal(["Crastenburg Hotel"], chat.Bubbles.Where(b => b.IsPlace).Select(b => b.Text));
        Assert.True(chat.Angle < -5, chat.Angle.ToString());
        Assert.True(chat.Bubbles[1].LineHeight < 0.03);
    }

    [Fact]
    public void OutgoingRepliesAreOnTheRight()
    {
        var chat = GamePhone.Chat(Frame("B00070"))!;
        Assert.Equal(["See you there"], chat.Bubbles.Where(b => b.Side == GamePhone.Side.Outgoing).Select(b => b.Text));
    }

    [Theory]
    [InlineData("9 Pelican Valley", "Pelican Valley")]
    [InlineData(")Crastenburg Hotel", "Crastenburg Hotel")]
    [InlineData("Casa De Donnie", "Casa De Donnie")]
    [InlineData("Got it", null)]
    [InlineData("Donnie.", null)]
    [InlineData("TO MY TRAILER!", null)]
    public void PlaceNames(string text, string? expected) => Assert.Equal(expected, GamePhone.PlaceName(text));

    [Fact]
    public void WatcherShowsAfterTwoReadsAndClearsAfterTwoMisses()
    {
        var watcher = new PhoneWatcher();
        Assert.Equal(PhoneWatcher.Kind.None, watcher.Next(Frame("A01336")).Kind);
        var shown = watcher.Next(Frame("A01336"));
        Assert.Equal(PhoneWatcher.Kind.Show, shown.Kind);
        Assert.Equal("Donnie", shown.Chat!.Contact);
        Assert.Equal(PhoneWatcher.Kind.None, watcher.Next(Frame("A01336")).Kind);
        Assert.Equal(PhoneWatcher.Kind.None, watcher.Next(Frame("A00008")).Kind);
        Assert.Equal(PhoneWatcher.Kind.Clear, watcher.Next(Frame("A00008")).Kind);
    }
}
