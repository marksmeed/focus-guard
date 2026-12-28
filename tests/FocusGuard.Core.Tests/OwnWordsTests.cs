using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class OwnWordsTests
{
    [Theory]
    [InlineData(" Example Player ", "Example Suite", "Example Player")]
    [InlineData(" ", "Example Suite", "Example Suite")]
    [InlineData("", "", null)]
    public void The_name_is_the_description_or_else_the_product(string description, string product, string? name) =>
        Assert.Equal(name, new OwnWords(description, product, "player.exe", "player").Name);

    [Fact]
    public void The_details_leave_the_version_out()
    {
        Assert.Equal("Player | Suite |  | player", new OwnWords("Player", "Suite", "", "player", "1.2.3").Details);
        Assert.Equal("", new OwnWords("", "", "", "", "1.2.3").Details);
    }
}
