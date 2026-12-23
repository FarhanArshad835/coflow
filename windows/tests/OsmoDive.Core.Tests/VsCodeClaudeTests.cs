using OsmoDive.Core;
using Xunit;

namespace OsmoDive.Core.Tests;

public class VsCodeClaudeTests
{
    [Fact]
    public void NewestVsCodeExtensionComesFirstByNumber()
    {
        var found = ClaudeSession.NewestExtension(new[]
        {
            "anthropic.claude-code-2.1.99-win32-x64", "anthropic.claude-code-2.1.355-win32-x64", "anthropic.claude-code-broken", "anthropic.claude-code-2.1.100-win32-x64",
        });
        Assert.Equal(new[] { "anthropic.claude-code-2.1.355-win32-x64", "anthropic.claude-code-2.1.100-win32-x64", "anthropic.claude-code-2.1.99-win32-x64" }, found);
    }
}
