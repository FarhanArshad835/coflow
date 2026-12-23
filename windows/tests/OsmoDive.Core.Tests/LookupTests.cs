using Xunit;
namespace OsmoDive.Core.Tests;

public class LookupTests
{
    [Fact]
    public void NewStepsParse()
    {
        Assert.Equal(new Step.Pick("Size"), Step.Parse("pick \"Size\""));
        Assert.Equal(new Step.Facts("Mount Everest"), Step.Parse("facts \"Mount Everest\""));
        Assert.Equal(new Step.Files("downloads", "size"), Step.Parse("files downloads size"));
        Assert.Equal(new Step.Files("downloads", "date"), Step.Parse("files Downloads"));
        Assert.Null(Step.Parse("files downloads secret"));
        Assert.Null(Step.Parse("pick \"\""));
        Assert.Equal("Size", Step.Said("click 4 \"Size\""));
    }

    [Fact]
    public void LookupsNeverCarryScreenText()
    {
        var screen = new HashSet<string> { "anna", "invoice", "4417", "new", "everest" };
        Assert.True(Safety.MayLookUp("New York City", "biggest city in america", screen));
        Assert.True(Safety.MayLookUp("Mount Everest", "how high is everest", screen));
        Assert.False(Safety.MayLookUp("Anna", "read my email", screen));
        Assert.False(Safety.MayLookUp("Paris 4417", "read my email", screen));
    }

    [Fact]
    public void APickNeedsExactlyOneControl()
    {
        var menu = new[] { new Target("menuitem", "Size"), new Target("menuitem", "Size on disk"), new Target("item", "Start of Quick Access - Downloads (pinned)"), new Target("button", "Open"), new Target("link", "Open") };
        Assert.Equal(0, Step.Named("Size", menu));
        Assert.Equal(2, Step.Named("Downloads", menu));
        Assert.Null(Step.Named("Open", menu));
        Assert.Null(Step.Named("Delete", menu));
    }

    [Fact]
    public void ChoosesSitesAndWordsItselfButNeverFromTheScreen()
    {
        var screen = Safety.Traces("Mail from Anna, invoice 4417, toys for a year").ToHashSet();
        Assert.IsType<Verdict.Allow>(Safety.CheckWeb("youtube", "space toys", "a gift for a child", screen));
        foreach (var leak in new[] { "who is Anna", "track 4417" }) Assert.IsType<Verdict.Confirm>(Safety.CheckWeb("google", leak, "read my email", screen));
        Assert.IsType<Verdict.Allow>(Safety.CheckWeb("youtube", "easy paneer recipe", "teach me something to cook", screen));
        Assert.IsType<Verdict.Confirm>(Safety.CheckWeb("google", "anna invoice", "read my email", screen));
        Assert.IsType<Verdict.Deny>(Safety.CheckWeb("evil.com", "", "open the first link", screen));
        Assert.IsType<Verdict.Allow>(Safety.Check(new Step.Point(1, 1, "play"), null, null, "x.exe", typed: false));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.Point(1, 1, "arrow"), null, null, "x.exe", typed: true));
        Assert.IsType<Verdict.Confirm>(Safety.Check(new Step.Point(1, 1, "send"), null, null, "x.exe", typed: false));
    }

    [Fact]
    public void AmazonIndiaIsItsOwnSite()
    {
        Assert.Contains("amazon.in/", Sites.Url("amazon.in", "mouse")!.ToString());
        Assert.Contains("amazon.com/", Sites.Url("amazon", "mouse")!.ToString());
        Assert.IsType<Verdict.Allow>(Safety.CheckWeb("amazon.in", "wireless mouse", "find a wireless mouse on amazon.in"));
    }
}

public class DragTests
{
    [Fact]
    public void DragsParseAndAskOutsideDrawingPrograms()
    {
        var d = Assert.IsType<Step.Drag>(Step.Parse("drag 10 20 30 40 10 20"));
        Assert.Equal(new[] { (10, 20), (30, 40), (10, 20) }, d.Places);
        Assert.Null(Step.Parse("drag 10 20 30"));
        Assert.Null(Step.Parse("drag 10 -20"));
        Assert.IsType<Verdict.Allow>(Safety.Check(d, null, null, "mspaint.exe"));
        Assert.IsType<Verdict.Confirm>(Safety.Check(d, null, null, "explorer.exe"));
        // A game board in a page needs no question; a message in a list does, and so does anything after typing.
        Assert.IsType<Verdict.Allow>(Safety.Check(d, new Target("document", "Game"), null, "chrome.exe", typed: false));
        Assert.IsType<Verdict.Confirm>(Safety.Check(d, new Target("item", "Mail from Anna"), null, "chrome.exe", typed: false));
        Assert.IsType<Verdict.Confirm>(Safety.Check(d, new Target("document", "Game"), null, "chrome.exe", typed: true));
    }

    [Fact]
    public void OneYesCoversHarmlessRepeatsOnly()
    {
        var drag = Step.Parse("drag 1 1 9 9")!;
        Assert.NotNull(Safety.OneYes(drag, new Target("item", "Photo"), null, "explorer.exe", "play"));
        Assert.Null(Safety.OneYes(new Step.Point(1, 1, "send"), null, null, "x.exe", "play"));
        Assert.Null(Safety.OneYes(new Step.Point(1, 1, "icon"), new Target("button", "Delete"), null, "x.exe", "play"));
        Assert.Null(Safety.OneYes(new Step.Click(1), new Target("button", "Pay"), null, "x.exe", "play"));
        Assert.Null(Safety.OneYes(drag, null, null, "SystemSettings.exe", "play"));
        Assert.IsType<Verdict.Allow>(Safety.CheckWindow("Google Chrome", "chrome.exe", "play this game", "Google Chrome: Play Wood Block | Games"));
        Assert.IsType<Verdict.Confirm>(Safety.CheckWindow("Mail", "OUTLOOK.EXE", "play this game", "Mail: Inbox"));
    }
}
