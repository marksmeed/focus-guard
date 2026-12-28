using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class StoreFoldersTests
{
    private const string Root = @"C:\Program Files\WindowsApps\";

    [Fact]
    public void The_app_is_found_beside_its_languages_and_picture_sizes()
    {
        // In the order Windows gives them.
        var found = StoreFolders.Newest(new[]
        {
            Root + "Clipchamp.Clipchamp_4.8.10320.0_neutral_split.language-en-gb_yxz26nhyzhsrt",
            Root + "Clipchamp.Clipchamp_4.8.10320.0_neutral_split.scale-100_yxz26nhyzhsrt",
            Root + "Clipchamp.Clipchamp_4.8.10320.0_x64__yxz26nhyzhsrt",
        }, _ => false);
        Assert.Equal(new[] { Root + "Clipchamp.Clipchamp_4.8.10320.0_x64__yxz26nhyzhsrt" }, found);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_older_kind_of_language_folder_does_not_hide_the_app(bool languageFirst)
    {
        var (language, app) = (Root + "Some.App_1.0.0.0_neutral_en-gb_abc", Root + "Some.App_1.0.0.0_x64__abc");
        var found = StoreFolders.Newest(languageFirst ? new[] { language, app } : new[] { app, language }, f => f == language);
        Assert.Equal(new[] { app }, found);
    }

    [Fact]
    public void Only_the_newest_version_counts()
    {
        var found = StoreFolders.Newest(new[]
        {
            Root + "Some.App_1.10.0.0_x64__abc", Root + "Some.App_1.9.0.0_x64__abc", Root + "Other.App_1.0.0.0_neutral_neutral_abc",
            Root + "Deleted", Root + "Bad.App_new_x64__abc",
        }, _ => false);
        Assert.Equal(new[] { Root + "Some.App_1.10.0.0_x64__abc", Root + "Other.App_1.0.0.0_neutral_neutral_abc" }, found);
    }
}
