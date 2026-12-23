using OsmoDive.Core;
using Xunit;

namespace OsmoDive.Core.Tests;

/// <summary>The same question never comes twice, and what matters is still asked every time.</summary>
public class AskOnceTests
{
    private const string Web = "msedge.exe";
    private static readonly Step Return = new Step.Key(["return"]);
    private static Target Button(string label) => new("button", label);
    private static string? Key(string label, string request, string app = Web) => Safety.OneYes(new Step.Click(1), Button(label), null, app, request)?.Key;

    [Fact]
    public void OneYesCoversTheSameButtonWhenTheOwnerNamedIt()
    {
        Assert.NotNull(Key("Delete", "delete all the junk mail"));
        Assert.Equal(Key("Delete", "delete all the junk mail"), Key("Delete", "delete all the junk mail"));
        Assert.NotNull(Key("Remove", "delete the old files"));
        Assert.NotNull(Key("Submit", "fill in all the forms"));
        Assert.NotNull(Key("Send", "reply to all of them"));
        // One yes for deleting is no yes for sending.
        Assert.NotEqual(Key("Delete", "delete and send"), Key("Send", "delete and send"));
    }

    [Theory]
    [InlineData("Delete", "tidy up my inbox")]
    [InlineData("Delete", "open the mail but do not delete it")]
    [InlineData("Delete", "don't delete anything")]
    [InlineData("Send", "write a mail to Anna")]
    [InlineData("Pay now", "pay the bills")]
    [InlineData("Confirm payment", "confirm all of them")]
    [InlineData("Accept \u20B9499", "accept everything")]
    [InlineData("Delete and pay", "delete and pay")]
    [InlineData("Install", "install these apps")]
    [InlineData("Place order", "order these")]
    [InlineData("Approve refund", "approve the refunds")]
    public void AskedEveryTime(string label, string request) => Assert.Null(Key(label, request));

    [Fact]
    public void CodeAndSettingsAreAskedEveryTime()
    {
        Assert.Null(Key("Submit", "submit", "Code.exe"));
        Assert.Null(Key("Submit", "submit", "SystemSettings.exe"));
        Assert.Null(Safety.OneYes(Return, null, new Target("field", "x"), "WindowsTerminal.exe", "press them"));
    }

    [Fact]
    public void ReturnCountsByField()
    {
        string? In(string label, string request, string role = "field") => Safety.OneYes(Return, null, new Target(role, label), Web, request)?.Key;
        Assert.Equal(In("Word 3 of 8", "play"), In("Word 4 of 8", "play"));
        Assert.NotNull(In("Your word", "play"));
        Assert.NotEqual(In("City", "play"), In("Your word", "play"));
        // Somebody reads what is sent, so without the owner's word each one is asked, and another person is another question.
        Assert.Null(In("Message Anna", "play"));
        Assert.Null(In("", "play", "textarea"));
        Assert.NotEqual(In("Message Anna", "send hi to both"), In("Message Imran", "send hi to both"));
    }

    [Fact]
    public void KeysThatPlayDoNotAskUntilSomethingWasTyped()
    {
        foreach (var key in new[] { "return", "space" })
        {
            Verdict At(Target? focus, bool typed, string app = Web) => Safety.Check(new Step.Key([key]), null, focus, app, typed);
            Assert.IsType<Verdict.Allow>(At(new Target("document", "Game"), false));
            Assert.IsType<Verdict.Confirm>(At(new Target("document", "Game"), true));
            Assert.IsType<Verdict.Confirm>(At(null, false, "OUTLOOK.EXE"));
            Assert.IsType<Verdict.Allow>(At(Button("Next"), true));
            Assert.IsType<Verdict.Confirm>(At(Button("Send"), false));
            Assert.IsType<Verdict.Confirm>(At(Button("Next"), false, "Code.exe"));
        }
        Assert.IsType<Verdict.Confirm>(Safety.Check(Return, null, new Target("textarea", ""), Web, false));
    }

    [Theory]
    [InlineData("Restart", false, Web, false)]
    [InlineData("Reset game", false, Web, false)]
    [InlineData("Restart", true, Web, true)]
    [InlineData("Restart", false, "x.exe", true)]
    [InlineData("Reset password", false, Web, true)]
    [InlineData("Restart now and update", false, Web, true)]
    [InlineData("Submit answer", true, Web, false)]
    [InlineData("Submit", true, Web, true)]
    [InlineData("Submit payment", true, Web, true)]
    public void PlayingAgainIsHarmless(string label, bool typed, string app, bool asks) =>
        Assert.Equal(asks, Safety.Check(new Step.Click(1), Button(label), null, app, typed) is Verdict.Confirm);

    [Theory]
    [InlineData("Wi-Fi", "turn wifi off", true)]
    [InlineData("Bluetooth", "switch on bluetooth", true)]
    [InlineData("Night light", "turn on the night light", true)]
    [InlineData("Bluetooth", "turn wifi off", false)]
    [InlineData("Bluetooth", "don't touch bluetooth", false)]
    [InlineData("Windows Firewall", "turn off windows firewall", false)]
    [InlineData("Remote Desktop", "turn on remote desktop", false)]
    [InlineData("Real-time protection", "turn off real time protection", false)]
    public void ASwitchNamedByTheOwnerIsNotAskedAgain(string label, string request, bool said) =>
        Assert.Equal(said, Safety.Said(new Step.Click(1), new Target("switch", label, true), "SystemSettings.exe", request));

    [Fact]
    public void WhatTheOwnerAskedToDoOnAPageIsNotAskedAgain()
    {
        var drag = Step.Parse("drag 1 1 9 9")!;
        Assert.True(Safety.Said(drag, null, Web, "drag every card into its box"));
        Assert.False(Safety.Said(drag, null, Web, "sort these"));
        Assert.False(Safety.Said(drag, null, "explorer.exe", "move the photos"));
        Assert.True(Safety.Said(new Step.Click(1), Button(""), Web, "click every red tile"));
        Assert.True(Safety.Said(new Step.Point(1, 1, "red tile"), null, Web, "play this"));
        // The page cannot hide a real action behind a game.
        Assert.False(Safety.Said(new Step.Point(1, 1, "red tile"), Button("Pay now"), Web, "play this"));
        Assert.False(Safety.Said(new Step.Point(1, 1, "send"), null, Web, "click every red tile"));
        Assert.False(Safety.Said(new Step.Click(1), Button("Delete"), Web, "play this"));
        Assert.True(Safety.Said(Return, null, Web, "play this word game", new Target("field", "Your word")));
        Assert.False(Safety.Said(Return, null, Web, "play this word game", new Target("field", "Message Anna")));
        Assert.False(Safety.Said(Return, null, Web, "fill in the form", new Target("field", "Name")));
    }

    [Fact]
    public void PressEnterIsAlreadyAYes()
    {
        Assert.True(Safety.Said(Return, null, Web, "type hello and press enter"));
        Assert.False(Safety.Said(Return, null, Web, "type hello"));
        Assert.False(Safety.Said(Return, null, "WindowsTerminal.exe", "type dir and press enter"));
        Assert.False(Safety.Said(new Step.Click(1), Button("Pay"), Web, "press enter"));
    }
}
