using SplitScreen.Core;

namespace SplitScreen.Core.Tests;

public class HostTests
{
    [Theory]
    [InlineData(HostOs.Windows, "Firefox.exe")]
    [InlineData(HostOs.MacOS, "Firefox")]
    [InlineData(HostOs.Linux, "Firefox")]
    public void Process_suffix_only_on_windows(HostOs os, string expected) =>
        Assert.Equal(expected, RuleLogic.NormalizeProcess(" Firefox ", os));

    [Theory]
    [InlineData(HostOs.Windows)]
    [InlineData(HostOs.MacOS)]
    [InlineData(HostOs.Linux)]
    public void Default_hotkeys_are_free_everywhere(HostOs os)
    {
        foreach (var text in DefaultHotkeys.Create().Values)
            Assert.False(ReservedShortcuts.Contains(Hotkey.Parse(text)!.Value, os), text);
    }

    [Theory]
    [InlineData("Win+Up", HostOs.Windows)]
    [InlineData("Win+Space", HostOs.MacOS)]
    [InlineData("Ctrl+Alt+F2", HostOs.Linux)]
    public void Reserved_shortcuts_depend_on_the_system(string text, HostOs only)
    {
        var hk = Hotkey.Parse(text)!.Value;
        foreach (var os in Enum.GetValues<HostOs>()) Assert.Equal(os == only, ReservedShortcuts.Contains(hk, os));
        Assert.Single(HotkeyConflicts.Find(new AppConfig(), hk, null, null, only));
    }

    [Fact]
    public void Facts_translate_win32_styles()
    {
        var f = WindowStyles.ToFacts("Notepad", "t", "notepad.exe", WindowStyles.WS_CAPTION | WindowStyles.WS_MAXIMIZEBOX, 0, false, true, false, false);
        Assert.True(f.IsAppWindow && f.HasCaption && f.CanMaximize && f.IsVisible);
        // WS_CAPTION fait deux bits : un seul (WS_BORDER) n'est pas une barre de titre.
        var border = WindowStyles.ToFacts("X", "t", "x.exe", 0x00800000, 0, false, true, true, false);
        Assert.False(border.HasCaption || border.CanMaximize || border.IsVisible);
    }
}
