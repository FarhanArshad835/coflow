using OsmoDive.Core;
using Xunit;

namespace OsmoDive.Core.Tests;

public class PlainPageTests
{
    private static Verdict Return(string role, string app) => Safety.Check(new Step.Key(new[] { "return" }), null, new Target(role, ""), app);
    private static Verdict Lines(string role, string app) => Safety.Check(new Step.Type(null, "one\ntwo"), null, new Target(role, ""), app);

    [Fact]
    public void NewLinesInANoteDoNotAsk()
    {
        Assert.IsType<Verdict.Allow>(Return("textarea", "Notepad.exe"));
        Assert.IsType<Verdict.Allow>(Lines("textarea", "notepad.exe"));
    }

    [Fact]
    public void NewLinesStillAskWhereTheyCanSendOrSave()
    {
        // The file name in Notepad's own Save dialog, and message boxes in other apps.
        foreach (var (role, app) in new[] { ("field", "notepad.exe"), ("textarea", "chrome.exe"), ("textarea", "OUTLOOK.EXE"), ("textarea", "WhatsApp.exe"), ("textarea", "Code.exe") })
        {
            Assert.IsType<Verdict.Confirm>(Return(role, app));
            // Code apps refuse several lines outright.
            Assert.IsNotType<Verdict.Allow>(Lines(role, app));
        }
    }
}
