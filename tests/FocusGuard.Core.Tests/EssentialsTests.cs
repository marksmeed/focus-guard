using FocusGuard.Core;
using Xunit;

namespace FocusGuard.Core.Tests;

public class EssentialsFolderTests
{
    [Fact]
    public void OnlyFocusGuardsOwnProgramsAndOrdinaryWindowsToolsAreExempt()
    {
        var f = new SystemFolders(@"C:\Windows", @"C:\Program Files\FocusGuard\");
        Assert.True(Essentials.IsEssential(@"C:\Program Files\FocusGuard\FocusGuard.Tray.exe", f));
        Assert.False(Essentials.IsEssential(@"C:\Program Files\FocusGuard\game.exe", f));
        Assert.False(Essentials.IsEssential(@"C:\Program Files\FocusGuard\sub\FocusGuard.Tray.exe", f));
        Assert.False(Essentials.IsEssential(@"C:\Program Files\FocusGuard\FocusGuard.Game.exe", f));
        Assert.True(Essentials.IsEssential(@"C:\Windows\explorer.exe", f));
        Assert.False(Essentials.IsEssential(@"C:\Windows\System32\mstsc.exe", f));
        Assert.False(Essentials.IsEssential(@"C:\Windows\System32\mshta.exe", f));
        Assert.False(Essentials.IsEssential(@"C:\Windows\System32\Microsoft-Edge-WebView\msedgewebview2.exe", f)); // judged by its host
    }
}
