using OsmoDive.Core;
using Xunit;

namespace OsmoDive.Core.Tests;

public class ProgramTests
{
    private static int Until(string line, bool code)
    {
        var s = new Stuck();
        for (int i = 1; i <= 60; i++) if (s.Hears(line, code)) return i;
        return 0;
    }

    [Theory]
    [InlineData("</invoke>", false, 5)]
    [InlineData("</invoke>", true, 5)]
    [InlineData("I will do it", false, 5)]
    [InlineData("}", true, 25)]
    [InlineData("key down", false, 0)]
    public void ARepeatedMeaninglessLineIsNoticed(string line, bool code, int after) => Assert.Equal(after, Until(line, code));

    [Fact]
    public void DifferentLinesAreNotStuck()
    {
        var s = new Stuck();
        for (int i = 0; i < 60; i++) Assert.False(s.Hears(i % 2 == 0 ? "</a>" : "</b>", false));
    }

    [Fact]
    public void AnEarlierProgramCanRunAgain() => Assert.Equal(new Step.Program(""), Step.Parse("program again"));

    [Theory]
    [InlineData("checkbox order 2017", false)]
    [InlineData("Pick order #2017", false)]
    [InlineData("Order date", false)]
    [InlineData("Order now", true)]
    [InlineData("Place order", true)]
    [InlineData("Order 2 items", true)]
    [InlineData("Order 2000 units", true)]
    [InlineData("Order details and pay", true)]
    [InlineData("Delete order 2017", true)]
    [InlineData("Order", true)]
    public void AnOrderNumberIsNotAPurchase(string name, bool asks) =>
        Assert.Equal(asks, Safety.Check(new Step.Point(1, 1, name), null, null, "msedge.exe", typed: false) is Verdict.Confirm);

    [Theory]
    [InlineData("checkbox", "Pick #2014", false)]
    [InlineData("checkbox", "Delete everything", true)]
    [InlineData("button", "Pick #2014", false)]
    [InlineData("button", "Pay", true)]
    public void SpaceOnABoxIsAClickOnIt(string role, string label, bool asks)
    {
        var box = new Target(role, label);
        Assert.Equal(asks, Safety.Check(new Step.Key(["space"]), null, box, "msedge.exe") is Verdict.Confirm);
    }

    [Theory]
    [InlineData("program", true, true)]
    [InlineData("<invoke>program", true, true)]
    [InlineData("<invoke name=\"x\">", true, true)]
    [InlineData("const x0=454,y0=139;", true, false)]
    [InlineData("function cls(c,r){", true, false)]
    [InlineData("while(seconds()<190){", true, false)]
    [InlineData("program again", false, false)]
    [InlineData("open program manager", false, false)]
    [InlineData("let me look at the page first", false, false)]
    [InlineData("for the second order I need the date", false, false)]
    [InlineData("click 3 \"Program\"", false, false)]
    public void AProgramStartsWithItsMarkerOrItsCode(string line, bool begins, bool bare)
    {
        Assert.Equal(begins, ProgramText.Begins(line, out var got));
        Assert.Equal(bare, got);
    }
}
